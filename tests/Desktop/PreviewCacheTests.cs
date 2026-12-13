using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using PhotoDesk;

internal static class PreviewCacheTests
{
    static void Check(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException(what);
        Console.WriteLine("PASS " + what);
    }

    static Photo Add(Catalog db, string home, string fixture)
    {
        var root = new Folder(Directory.CreateDirectory(Path.Combine(home, "photos")).FullName, true);
        db.Register(root);
        var copy = Path.Combine(root.Path, "copy.jpg");
        File.Copy(fixture, copy);
        return db.Merge([Scan.Read(copy, null)]).Single();
    }

    public static async Task RestartAndEvict(string home, string fixture)
    {
        var dir = Path.Combine(home, "previews");
        var folder = Path.Combine(dir, "cache");
        using var db = new Catalog(dir);
        var p = Add(db, dir, fixture);
        var cache = new PreviewCache(dir);
        var assets = new Assets(db, cache);
        var thumb = await assets.Preview(p, 512);
        var file = Directory.GetFiles(folder, "*.jpg").Single();
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-5));
        var large = await assets.Preview(p, 3072);
        Check(!large.SequenceEqual(thumb) && Directory.GetFiles(folder, "*.jpg").Length == 2,
            "both preview sizes persisted");

        int decodeCalls = 0;
        byte[] Decode(Photo photo, int edge)
        {
            Interlocked.Increment(ref decodeCalls);
            return Imaging.Decode(photo, edge);
        }
        var reopened = new PreviewCache(dir);
        var hot = new Assets(db, reopened, Decode);
        File.Move(p.Path, p.Path + ".away");
        try
        {
            Check((await hot.Preview(p, 3072)).SequenceEqual(large) &&
                  (await hot.Preview(p with { Offline = true }, 512)).SequenceEqual(thumb) && decodeCalls == 0,
                  "offline restart serves exact previews without decoding");
        }
        finally { File.Move(p.Path + ".away", p.Path); }
        var changed = p with { Version = Guid.NewGuid().ToString("N") };
        Check(await reopened.ReadAsync(changed, 512) == null &&
              await reopened.ReadAsync(p with { Path = Path.ChangeExtension(p.Path, ".jpeg") }, 512) == null,
              "cache key includes version and extension");

        var wrongKey = Path.Combine(folder, PreviewCache.Name(changed, 512));
        File.Copy(file, wrongKey);
        var swapped = new PreviewCache(dir);
        Check(await swapped.ReadAsync(changed, 512) == null && !File.Exists(wrongKey),
              "swapped cache file cannot leak an earlier version");
        var budget = new FileInfo(Directory.GetFiles(folder).Single(x => x != file)).Length;
        var limited = new PreviewCache(dir, budget);
        long Bytes() => new DirectoryInfo(folder).GetFiles().Sum(f => f.Length);
        Check(await limited.ReadAsync(p, 512) == null && await limited.ReadAsync(p, 3072) != null &&
              Bytes() <= budget, "startup evicts least recently modified preview");
        await limited.WriteAsync(changed, 512, thumb);
        Check(await limited.ReadAsync(p, 3072) == null && await limited.ReadAsync(changed, 512) != null &&
              Bytes() <= budget, "write enforces preview byte budget");
        await limited.WriteAsync(p, 3072, new byte[budget + 1]);
        Check(await limited.ReadAsync(p, 3072) == null && Bytes() <= budget, "oversized preview bypasses disk");

        var corrupt = Directory.GetFiles(folder).Single();
        var bytes = File.ReadAllBytes(corrupt);
        bytes[bytes.Length / 2] ^= 0x40;
        File.WriteAllBytes(corrupt, bytes);
        var repair = new Assets(db, limited, Decode);
        Check((await repair.Preview(changed, 512)).SequenceEqual(thumb) && decodeCalls == 1 &&
              (await limited.ReadAsync(changed, 512))!.SequenceEqual(thumb) && Bytes() <= budget,
              "damaged preview is detected and regenerated");

        var other = Path.Combine(folder, "personal.jpg");
        File.Copy(fixture, other);
        var zero = new PreviewCache(dir, 0);
        await zero.RemoveAsync(changed.Id);
        Check(Directory.GetFiles(folder).Single() == other && File.ReadAllBytes(other).SequenceEqual(File.ReadAllBytes(fixture)),
            "eviction and ID removal leave unrelated photos untouched");

        var locked = Directory.CreateDirectory(Path.Combine(home, "blocked-cache")).FullName;
        File.WriteAllText(Path.Combine(locked, "cache"), "unrelated");
        var blocked = new Assets(db, new PreviewCache(locked), Decode);
        Check((await blocked.Preview(p, 512)).SequenceEqual(thumb) &&
              (await blocked.Preview(p, 512)).SequenceEqual(thumb) && decodeCalls == 2 &&
              File.ReadAllText(Path.Combine(locked, "cache")) == "unrelated",
              "unwritable cache falls back to memory");

        var outside = Path.Combine(home, "outside-cache");
        var external = new PreviewCache(outside);
        await external.WriteAsync(p, 512, thumb);
        var target = Path.Combine(outside, "cache");
        var junction = Directory.CreateDirectory(Path.Combine(home, "junction", "cache")).FullName;
        TrashTests.Junction(junction, target);
        try
        {
            var linked = new PreviewCache(Path.GetDirectoryName(junction)!);
            var hit = await linked.ReadAsync(p, 512);
            await linked.WriteAsync(changed, 3072, large);
            await linked.RemoveAsync(p.Id);
            Check(hit == null && Directory.GetFiles(target).Length == 1 &&
                  (await external.ReadAsync(p, 512))!.SequenceEqual(thumb),
                  "cache refuses junction for reads, writes and deletion");
        }
        finally { Directory.Delete(junction); }
    }

    public static async Task DelayedDecode(string home, string fixture)
    {
        var dir = Path.Combine(home, "late-preview");
        using var db = new Catalog(dir);
        var p = Add(db, dir, fixture);
        var cache = new PreviewCache(dir);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim(false);
        int decodes = 0;
        var assets = new Assets(db, cache, (photo, edge) =>
        {
            var bytes = Imaging.Decode(photo, edge);
            if (edge == 512)
            {
                Interlocked.Increment(ref decodes);
                entered.TrySetResult();
                if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            }
            return bytes;
        });
        var session = new Session(db, Dispatcher.CurrentDispatcher, () => null, _ => {}, default, assets);
        Ticket Key(Photo q) => new(q.Id, q.Version);
        Task Send(object command) => session.Receive(JsonSerializer.Serialize(command));

        var large = await assets.Preview(p, 3072);
        async Task Recycle()
        {
            db.Edit(Key(p), null, true);
            await Send(new { action = "recycle", items = new[] { Key(p) } });
            Check(db.Photos[p.Id].Trashed, "preview test photo moved to recycle bin");
        }
        await Recycle();
        var replacement = Add(db, dir, fixture);
        await assets.Preview(replacement, 3072);
        File.Move(replacement.Path, replacement.Path + ".away");
        db.Finish(db.Folders.Single(), new Scan());
        await Send(new { action = "restore", item = Key(p) });
        Check(!db.Photos.ContainsKey(replacement.Id) && await cache.ReadAsync(replacement, 3072) == null &&
              (await cache.ReadAsync(p, 3072))!.SequenceEqual(large), "restore keeps original preview and removes stale row cache");
        await Recycle();
        var stored = db.Photos[p.Id];
        var delayed = assets.Preview(stored, 512);
        var shared = assets.Preview(stored, 512);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Send(new { action = "emptyBin", items = new[] { Key(p) } });
            Check(!db.Photos.ContainsKey(p.Id) && await cache.ReadAsync(p, 3072) == null, "committed purge invalidates disk");
        }
        finally { resume.Set(); }
        foreach (var request in new[] { delayed, shared })
        {
            try { await request; throw new Exception("late preview was served after purge"); }
            catch (FileNotFoundException) { }
        }
        Check(decodes == 1 && await cache.ReadAsync(p, 512) == null &&
              Directory.GetFiles(Path.Combine(dir, "cache")).Length == 0,
              "coalesced delayed decode cannot repopulate removed previews");
        try { await assets.Preview(p, 3072); throw new Exception("purged preview still in memory"); }
        catch (FileNotFoundException) { }

        p = Add(db, dir, fixture);
        await assets.Preview(p, 3072);
        await Recycle();
        var path = db.Photos[p.Id].ReadPath;
        File.Move(path, path + ".away");
        await Send(new { action = "refreshBin" });
        var folder = Path.Combine(dir, "cache");
        var orphan = Directory.GetFiles(folder).Single();
        using (File.Open(orphan, FileMode.Open, FileAccess.Read, FileShare.None))
            await Send(new { action = "forgetMissing", item = Key(p) });
        Check(!db.Photos.ContainsKey(p.Id) && await cache.ReadAsync(p, 3072) == null &&
              File.Exists(orphan) && File.Exists(path + ".away"),
              "forget invalidates an in-use preview and leaves the moved photo intact");
        var keep = Add(db, dir, fixture);
        await assets.Preview(keep, 3072);
        var unexpected = Path.Combine(folder, PreviewCache.Name(p, 512));
        File.Copy(fixture, unexpected);
        var interrupted = Path.Combine(folder, $"pd1.{Guid.NewGuid():N}.tmp");
        File.Copy(orphan, interrupted);
        var next = new PreviewCache(dir, liveIds: db.Photos.Keys.ToHashSet());
        Check(await next.ReadAsync(p, 3072) == null && !File.Exists(orphan) && !File.Exists(interrupted) &&
              await next.ReadAsync(keep, 3072) != null &&
              File.ReadAllBytes(unexpected).SequenceEqual(File.ReadAllBytes(fixture)),
              "startup removes only orphaned owned previews after a lock or crash");

        p = keep;
        await Recycle();
        var purge = Trash.PlanPurge(db.Photos[p.Id]);
        var op = db.Begin(purge);
        Trash.Execute(purge);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(dir, "photos.db"), Pooling = false }.ToString());
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "CREATE TRIGGER fail BEFORE DELETE ON photos BEGIN SELECT RAISE(ABORT,'fail'); END";
        cmd.ExecuteNonQuery();
        try { db.Complete(op, null, "purged"); throw new Exception("Expected commit failure"); }
        catch (SqliteException) { }
        Check(db.Photos.ContainsKey(p.Id) && (await cache.ReadAsync(p, 3072))!.SequenceEqual(large),
            "rolled-back purge keeps its preview");
        cmd.CommandText = "DROP TRIGGER fail";
        cmd.ExecuteNonQuery();
        await Send(new { action = "refreshBin" });
        Check(!db.Photos.ContainsKey(p.Id) && await cache.ReadAsync(p, 3072) == null &&
              Directory.GetFiles(folder).Single() == unexpected, "reconciled purge removes the preview after commit");
    }
}
