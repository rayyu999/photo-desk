using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoDesk;

internal static partial class NetworkTests
{
    public static void Isolation(string home, string fixture)
    {
        foreach (var path in new[] { "", home, @"\\?\C:\test", @"\\.\test", @"\\invalid", @"\\invalid\test\..\other" })
            Reject(() => LiveCopies.UncRoot(path));
        var parent = Directory.CreateDirectory(Path.Combine(home, "safety")).FullName;
        var other = Path.Combine(parent, "neighbor.jpg");
        File.Copy(fixture, other);
        LocalCopyFailure();
        using (var changed = new LiveCopies(parent))
        {
            var savedMarker = Path.Combine(parent, "marker.saved");
            File.Move(changed.Marker, savedMarker);
            File.Copy(savedMarker, changed.Marker);
            Reject(changed.Cleanup);
            Check(File.Exists(changed.Marker), "identical replacement sentinel cannot authorize cleanup");
        }
        using (var writing = new LiveCopies(parent))
        {
            var samplePath = writing.Copy(writing.Root, "sample.jpg", [1], path =>
            {
                try { File.Move(path, path + ".old"); }
                catch (IOException) { return; }
                File.WriteAllBytes(path, [1]);
            });
            Check(!File.Exists(samplePath + ".old"), "exclusive creation handle protects registration from replacement");
            writing.Cleanup();
        }
        ReplacementDirectories(parent);
        using var tree = new LiveCopies(parent);
        Reject(() => tree.AddFolder(tree.Root, ".."));
        Reject(() => tree.Copy(parent, "outside.jpg", [1]));
        var album = tree.AddFolder(tree.Root, "album");
        Reject(() => tree.AddFolder(tree.Root, "album"));
        var nested = tree.AddFolder(album, "nested");
        tree.Offline(album, true);
        var away = Path.Combine(album + ".away", "nested");
        var saved = Path.Combine(tree.Root, "saved");
        Directory.Move(away, saved);
        using (var link = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{away}\" \"{saved}\"")
            { UseShellExecute = false, RedirectStandardOutput = true })!)
        {
            link.WaitForExit();
            if (link.ExitCode != 0) throw new Exception("Cannot create test junction");
        }
        try
        {
            Reject(() => tree.Offline(album, false));
            Reject(() => tree.Copy(nested, "bad.jpg", [1]));
            Check(!File.Exists(Path.Combine(saved, "bad.jpg")), "reconnect pins the album again before writing");
        }
        finally { Directory.Delete(nested); Directory.Move(saved, nested); }
        var sample = tree.Copy(album, "test.jpg", [1]);
        Reject(() => tree.Copy(album, "test.jpg", [2]));
        var marker = File.ReadAllBytes(tree.Marker);
        File.WriteAllText(tree.Marker, "wrong");
        Reject(tree.Cleanup);
        Check(File.Exists(sample), "wrong sentinel blocks all cleanup");
        File.WriteAllBytes(tree.Marker, marker);
        File.Move(sample, sample + ".saved");
        File.WriteAllBytes(sample, [1]);
        Reject(tree.Cleanup);
        Check(File.Exists(sample), "replacement with identical bytes survives cleanup");
        File.Delete(sample);
        File.Move(sample + ".saved", sample);
        var unknown = Path.Combine(album, "unknown.jpg");
        File.Copy(fixture, unknown);
        Reject(tree.Cleanup);
        Check(File.Exists(tree.Marker) && File.Exists(unknown) && File.Exists(other),
            "unknown entry stops directory removal and keeps marker and neighbor");
    }

    static void LocalCopyFailure()
    {
        using var tree = CreateCopies(null);
        string extra = "";
        var tag = Guid.NewGuid().ToByteArray();
        Reject(() => WithCopies(tree, _ =>
        {
            extra = tree.Copy(tree.Root, "extra", tag);
            throw new IOException("Simulated failure");
        }).GetAwaiter().GetResult());
        Check(File.Exists(tree.Marker) && File.Exists(extra) && File.ReadAllBytes(extra).SequenceEqual(tag),
            "local test failure leaves protected child and extra file intact");
        tree.Cleanup();
    }

    static void ReplacementDirectories(string parent)
    {
        using (var tree = new LiveCopies(parent))
        {
            var album = tree.AddFolder(tree.Root, "album");
            tree.Offline(album, true);
            var away = album + ".away";
            Directory.Move(away, away + ".saved");
            Directory.CreateDirectory(away);
            try { tree.Offline(album, false); }
            catch (IOException) { }
            Check(Directory.Exists(away) && !Directory.Exists(album), "reconnect must not move a replacement album");
        }
        using (var tree = new LiveCopies(parent))
        {
            var album = tree.AddFolder(tree.Root, "album");
            var nested = tree.AddFolder(album, "nested");
            tree.Offline(album, true);
            var away = Path.Combine(album + ".away", "nested");
            Directory.Move(away, away + ".saved");
            Directory.CreateDirectory(away);
            Reject(() => tree.Offline(album, false));
            Reject(() => tree.Copy(nested, "bad.jpg", [1]));
            Check(!File.Exists(Path.Combine(nested, "bad.jpg")), "reconnect rejects a replacement nested directory before scan");
        }
        using (var tree = new LiveCopies(parent))
        {
            var album = tree.AddFolder(tree.Root, "album");
            var dir = tree.AddFolder(tree.Root, "temporary");
            tree.Offline(album, true);
            Directory.Move(dir, dir + ".saved");
            Directory.CreateDirectory(dir);
            Reject(tree.Cleanup);
            Check(Directory.Exists(dir) && File.Exists(tree.Marker), "cleanup retains replacement empty directories");
        }
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }

    static void Reject(Action action)
    {
        try { action(); }
        catch (IOException) { return; }
        throw new Exception("Unsafe path accepted");
    }

    public static void RootAliases()
    {
        const string unc = @"\\example.invalid\photos";
        const string mapped = @"Z:\";
        static string? Mapping(string drive) => drive == "Z:" ? unc : null;
        Check(LocalFile.NormalizeRoot(mapped, Mapping) == unc && LocalFile.NormalizeRoot(unc + @"\") == unc &&
              LocalFile.NormalizeRoot(mapped + @"旅行\夏天\", Mapping) == unc + @"\旅行\夏天" &&
              LocalFile.IsNetwork(unc), "UNC and simulated mapped drive normalize before registration");
        Check(LocalFile.SamePath(unc, @"\\?\UNC\EXAMPLE.INVALID\PHOTOS\") &&
              LocalFile.SamePath(unc, @"\\?\Z:\", Mapping) &&
              LocalFile.SamePath(unc, @"Z:\", Mapping) &&
              !LocalFile.SamePath(unc, unc + "-other") &&
              !LocalFile.SamePath(unc, @"\\?\GLOBALROOT\Device\HarddiskVolume1"),
              "normalized UNC and mapped final handles must match exactly");
        foreach (var bad in new[] { @"..\a", @"\rooted", "Z:a", @"\\?\Z:\a", @"//./Z:/a",
                     @"\\?\UNC\example.invalid\photos", @"\\example.invalid", @"\\example.invalid\",
                     unc + @"\.PHOTODESK-TRASH\deep", unc + @"\.photodesk-trash\..\a",
                     unc + @"\a\.photodesk-trash.", @"Z:\.photodesk-trash\a" })
            Reject(() => LocalFile.NormalizeRoot(bad, Mapping));
        Reject(() => LocalFile.NormalizeRoot(mapped, _ => "relative"));
        Reject(() => LocalFile.NormalizeRoot(mapped + "photos", _ => @"\\example.invalid"));
        Reject(() => LocalFile.NormalizeRoot(mapped, _ => unc + @"\.PhotoDesk-trash\deep"));
        Check(LocalFile.Reason(unc, new Win32Exception(53)).Contains("请检查 NAS 连接") &&
              LocalFile.Reason(unc, new UnauthorizedAccessException()).Contains("请先在资源管理器中打开该共享并记住凭据"),
              "unsafe paths rejected and actionable network errors");
        var batch = Trash.NewBatch();
        var root = new Folder(unc, false);
        var path = unc + @"\目录\照片.jpg";
        var sample = new Photo("id", path, new Stamp("test", 1, 1), new(1, 1, 1, "", null, null, false), "v1");
        var plan = Trash.Plan(sample, [root with { Recursive = true }], batch);
        Check(plan.After?.ReadPath == Path.Combine(unc, Trash.Bin, batch, @"目录\照片.jpg") &&
              root.Contains(unc + @"\照片.jpg") && !root.Contains(path) &&
              Trash.PlanRestore(plan.After).After!.ReadPath == path,
              "UNC share and nested trash plans round trip without an empty path component");
    }

    static Ticket Key(Photo p) => new(p.Id, p.Version);

    static async Task<Scan> Rescan(Catalog db, Folder root, LiveCopies? copies = null)
    {
        var scan = db.CreateScan();
        await scan.Run(root, db.Snapshot(), batch =>
        {
            foreach (var item in batch) copies?.RequireCopy(item.Path, item.Stamp);
            db.Merge(batch);
            return Task.CompletedTask;
        }, default);
        db.Finish(root, scan);
        return scan;
    }

    public static async Task Identities(string home, string fixture)
    {
        var folder = new Folder(Directory.CreateDirectory(Path.Combine(home, "migration")).FullName, true);
        var path = Path.Combine(folder.Path, "照片.jpg");
        File.Copy(fixture, path);
        using var db = new Catalog(Path.Combine(home, "migration-db"));
        db.Register(folder);
        db.Register(new(folder.Path.ToUpperInvariant() + @"\", true));
        Check(db.Folders.Count == 1, "same root with alternate case and trailing separator deduplicated");
        Photo old;
        using (var file = LocalFile.OpenScanned(path, out var current, out var legacy))
        {
            Check(legacy != null && current.Identity != legacy &&
                  LocalFile.FileId(true, 1, 0, 0, legacy) == legacy &&
                  LocalFile.FileId(false, 1, 1, 2, legacy) == legacy &&
                  LocalFile.FileId(true, 1, 0, 0, null) == null, "128-bit ID, zero or failed ID falls back to 64-bit index");
            var oldStamp = current with { Identity = legacy! };
            old = db.Merge([new(path, oldStamp, Imaging.ReadInfo(file, current))]).Single();
            old = db.Edit(Key(old), 5);
            var plan = Trash.Plan(old, db.Folders, Trash.NewBatch());
            var operation = db.Begin(plan);
            Check(await db.ReconcileOneAsync(operation, default) == "cancelled" && db.Photos[old.Id] == old,
                "pending move with old identity matches the same handle and keeps ratings");
        }
        await Rescan(db, folder);
        var upgraded = db.Photos[old.Id];
        Check(upgraded.Stamp.Identity != old.Stamp.Identity && upgraded.Stars == 5 &&
              upgraded.Version == old.Version, "legacy identity upgrade keeps score and version");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(2));
        await Rescan(db, folder);
        var changed = db.Photos[old.Id];
        Check(changed.Stars == 5 && changed.Version != old.Version,
            "same identity with changed content stamp keeps score and updates version");
        File.SetLastWriteTimeUtc(path, DateTime.FromFileTimeUtc(old.Stamp.Written));
        db.Merge([new(path, old.Stamp, old.Info)]);
        db.Edit(Key(db.Photos[old.Id]), 5);
        File.Move(path, path + ".old");
        File.Copy(fixture, path);
        File.SetLastWriteTimeUtc(path, DateTime.FromFileTimeUtc(old.Stamp.Written));
        await Rescan(db, folder);
        var replaced = db.Photos[old.Id];
        Check(replaced.Stars == 0 && replaced.Version != old.Version,
            "same size and time at legacy path cannot inherit an unrelated file's rating");

        // Fast startup scan reuses only verified, up-to-date, online records with matching size and timestamp.
        var fresh = db.Photos[old.Id];
        Check(Scan.CanReuseUnchanged(fresh.Stamp.Bytes, fresh.Stamp.Written, fresh.Path, fresh), "fast startup reuses unchanged photo");
        Check(!Scan.CanReuseUnchanged(fresh.Stamp.Bytes + 1, fresh.Stamp.Written, fresh.Path, fresh), "fast startup reopens changed size");
        Check(!Scan.CanReuseUnchanged(fresh.Stamp.Bytes, fresh.Stamp.Written + 1, fresh.Path, fresh), "fast startup reopens changed mtime");
        Check(!Scan.CanReuseUnchanged(fresh.Stamp.Bytes, fresh.Stamp.Written, fresh.Path, fresh with { Offline = true }), "fast startup reopens offline photo");
        Check(!Scan.CanReuseUnchanged(fresh.Stamp.Bytes, fresh.Stamp.Written, fresh.Path, fresh with { Info = fresh.Info with { MetaVersion = 1 } }), "fast startup reopens stale metaVersion");
        Check(!Scan.CanReuseUnchanged(fresh.Stamp.Bytes, fresh.Stamp.Written, fresh.Path, fresh with { Stamp = fresh.Stamp with { Identity = old.Stamp.Identity } }), "fast startup reopens legacy identity");

        var bytes = new byte[150000];
        using var stream = File.Create(Path.Combine(folder.Path, "fingerprint.bin"));
        stream.Write(bytes);
        stream.Position = 27;
        string Fingerprint(long ticks = 1) => LocalFile.Fingerprint(stream.SafeFileHandle, bytes.Length, ticks);
        var fingerprint = Fingerprint();
        Check(fingerprint.StartsWith("h:") && Fingerprint(2) != fingerprint && stream.Position == 27,
            "sampled SHA-256 includes timestamp and preserves stream position");
        RandomAccess.Write(stream.SafeFileHandle, new byte[] { 1 }, bytes.Length - 1);
        var tail = Fingerprint();
        RandomAccess.Write(stream.SafeFileHandle, new byte[] { 1 }, 0);
        Check(tail != fingerprint && Fingerprint() != tail, "both ends of photo contribute to fallback identity");
    }

    static async Task StopAndRestart(Folder root)
    {
        using var stop = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var full = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0, peak = 0;
        Found Read(string path, Photo? old)
        {
            var active = Interlocked.Increment(ref reads);
            lock (release) peak = Math.Max(active, peak);
            try
            {
                if (active == 4) full.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(10));
                return Scan.Read(path, old);
            }
            finally { Interlocked.Decrement(ref reads); }
        }
        var known = new Dictionary<string, Photo>();
        var old = new Scan(network: true, read: Read);
        var first = old.Run(root, known, _ => Task.CompletedTask, stop.Token);
        var fresh = new Scan(network: true, read: Read);
        Task restarted;
        try
        {
            await full.Task.WaitAsync(TimeSpan.FromSeconds(5));
            stop.Cancel();
            try { await first.WaitAsync(TimeSpan.FromSeconds(1)); }
            catch (OperationCanceledException) { }
            restarted = fresh.Run(root, known, _ => Task.CompletedTask, default);
            await Task.Delay(250);
        }
        finally { release.Set(); }
        await restarted;
        Check(peak == 4 && old.Cancelled && old.Seen.Count == 0 && fresh.Seen.Count == 40,
            "restart shares four network slots while cancelled file reads drain");
    }

    static async Task ExcludedRoots(string home, Folder parent, string[] exclusions)
    {
        var store = Path.Combine(home, "excluded-db");
        var roots = exclusions.Select(name => new Folder(Path.Combine(parent.Path, name), true)).ToList();
        foreach (var root in roots.ToArray())
        {
            var child = Directory.CreateDirectory(Path.Combine(root.Path, "nested"));
            roots.Add(new Folder(child.FullName, true));
        }
        using (var db = new Catalog(store))
            foreach (var root in roots) Reject(() => db.Register(root));
        var excludedPhoto = new Photo("legacy", Path.Combine(roots[1].Path, "skip.jpg"), new Stamp("legacy", 1, 1),
            new Details(1, 1, 1, "", null, null, false), "version", 4);
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(store, "photos.db"), Pooling = false }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO photos VALUES ('legacy',$body)";
            cmd.Parameters.AddWithValue("$body", JsonSerializer.Serialize(excludedPhoto));
            cmd.ExecuteNonQuery();
            foreach (var root in roots)
            {
                cmd.CommandText = "INSERT INTO roots VALUES ($key,$body)";
                cmd.Parameters.Clear();
                cmd.Parameters.AddWithValue("$key", root.Path.ToUpperInvariant());
                cmd.Parameters.AddWithValue("$body", JsonSerializer.Serialize(root));
                cmd.ExecuteNonQuery();
            }
        }
        using (var db = new Catalog(store))
        {
            Check(db.Folders.Count == roots.Count && !db.Active(excludedPhoto), "legacy system roots remain detachable with hidden rows");
            try { db.RequirePreview(Key(excludedPhoto)); throw new Exception("Excluded photo was previewable"); }
            catch (InvalidOperationException) { }
            foreach (var root in db.Folders.ToArray())
            {
                var scan = await Rescan(db, root);
                if (scan.FoundCount != 0 || scan.Skipped != 1) throw new Exception("Scanned a legacy system root");
                db.Detach(root);
            }
        }
        using var again = new Catalog(store);
        Check(again.Folders.Count == 0 && again.Photos.Values.Single() == excludedPhoto,
            "direct and nested system roots rejected without reading or changing old photos");
    }

    public static async Task BoundedScan(string home, string fixture)
    {
        var root = new Folder(Directory.CreateDirectory(Path.Combine(home, "bounded")).FullName, true);
        var exclusions = new[] { "$recycle.BIN", "@EADIR", "#Recycle", "#SNAPSHOT", "@Recycle", ".PhotoDesk-Trash" };
        foreach (var name in exclusions)
        {
            var dir = Directory.CreateDirectory(Path.Combine(root.Path, name));
            File.Copy(fixture, Path.Combine(dir.FullName, "skip.jpg"));
        }
        var skippedPhoto = Path.Combine(root.Path, exclusions[1], "skip.jpg");
        for (int i = 0; i < 40; i++) File.Copy(fixture, Path.Combine(root.Path, $"{i}.jpg"));
        var junction = Path.Combine(root.Path, "junction");
        var outside = Directory.CreateDirectory(Path.Combine(home, "outside-scan")).FullName;
        File.Copy(fixture, Path.Combine(outside, "external.jpg"));
        using var link = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{junction}\" \"{outside}\"")
            { UseShellExecute = false })!;
        await link.WaitForExitAsync();
        if (link.ExitCode != 0) throw new InvalidOperationException("Cannot create isolated junction");
        try
        {
            int reads = 0, peakReads = 0;
            var counts = new List<int>();
            var scan = new Scan(network: true, read: (path, old) =>
            {
                var count = Interlocked.Increment(ref reads);
                lock (exclusions) peakReads = Math.Max(peakReads, count);
                try { Thread.Sleep(5); return Scan.Read(path, old); }
                finally { Interlocked.Decrement(ref reads); }
            });
            await scan.Run(root, new Dictionary<string, Photo>(), batch =>
            {
                counts.Add(batch.Count);
                return Task.CompletedTask;
            }, default);
            Check(peakReads is > 1 and <= 4 && counts[0] == 12 && counts.Sum() == 40 &&
                  !scan.Seen.Contains(skippedPhoto) && scan.Seen.Count == 40 && scan.FoundCount == 40,
                "bounded network reads, 12 first, junctions and all excluded directories skipped");
            using var release = new ManualResetEventSlim();
            int calls = 0, first = 0;
            var stalled = new Scan(read: (path, old) =>
            {
                if (Interlocked.Increment(ref calls) >= 2) release.Wait(TimeSpan.FromSeconds(2));
                return Scan.Read(path, old);
            });
            await stalled.Run(root, new Dictionary<string, Photo>(), batch =>
            {
                if (batch.Count != 0 && !release.IsSet) { first = batch.Count; release.Set(); }
                return Task.CompletedTask;
            }, default);
            Check(first == 1 && stalled.Seen.Count == 40, "slow second read cannot hold back the first thumbnail");
            await StopAndRestart(root);
            await ExcludedRoots(home, root, exclusions);
            using var db = new Catalog(Path.Combine(home, "bounded-db"));
            Reject(() => db.Register(new(junction, true)));
            db.Register(root);
            await Rescan(db, root);
            var photo = db.Photos.Values.First();
            File.SetAttributes(photo.Path, FileAttributes.ReadOnly);
            try { db.Edit(Key(photo), 5); }
            finally { File.SetAttributes(photo.Path, FileAttributes.Normal); }
            using var stop = new CancellationTokenSource();
            var cancelled = new Scan();
            try
            {
                await cancelled.Run(root, new Dictionary<string, Photo>(), batch =>
                {
                    db.Merge(batch);
                    stop.Cancel();
                    return Task.CompletedTask;
                }, stop.Token);
                throw new Exception("Scan ignored cancellation");
            }
            catch (OperationCanceledException) { }
            Check(db.Finish(root, cancelled).Count == 0 && db.Photos.Values.All(p => !p.Offline),
                "stopping scan never marks unvisited files offline");
            // Wait briefly for the detached cancelled Produce task to close any in-flight file handle on Windows.
            for (int attempt = 0; ; attempt++)
            {
                try { Directory.Move(root.Path, root.Path + "-offline"); break; }
                catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 40)
                { await Task.Delay(25); }
            }
            await Rescan(db, root);
            Check(db.Photos[photo.Id] is { Stars: 5, Offline: true }, "offline retains read-only rating");
            Directory.Move(root.Path + "-offline", root.Path);
            await Rescan(db, root);
            Check(db.Photos[photo.Id] is { Stars: 5, Offline: false }, "refresh recovers rating");

            var session = new Session(db, System.Windows.Threading.Dispatcher.CurrentDispatcher, () => null, _ => {}, default);
            Task Send(object request) => session.Receive(JsonSerializer.Serialize(request));
            await Task.WhenAll(
                Send(new { action = "edit", photo.Id, photo.Version, stars = 0 }),
                Send(new { action = "edit", photo.Id, photo.Version, stars = 3 }),
                Send(new { action = "recycle", items = new[] { Key(photo) } }));
            Check(db.Photos[photo.Id] is { Stars: 3, Trashed: true }, "direct recycle waits for prior ratings");
            var next = db.Photos.Values.First(p => !p.Trashed);
            var edits = new[] { 5, 0, 3 }.Select(stars =>
                Send(new { action = "edit", next.Id, next.Version, stars })).ToArray();
            await session.StopAndDrain();
            await Send(new { action = "edit", next.Id, next.Version, stars = 1 });
            using var reopened = new Catalog(Path.Combine(home, "bounded-db"));
            Check(reopened.Photos[next.Id].Stars == 3, "close drains accepted edits in order and refuses later writes");
            await Task.WhenAll(edits);
        }
        finally { Directory.Delete(junction); }
    }
}
