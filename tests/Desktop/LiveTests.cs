using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Threading;
using PhotoDesk;

internal static partial class NetworkTests
{
    public static Task LiveShare(string fixture)
    {
        var unc = LiveCopies.UncRoot(Environment.GetEnvironmentVariable("PHOTO_DESK_LIVE_UNC") ?? "");
        var mapped = Environment.GetEnvironmentVariable("PHOTO_DESK_LIVE_DRIVE");
        if (!string.IsNullOrEmpty(mapped) &&
            (mapped.Length < 3 || !char.IsAsciiLetter(mapped[0]) || mapped[1] != ':' ||
             !LocalFile.SamePath(unc, LocalFile.NormalizeRoot(mapped))))
            throw new IOException("Drive must point to the same UNC directory");
        return ExerciseCopies(fixture, unc, mapped);
    }

    public static Task LiveCopyTest(string fixture) => ExerciseCopies(fixture, null, null);

    static async Task ExerciseCopies(string fixture, string? unc, string? mapped)
    {
        using var tree = CreateCopies(unc);
        await WithCopies(tree, async home =>
        {
            var sample = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(fixture)!, "p22.jpg"));
            var other = File.ReadAllBytes(fixture);
            Check(!sample.SequenceEqual(other), "distinct fixture images");
            Console.WriteLine($"Preparing 1000 x {sample.Length} bytes; replacement {other.Length} bytes");
            await Browse(tree, Path.Combine(home, "browse"), sample, mapped);
            await Mixed(tree, home, sample, other);
        });
    }

    static LiveCopies CreateCopies(string? unc)
    {
        if (LocalFile.IsNetwork(Path.GetTempPath())) throw new IOException("Local temporary directory required");
        return new LiveCopies(unc ?? Path.TrimEndingDirectorySeparator(Path.GetTempPath()));
    }

    static async Task WithCopies(LiveCopies tree, Func<string, Task> exercise)
    {
        var home = Directory.CreateTempSubdirectory("PhotoDesk-copy-");
        try
        {
            // Even locally the protected child must survive failure and the
            // unconditional deletion of the private SQLite/cache directory.
            using (tree.Guard()) await exercise(home.FullName);
            tree.Cleanup();
        }
        finally { home.Delete(recursive: true); } // Only this local, private DB and local samples.
    }

    static async Task Browse(LiveCopies tree, string home, byte[] bytes, string? mapped)
    {
        var root = new Folder(tree.AddFolder(tree.Root, "scan"), true);
        var nested = tree.AddFolder(root.Path, "旅行");
        foreach (var name in new[] { "@eaDir", "#recycle", "#snapshot", Trash.Bin })
        {
            string folder;
            try { folder = tree.AddFolder(root.Path, name); }
            catch (IOException ex) when (name == "@eaDir" && LocalFile.IsNetwork(root.Path) &&
                ex.InnerException is Win32Exception { NativeErrorCode: 2 or 5 })
            {
                Console.WriteLine("SKIP @eaDir creation unavailable on this share");
                continue;
            }
            tree.Copy(folder, "ignored.jpg", bytes);
        }
        tree.Copy(root.Path, "cover.jpg", bytes);
        for (int i = 1; i < 1000; i++) tree.Copy(nested, $"{i:D4}.jpg", bytes);
        var first = new List<Photo>();
        var watch = new Stopwatch();
        using (var db = new Catalog(home))
        {
            db.Register(root);
            if (!string.IsNullOrEmpty(mapped))
            {
                db.Register(new(Path.Combine(mapped, Path.GetFileName(tree.Root), "scan"), true));
                Check(db.Folders.Count == 1 && LocalFile.SamePath(root.Path, db.Folders.Single().Path),
                    "mapped drive and UNC register the same album");
            }
            var assets = new Assets(db, new PreviewCache(home));
            var cold = db.CreateScan();
            watch.Start();
            await cold.Run(root, db.Snapshot(), async batch =>
            {
                foreach (var item in batch) tree.RequireCopy(item.Path, item.Stamp);
                var added = db.Merge(batch);
                foreach (var p in added.Take(12 - first.Count))
                {
                    first.Add(p);
                    if (first.Count == 1) await db.EditAsync(Key(p), 4, null, default);
                    await assets.Preview(p, 512);
                    if (first.Count == 12) Console.WriteLine($"12 cold thumbnails {watch.ElapsedMilliseconds} ms");
                }
            }, default);
            db.Finish(root, cold);
            Console.WriteLine($"Cold scan {watch.ElapsedMilliseconds} ms");
            Check(cold.Skipped == 0 && cold.FoundCount == 1000 && db.Photos.Count == 1000 &&
                db.Photos[first[0].Id].Stars == 4, "recursive scan, system exclusions and in-scan rating");
            watch.Restart();
            await assets.Preview(first[0], 3072);
            Console.WriteLine($"First large preview {watch.ElapsedMilliseconds} ms");
        }

        using var reopened = new Catalog(home);
        watch.Restart();
        var warm = await Rescan(reopened, root, tree);
        Console.WriteLine($"Warm rescan {watch.ElapsedMilliseconds} ms");
        var rated = reopened.Photos[first[0].Id];
        Check(warm.Seen.Count == 1000 && rated.Stars == 4 && rated.Stamp == first[0].Stamp,
            "catalog restart preserves rating and file identity");
        var disk = new Assets(reopened, new PreviewCache(home), (_, _) => throw new IOException("Unexpected decode"));
        watch.Restart();
        foreach (var p in first) await disk.Preview(p, 512);
        await disk.Preview(rated, 3072);
        var ms = watch.Elapsed.TotalMilliseconds;
        var files = new DirectoryInfo(PreviewCache.DirectoryFor(home)).GetFiles();
        Check(files.Length == 13, "warm previews served entirely from disk");
        Console.WriteLine($"12 warm thumbnails + large {ms:F2} ms, cache {files.Sum(f => f.Length)} bytes");
        using var stop = new CancellationTokenSource();
        var cancel = reopened.CreateScan();
        try
        {
            await cancel.Run(root, reopened.Snapshot(), _ => { stop.Cancel(); return Task.CompletedTask; }, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Check(cancel.Cancelled && cancel.Seen.Count < 1000 && reopened.Finish(root, cancel).Count == 0,
            "cancel avoids marking unscanned rows offline");
        var flat = root with { Recursive = false };
        reopened.Register(flat);
        Check((await Rescan(reopened, flat, tree)).Seen.Count == 1 && reopened.Photos.Values.Count(reopened.Active) == 1,
            "non-recursive import");
    }

    static bool Matches(string path, byte[] bytes)
    {
        using var file = LocalFile.Open(path, out _);
        return SHA256.HashData(file).SequenceEqual(SHA256.HashData(bytes));
    }

    static async Task FailMove(Catalog db, LiveCopies tree, Photo photo, int error)
    {
        var plan = Trash.Plan(photo, db.Folders, Trash.NewBatch());
        var op = db.Begin(plan);
        bool injected = false;
        void Fail()
        {
            tree.TrackFailedBatch(plan.After!);
            injected = true;
            throw new Win32Exception(error);
        }
        using (var batch = new Trash.Batch { BeforeRename = Fail })
        {
            try { batch.Execute(plan); throw new Exception("Fault ignored"); }
            catch (Win32Exception ex) when (injected && ex.NativeErrorCode == error) { }
        }
        Check(await db.ReconcileOneAsync(op, default) == "cancelled" && db.Photos[photo.Id] == photo && photo.Marked,
            $"injected Win32 {error} before rename preserves the marked copy");
    }

    static async Task Mixed(LiveCopies tree, string local, byte[] bytes, byte[] replacement)
    {
        var root = new Folder(tree.AddFolder(tree.Root, "album"), true);
        tree.AddFolder(root.Path, Trash.Bin);
        var nested = tree.AddFolder(root.Path, "旅行");
        var a = tree.Copy(root.Path, "restore.jpg", bytes);
        var b = tree.Copy(nested, "conflict.jpg", bytes);
        var c = tree.Copy(root.Path, "purge.jpg", bytes);
        var localRoot = new Folder(Directory.CreateDirectory(Path.Combine(local, "local")).FullName, false);
        var d = Path.Combine(localRoot.Path, "local.jpg");
        File.WriteAllBytes(d, bytes);
        var home = Path.Combine(local, "mixed");
        Photo marked;
        using (var initial = new Catalog(home))
        {
            initial.Register(root);
            initial.Register(localRoot);
            await Rescan(initial, root, tree);
            await Rescan(initial, localRoot);
            Check(initial.Photos.Count == 4, "separate catalog for local and test albums");
            var key = Key(initial.Snapshot()[a]);
            initial.Edit(key, 5, null);
            marked = initial.Edit(key, null, true);
        }
        tree.Offline(root.Path, true);
        try
        {
            using var offline = new Catalog(home);
            await Rescan(offline, root, tree);
            Check(offline.Photos[marked.Id] == (marked with { Offline = true }),
                "simulated outage by album rename retains rating and mark");
        }
        finally { tree.Offline(root.Path, false); }

        using (var online = new Catalog(home))
        {
            await Rescan(online, root, tree);
            Check(online.Photos[marked.Id] == marked && Matches(a, bytes), "reopen after simulated reconnect");
            Console.WriteLine("Identity kind " + (marked.Stamp.Identity.StartsWith("i:") ? "128-bit" :
                marked.Stamp.Identity.StartsWith("h:") ? "fingerprint" : "64-bit"));
            await FailMove(online, tree, marked, 5);
            await FailMove(online, tree, marked, 112);
            var plan = Trash.Plan(marked, online.Folders, Trash.NewBatch());
            online.Begin(plan);
            Trash.Execute(plan); // Simulate interruption before the SQLite state change.
        }
        using var db = new Catalog(home);
        await db.ReconcileAsync(default);
        var pending = db.Photos[marked.Id];
        Check(pending.Trashed && Matches(pending.ReadPath, bytes), "reopen reconciles interrupted move");
        var assets = new Assets(db, new PreviewCache(home));
        JsonElement result = default;
        var session = new Session(db, Dispatcher.CurrentDispatcher, () => null, message =>
        {
            var reply = JsonSerializer.Deserialize<JsonElement>(message);
            if (reply.GetProperty("type").GetString() == "binResult") result = reply.GetProperty("data");
        }, default, assets);
        async Task Send(object request, int expected)
        {
            result = default;
            await session.Receive(JsonSerializer.Serialize(request));
            Check(result.ValueKind == JsonValueKind.Object && result.GetProperty("count").GetInt32() == expected &&
                result.GetProperty("issues").GetArrayLength() == (expected == 0 ? 1 : 0),
                $"session {JsonSerializer.SerializeToElement(request).GetProperty("action")} count={expected}");
        }
        await Send(new { action = "restore", item = Key(pending) }, 1);
        var active = db.Snapshot();
        foreach (var p in active.Values) db.Edit(Key(p), null, true);
        await assets.Preview(active[c], 512);
        await Send(new { action = "recycle", items = active.Values.Select(Key) }, 4);
        Photo Moved(string path) => db.Photos[active[path].Id];
        var batch = Moved(a).TrashBatch!;
        foreach (var path in new[] { a, b, c, d })
        {
            var p = Moved(path);
            var album = path == d ? localRoot.Path : root.Path;
            Check(p.Trashed && p.TrashBatch == batch && p.TrashRoot == album && !File.Exists(path) &&
                p.ReadPath == Path.Combine(album, Trash.Bin, batch, Path.GetRelativePath(album, path)) &&
                Matches(p.ReadPath, bytes), $"mixed move {Path.GetFileName(path)} preserves bytes and layout");
        }
        foreach (var p in new[] { Moved(a), Moved(d) })
        {
            var manifest = Path.Combine(p.TrashRoot!, Trash.Bin, batch, "manifest.json");
            using var file = LocalFile.Open(manifest, out _);
            Check(db.Receipt(p)?.Digest == Convert.ToHexString(SHA256.HashData(file)), "manifest matches SQLite receipt");
        }
        await Send(new { action = "restore", item = Key(Moved(a)) }, 1);
        Check(Matches(a, bytes) && db.Photos[marked.Id] == (marked with { Marked = false }),
            "restore preserves score and original hash");
        tree.Copy(nested, "conflict.jpg", replacement);
        await Rescan(db, root, tree);
        var newer = db.Snapshot()[b];
        Check(newer.Id != Moved(b).Id && !newer.Marked && newer.Stars == 0, "new file at original path");
        await Send(new { action = "restore", item = Key(Moved(b)) }, 0);
        Check(Matches(b, replacement) && Matches(Moved(b).ReadPath, bytes), "restore conflict preserves both");
        var single = Moved(c);
        var cache = Path.Combine(PreviewCache.DirectoryFor(home), PreviewCache.Name(single, 512));
        Check(File.Exists(cache), "preview present before purge");
        await Send(new { action = "purge", item = Key(single) }, 1);
        Check(!File.Exists(single.ReadPath) && !db.Photos.ContainsKey(single.Id) && !File.Exists(cache),
            "single purge removes the trashed copy and its preview");
        tree.Purged(c);
        var remaining = new[] { Moved(b), Moved(d) };
        await Send(new { action = "emptyBin", items = remaining.Select(Key) }, 2);
        await session.StopAndDrain();
        Check(remaining.All(p => !File.Exists(p.ReadPath) && !db.Photos.ContainsKey(p.Id)) &&
            db.Photos.Count == 2 && Matches(a, bytes) && Matches(b, replacement),
            "empty bin leaves restored and replacement files intact");
    }
}
