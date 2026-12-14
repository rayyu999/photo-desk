using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoDesk;

internal static class TrashTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Expected invalid operation");
    }

    public static void LegacyCatalog(string home, string fixture)
    {
        var dir = Directory.CreateDirectory(Path.Combine(home, "legacy")).FullName;
        var root = new Folder(dir, true);
        var path = Path.Combine(dir, "rated.jpg");
        File.Copy(fixture, path);
        using var sample = LocalFile.Open(path, out var stamp);
        var info = Imaging.ReadInfo(sample, stamp);
        string Legacy(string id, string file) => JsonSerializer.Serialize(new
        {
            Id = id, Path = file, Stamp = stamp, Info = info, Version = "v1",
            Stars = 5, Marked = true, Offline = false
        });

        var batch = "20261213-120000-abcd";
        var trash = Directory.CreateDirectory(Path.Combine(dir, ".photodesk-trash", batch)).FullName;
        var original = Path.Combine(dir, "old.jpg");
        var moved = Path.Combine(trash, "old.jpg");
        File.Copy(fixture, moved);
        using var stored = LocalFile.Open(moved, out var movedStamp);
        var old = new Photo("old", original, movedStamp, info, "v2", 4,
            Trashed: true, TrashRoot: dir, TrashPath: moved, TrashBatch: batch, TrashAt: DateTimeOffset.UtcNow);
        var connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(dir, "photos.db"), Pooling = false };
        RuntimeHelpers.RunClassConstructor(typeof(Catalog).TypeHandle); // Initialize SQLite before seeding v0.1.
        using var db = new SqliteConnection(connection.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE photos (id TEXT PRIMARY KEY, body TEXT NOT NULL);
            CREATE TABLE roots (key TEXT PRIMARY KEY, body TEXT NOT NULL);
            CREATE TABLE journal (op TEXT PRIMARY KEY, photo TEXT NOT NULL, state TEXT NOT NULL, created TEXT DEFAULT CURRENT_TIMESTAMP);
            INSERT INTO roots VALUES ($key,$root);
            INSERT INTO photos VALUES ('rated',$rated), ('pending',$pending), ('old',$old);
            INSERT INTO journal(op,photo,state) VALUES ('a',$pending,'pending'), ('b',$history,'recycled');
            """;
        cmd.Parameters.AddWithValue("$key", dir.ToUpperInvariant());
        cmd.Parameters.AddWithValue("$root", JsonSerializer.Serialize(root));
        cmd.Parameters.AddWithValue("$rated", Legacy("rated", path));
        cmd.Parameters.AddWithValue("$pending", Legacy("pending", Path.Combine(dir, "pending.jpg")));
        cmd.Parameters.AddWithValue("$history", Legacy("history", Path.Combine(dir, "history.jpg")));
        cmd.Parameters.AddWithValue("$old", JsonSerializer.Serialize(old));
        cmd.ExecuteNonQuery();
        db.Close();

        var ticket = new Ticket(old.Id, old.Version);
        using (var catalog = new Catalog(dir))
        {
            var p = catalog.Photos["rated"];
            Check(catalog.Active(p) && File.Exists(path) && p.Stars == 5 && catalog.Interrupted == 1, "v0.1 photo and pending journal");
            Check(!catalog.Active(old) && !catalog.Snapshot().ContainsKey(original), "trash excluded from gallery");
            Reject(() => catalog.Edit(ticket, 1));
            Reject(() => catalog.Require(ticket));
            catalog.Finish(root, new Scan { Seen = { path } });
            Check(catalog.RequireTrash(ticket) == old, "scan does not mark trash offline");
            File.Copy(fixture, original);
            using var copy = LocalFile.Open(original, out var now);
            var replacement = catalog.Merge([new(original, now, info)]).Single();
            Check(old.Id != replacement.Id && replacement.Stars == 0, "reimport allocates a separate ID");
        }
        using (var catalog = new Catalog(dir))
        {
            var p = catalog.Photos["rated"];
            Check(catalog.Active(p) && p.Stars == 5 && catalog.Interrupted == 0 &&
                catalog.Photos["pending"] is { Offline: true } &&
                !catalog.Photos.ContainsKey("history"), "legacy data stable on second open");
            var rated = new Ticket(p.Id, p.Version);
            Check(catalog.Edit(rated, 3).Stars == 3 && File.Exists(path), "legacy marks do not hide photos or block rating");
            var replacement = catalog.Snapshot()[original];
            Check(old.Id != replacement.Id && catalog.RequireTrash(ticket) == old, "both records survive restart");
            Reject(() => catalog.RequireTrash(new(replacement.Id, replacement.Version)));
            Reject(() => catalog.RequireTrash(new(old.Id, "stale")));
            catalog.Detach(root);
            using var read = LocalFile.Verified(catalog.RequireTrash(ticket));
            Check(read.Name == moved, "detached trash reads its own copy");
        }
        db.Open();
        cmd.CommandText = "SELECT count(*) FROM journal WHERE detail IS NULL AND ((op='a' AND state='interrupted') OR (op='b' AND state='recycled'))";
        Check((long)cmd.ExecuteScalar()! == 2, "journal migrated with history intact");
    }

    static string Hash(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));

    static Photo Sample(string fixture, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(fixture, path);
        using var stream = LocalFile.Open(path, out var stamp);
        return new(Guid.NewGuid().ToString(), path, stamp, Imaging.ReadInfo(stream, stamp), "v1", 4);
    }

    static void Refused(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return; }
        throw new Exception("Unsafe operation succeeded");
    }

    public static void RoundTrip(string home, string fixture)
    {
        var root = new Folder(Path.Combine(home, "旅行"), true);
        var child = new Folder(Path.Combine(root.Path, "海边"), true);
        var id = Trash.NewBatch();
        var folders = new[] { Path.Combine(child.Path, "甲"), Path.Combine(child.Path, "乙"), root.Path };
        var plans = folders.Select(dir => Trash.Plan(
            Sample(fixture, Path.Combine(dir, "风景.jpg")), [root, child], id)).ToArray();
        var expected = Hash(fixture);
        var receipts = new Dictionary<string, ManifestReceipt>();
        using (var batch = new Trash.Batch())
        {
            foreach (var plan in plans) batch.Execute(plan);
            Check(Trash.WriteManifest(plans.Select(p => p.After!), r => receipts.Add(r.Root, r)).Count == 0, "manifest per root");
        }
        var scan = new Scan();
        scan.Run(root, new Dictionary<string, Photo>(), _ => Task.CompletedTask, default).GetAwaiter().GetResult();
        Check(scan.FoundCount == 0, "scan excludes trash");
        using (var catalog = new Catalog(Path.Combine(home, "scan-db")))
            Refused(() => catalog.Register(new(Path.GetDirectoryName(plans[0].After!.ReadPath)!, true)));
        var moved = plans[0].After!;
        Check(moved.TrashRoot == child.Path && Hash(moved.TrashPath!) == expected &&
            plans[1].After!.TrashPath != moved.TrashPath && !File.Exists(moved.Path), "longest root, Unicode and duplicate names");
        var json = Path.Combine(child.Path, ".photodesk-trash", id, "manifest.json");
        using var manifest = JsonDocument.Parse(File.ReadAllText(json));
        Check(manifest.RootElement.GetProperty("items").GetArrayLength() == 2, "successful child root moves only");
        Directory.Delete(Path.GetDirectoryName(moved.Path)!);
        var restore = Trash.PlanRestore(moved);
        Trash.Execute(restore);
        var restored = restore.After!;
        Check(restored.Stars == 4 && restored.Version == moved.Version && Hash(restored.Path) == expected,
            "restore rebuilds parents and retains rating and version");
        var second = plans[1].After!;
        var newOriginal = second.Path;
        File.WriteAllText(newOriginal, "new");
        var hash = Hash(newOriginal);
        Refused(() => Trash.Execute(Trash.PlanRestore(second)));
        Check(Hash(newOriginal) == hash && Hash(second.ReadPath) == expected, "restore conflict preserves both files");
        Trash.Execute(Trash.PlanPurge(second), receipts[child.Path]);
        Check(File.Exists(newOriginal) && Hash(newOriginal) == hash && !File.Exists(second.ReadPath) &&
            !Directory.Exists(Path.GetDirectoryName(json)), "purge leaves replacement and cleans empty batch");
        var third = plans[2].After!;
        var other = Path.GetDirectoryName(third.ReadPath)!;
        var sentinel = Path.Combine(other, "unknown.txt");
        File.WriteAllText(sentinel, "keep");
        Trash.Execute(Trash.PlanPurge(third), receipts[root.Path]);
        Check(File.ReadAllText(sentinel) == "keep", "unregistered sentinel preserved");
    }

    public static void RefuseUnsafeTarget(string home, string fixture)
    {
        var root = new Folder(Path.Combine(home, "unsafe"), true);
        var photo = Sample(fixture, Path.Combine(root.Path, "sample.jpg"));
        TrashPlan Plan() => Trash.Plan(photo, [root], Trash.NewBatch());
        Refused(() => Trash.Plan(photo, [root], @"..\outside"));
        Refused(() => Trash.Plan(photo with { Path = Path.Combine(root.Path, "..", "outside.jpg") }, [root], Trash.NewBatch()));
        var occupied = Plan();
        Directory.CreateDirectory(Path.GetDirectoryName(occupied.After!.ReadPath)!);
        Refused(() => Trash.Execute(occupied));
        Refused(() => Trash.Plan(photo with { Path = photo.Path + ".txt" }, [root], Trash.NewBatch()));
        var plan = Plan();
        File.SetAttributes(photo.Path, FileAttributes.ReadOnly);
        try { Refused(() => Trash.Execute(plan)); }
        finally { File.SetAttributes(photo.Path, FileAttributes.Normal); }
        plan = Plan();
        File.Move(photo.Path, photo.Path + ".old");
        File.Copy(fixture, photo.Path);
        Refused(() => Trash.Execute(plan));
        Check(Hash(photo.Path) == Hash(fixture), "collision, unsupported, readonly and changed source refused");
        File.Delete(photo.Path);
        File.Move(photo.Path + ".old", photo.Path);
        plan = Plan();
        Trash.Execute(plan);
        var moved = plan.After!;
        var manifest = Path.Combine(Path.GetDirectoryName(moved.ReadPath)!, "manifest.json");
        File.WriteAllText(manifest, "unrelated");
        Check(Trash.WriteManifest([moved]).Count == 1, "unrelated manifest causes warning");
        var purge = Trash.PlanPurge(moved);
        File.Move(moved.ReadPath, moved.ReadPath + ".old");
        File.Copy(fixture, moved.ReadPath);
        Refused(() => Trash.Execute(purge));
        Check(Hash(moved.ReadPath) == Hash(fixture), "changed trash file cannot be purged");
        File.Delete(moved.ReadPath);
        File.Move(moved.ReadPath + ".old", moved.ReadPath);
        var bin = Path.Combine(root.Path, ".photodesk-trash");
        Directory.Move(bin, bin + "-old");
        Refused(() => Trash.Execute(Trash.PlanPurge(moved with { TrashPath = moved.ReadPath.Replace(bin, bin + "-old") })));
        using var link = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
            $"/d /c mklink /J \"{bin}\" \"{bin}-old\"") { UseShellExecute = false })!;
        link.WaitForExit();
        Check(link.ExitCode == 0, "create test junction");
        try { Refused(() => Trash.Execute(purge)); }
        finally { Directory.Delete(bin); }
        Directory.Move(bin + "-old", bin);
        Check(Hash(moved.ReadPath) == Hash(fixture), "fake prefix and junction refused");
        Trash.Execute(purge);
        Check(File.ReadAllText(manifest) == "unrelated", "unknown manifest preserved");

        photo = Sample(fixture, photo.Path);
        var edited = Plan();
        Trash.Execute(edited);
        ManifestReceipt? receipt = null;
        Check(Trash.WriteManifest([edited.After!], r => receipt = r).Count == 0 && receipt != null, "publish manifest for tamper test");
        manifest = Path.Combine(Path.GetDirectoryName(edited.After!.ReadPath)!, "manifest.json");
        var text = File.ReadAllText(manifest).Insert(1, "\"external\":123,");
        File.WriteAllText(manifest, text);
        Trash.Execute(Trash.PlanRestore(edited.After), receipt);
        Check(File.Exists(manifest) && File.ReadAllText(manifest) == text, "in-place JSON edit preserved");

        var race = Plan();
        var external = Directory.CreateDirectory(Path.Combine(home, "outside")).FullName;
        var target = Path.GetDirectoryName(race.After!.ReadPath)!;
        bool changed = false;
        var batch = new Trash.Batch { BeforeRename = () =>
        {
            Junction(target, external);
            changed = true;
        }};
        try
        {
            Refused(() => batch.Execute(race));
            Check(changed && File.Exists(photo.Path) && !Directory.EnumerateFileSystemEntries(external).Any(),
                "in-place junction after pin leaves photo at source");
        }
        finally
        {
            batch.Dispose();
            if (changed) Directory.Delete(target);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, nint security,
        FileMode mode, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle file, uint code, byte[] input, int size,
        nint output, int outSize, out int returned, nint overlapped);

    internal static void Junction(string path, string target)
    {
        // FSCTL_SET_REPARSE_POINT turns an existing empty directory into a mount point in place.
        using var file = CreateFile(path, 0x40000000, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open, 0x02200000, 0);
        if (file.IsInvalid) throw new System.ComponentModel.Win32Exception();
        var name = @"\??\" + target;
        var paths = Encoding.Unicode.GetBytes(name + "\0" + target + "\0");
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(0xA0000003u);
        writer.Write((ushort)(8 + paths.Length));
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)(name.Length * 2));
        writer.Write((ushort)(name.Length * 2 + 2));
        writer.Write((ushort)(target.Length * 2));
        writer.Write(paths);
        if (!DeviceIoControl(file, 0x900A4, data.ToArray(), (int)data.Length, 0, 0, out _, 0))
            throw new System.ComponentModel.Win32Exception();
    }

    static Ticket Key(Photo p) => new(p.Id, p.Version);

    static Photo AddRated(Catalog db, Folder root, string fixture, string name)
    {
        var sample = Sample(fixture, Path.Combine(root.Path, name + ".jpg"));
        db.Register(root);
        var photo = db.Merge([new(sample.Path, sample.Stamp, sample.Info)]).Single();
        return db.Edit(Key(photo), 4);
    }

    static string State(string dir, string op)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(dir, "photos.db"), Pooling = false }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT state FROM journal WHERE op=$op";
        cmd.Parameters.AddWithValue("$op", op);
        return (string)cmd.ExecuteScalar()!;
    }

    public static async Task ReopenPending(string home, string fixture)
    {
        var dir = Path.Combine(home, "journal");
        var root = new Folder(Path.Combine(dir, "photos"), true);
        async Task Resume(TrashPlan plan, bool execute, string expected, Action? interrupt = null)
        {
            string op;
            using (var db = new Catalog(dir))
            {
                op = db.Begin(plan);
                Check(State(dir, op) == "pending", "pending committed before " + plan.Action);
                if (execute) Trash.Execute(plan);
                interrupt?.Invoke();
            }
            using var reopened = new Catalog(dir);
            await reopened.ReconcileAsync(default);
            Check(State(dir, op) == expected, plan.Action + " reconciled as " + expected);
        }

        Photo photo;
        using (var db = new Catalog(dir)) photo = AddRated(db, root, fixture, "pending");
        var move = Trash.Plan(photo, [root], Trash.NewBatch());
        var stored = move.After!;
        await Resume(move, false, "cancelled");
        Check(File.Exists(photo.Path) && !File.Exists(stored.ReadPath), "unexecuted move never replayed");
        await Resume(move, true, "trashed");
        var restore = Trash.PlanRestore(stored);
        await Resume(restore, false, "cancelled", () => File.Copy(fixture, photo.Path));
        Check(File.Exists(stored.ReadPath) && File.Exists(photo.Path), "restore conflict leaves both paths untouched");
        File.Delete(photo.Path);
        await Resume(restore, true, "restored");
        using (var db = new Catalog(dir)) Check(db.Photos[photo.Id] == restore.After, "restore preserves photo");
        await Resume(move, true, "trashed");
        var purge = Trash.PlanPurge(stored);
        await Resume(purge, false, "interrupted");
        Check(File.Exists(stored.ReadPath), "pending purge never replayed");
        await Resume(purge, false, "interrupted", () => Directory.Move(root.Path, root.Path + ".away"));
        using (var db = new Catalog(dir)) Check(db.Photos[photo.Id].Offline, "inaccessible root retains purge record");
        Directory.Move(root.Path + ".away", root.Path);
        using (var db = new Catalog(dir)) await db.ReconcileAsync(default);
        await Resume(purge, true, "purged");
        using (var db = new Catalog(dir)) Check(!db.Photos.ContainsKey(photo.Id), "confirmed absent purge removed");

        using (var db = new Catalog(dir)) photo = AddRated(db, root, fixture, "lost-result");
        move = Trash.Plan(photo, [root], Trash.NewBatch());
        using (var db = new Catalog(dir))
        {
            var op = db.Begin(move);
            Trash.Execute(move);
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = Path.Combine(dir, "photos.db"), Pooling = false }.ToString());
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "CREATE TRIGGER fail BEFORE UPDATE ON photos BEGIN SELECT RAISE(ABORT,'test'); END";
            cmd.ExecuteNonQuery();
            try { db.Complete(op, move.After, "trashed"); throw new Exception("Expected commit failure"); }
            catch (SqliteException) { }
            Check(State(dir, op) == "pending" && db.Photos[photo.Id] == photo,
                "failed results transaction rolls back journal and keeps memory unchanged");
            cmd.CommandText = "DROP TRIGGER fail";
            cmd.ExecuteNonQuery();
            Directory.Move(root.Path, root.Path + ".away");
            await db.ReconcileAsync(default);
            Check(State(dir, op) == "interrupted" && db.Photos[photo.Id].Offline, "offline move remains unresolved");
        }
        Directory.Move(root.Path + ".away", root.Path);
        using (var db = new Catalog(dir))
        {
            await db.ReconcileAsync(default);
            Check(db.Photos[photo.Id] == move.After && File.Exists(move.After!.ReadPath), "reconnected move verified without replay");
            var replacement = AddRated(db, root, fixture, "lost-result");
            db.Edit(Key(replacement), 2);
            var conflict = Trash.PlanRestore(db.Photos[photo.Id]);
            var op = db.Begin(conflict);
            Refused(() => Trash.Execute(conflict));
            await db.ReconcileAsync(default);
            Check(State(dir, op) == "cancelled" && db.Photos[replacement.Id].Stars == 2 &&
                db.Photos[photo.Id].Stars == 4, "occupied original preserves both ratings");
            File.Move(photo.Path, photo.Path + ".away");
            db.Finish(root, new Scan());
            Check(db.Photos[replacement.Id].Offline, "replacement went offline");
            var restorePlan = Trash.PlanRestore(db.Photos[photo.Id]);
            op = db.Begin(restorePlan);
            Trash.Execute(restorePlan);
            db.Complete(op, restorePlan.After, "restored");
        }
        using (var db = new Catalog(dir))
        {
            Check(db.Photos.Values.Single(p => !p.Trashed && p.Path == photo.Path).Id == photo.Id &&
                db.Snapshot()[photo.Path].Stars == 4 && Hash(photo.Path + ".away") == Hash(fixture),
                "restored ID owns vacated path after reopening without touching displaced file");
        }

        string pending;
        using (var db = new Catalog(dir))
        {
            photo = AddRated(db, root, fixture, "replaced-while-offline");
            move = Trash.Plan(photo, [root], Trash.NewBatch());
            pending = db.Begin(move);
            Trash.Execute(move);
        }
        var newer = Sample(fixture, photo.Path);
        var found = new Found(newer.Path, newer.Stamp, newer.Info);
        stored = move.After!;
        // Deny the probe read access to the destination until the next reopen.
        using (var locked = File.Open(stored.ReadPath, FileMode.Open, FileAccess.Read, FileShare.None))
        using (var db = new Catalog(dir))
        {
            await db.ReconcileAsync(default);
            Check(State(dir, pending) == "interrupted" && db.Photos[photo.Id].Offline &&
                db.Merge([found]).Count == 0 && db.Photos[photo.Id].Stamp == photo.Stamp,
                "inaccessible destination reserves changed source against scan");
        }
        using (var db = new Catalog(dir))
        {
            await db.ReconcileAsync(default);
            Check(State(dir, pending) == "interrupted" && db.Merge([found]).Count == 0 &&
                File.Exists(photo.Path) && File.Exists(stored.ReadPath),
                "readable destination with occupied original remains unresolved");
            File.Move(photo.Path, photo.Path + ".away");
            await db.ReconcileAsync(default);
            using var oldFile = LocalFile.Verified(stored);
            using var newFile = LocalFile.Verified(newer with { Path = photo.Path + ".away" });
            Check(State(dir, pending) == "trashed" && db.RequireTrash(Key(photo)) == stored &&
                oldFile.Length == photo.Stamp.Bytes && newFile.Length == newer.Stamp.Bytes,
                "vacating changed source resolves pending move and preserves both identities");
        }
    }

    public static async Task UndoOnce(string home, string fixture)
    {
        var dir = Path.Combine(home, "session");
        var root = new Folder(Path.Combine(dir, "photos"), true);
        var messages = new List<JsonElement>();
        Session Start(Catalog db) => new(db, System.Windows.Threading.Dispatcher.CurrentDispatcher, () => null,
            s => messages.Add(JsonSerializer.Deserialize<JsonElement>(s)), default);
        async Task<JsonElement> Send(Session session, object request, string expected = "binResult")
        {
            messages.Clear();
            await session.Receive(JsonSerializer.Serialize(request));
            Check(!session.Recycling && messages.Any(m => m.GetProperty("type").GetString() == expected),
                "session unlocked and sent " + expected);
            return messages.Single(m => m.GetProperty("type").GetString() == expected).GetProperty("data");
        }
        Photo first, second;
        string batch;
        object undo;
        using (var db = new Catalog(dir))
        {
            first = AddRated(db, root, fixture, "one");
            second = AddRated(db, root, fixture, "two");
            var failed = AddRated(db, root, fixture, "three");
            var session = Start(db);
            await Send(session, new { action = "recycle", items = Array.Empty<Ticket>() }, "error");
            await Send(session, new { action = "recycle", items = new[] { Key(first), Key(first) } }, "error");
            await Send(session, new { action = "recycle", items = new[] { Key(first), new Ticket(second.Id,"stale") } }, "error");
            await Send(session, new { action = "recycle", items = new[] { Key(first), Key(second) }, selected = new[] { first.Id } }, "error");
            Check(File.Exists(first.Path) && File.Exists(second.Path), "invalid or ambiguous selection never moves any photo");
            File.SetAttributes(failed.Path, FileAttributes.ReadOnly);
            JsonElement result;
            try { result = await Send(session, new { action = "recycle", items = new[] { Key(first), Key(second), Key(failed) } }); }
            finally { File.SetAttributes(failed.Path, FileAttributes.Normal); }
            Check(result.GetProperty("count").GetInt32() == 2 && result.GetProperty("issues").GetArrayLength() == 1 &&
                db.Require(Key(failed)) == failed && File.Exists(failed.Path), "partial recycle keeps failed photo in gallery");
            undo = new { action = "undoBatch", token = result.GetProperty("token").GetString() };
            await Send(session, new { action = "emptyBin", items = new[] { Key(first), Key(first) } }, "error");
            var keep = new[] { second.Id };
            await Send(session, new { action = "emptyBin", items = new[] { Key(first) }, keep }, "error");
            await Send(session, new { action = "emptyBin", items = new[] { Key(first), new Ticket(second.Id, "stale") }, keep }, "error");
            Check(File.Exists(db.Photos[first.Id].ReadPath) && File.Exists(db.Photos[second.Id].ReadPath),
                "omitted or stale retained row invalidates the entire empty-bin review");
            await Send(session, new { action = "restore", item = Key(first) });
            await Send(session, new { action = "recycle", items = new[] { Key(first) } });
            batch = Path.GetDirectoryName(db.Photos[first.Id].ReadPath)!;
            db.Detach(root);
            var undone = await Send(session, undo);
            Check(undone.GetProperty("count").GetInt32() == 1 && db.Photos[first.Id].Trashed &&
                File.Exists(second.Path) && db.Photos[second.Id].Stars == 4, "undo skips later batch and restores detached item");
            await Send(session, undo, "error");
        }
        using (var db = new Catalog(dir))
        {
            var session = Start(db);
            await Send(session, undo, "error");
            Check(File.Exists(Path.Combine(batch, "manifest.json")), "manifest exists across restart");
            var stored = db.Photos[first.Id];
            File.Move(stored.ReadPath, stored.ReadPath + ".aside");
            await Send(session, new { action = "refreshBin" }, "library");
            Check(db.BinStatus(stored) == "missing", "accessible root distinguishes missing file");
            var empty = new { action = "emptyBin", items = new[] { Key(first) } };
            File.Move(stored.ReadPath + ".aside", stored.ReadPath);
            var skipped = await Send(session, empty);
            Check(skipped.GetProperty("count").GetInt32() == 0 && skipped.GetProperty("issues").GetArrayLength() == 1 &&
                File.Exists(stored.ReadPath) && db.BinStatus(stored) == "missing",
                "empty keeps the original that returned after being reviewed as missing");
            File.Move(stored.ReadPath, stored.ReadPath + ".aside");
            File.Copy(fixture, stored.ReadPath);
            var forget = new { action = "forgetMissing", item = Key(first) };
            await Send(session, forget);
            Check(db.Photos.ContainsKey(first.Id) && db.BinStatus(stored) == "changed", "forget rechecks the file");
            await Send(session, new { action = "emptyBin", items = new[] { Key(first) } });
            Check(File.Exists(stored.ReadPath) && db.Photos.ContainsKey(first.Id), "empty cannot remove replacement");
            File.Delete(stored.ReadPath);
            File.Move(stored.ReadPath + ".aside", stored.ReadPath);
            Directory.Move(root.Path, root.Path + ".away");
            await Send(session, new { action = "refreshBin" }, "library");
            await Send(session, forget);
            Check(db.Photos.ContainsKey(first.Id) && db.BinStatus(stored) == "offline", "inaccessible root cannot forget record");
            Directory.Move(root.Path + ".away", root.Path);
            await Send(session, new { action = "purge", item = Key(first) });
            Check(File.Exists(stored.ReadPath) && db.BinStatus(stored) == "offline", "purge requires refresh after reconnect");
            await Send(session, new { action = "refreshBin" }, "library");
            await Send(session, new { action = "emptyBin", items = new[] { Key(first) }, keep = new[] { first.Id } });
            Check(File.Exists(stored.ReadPath) && db.BinStatus(stored) == "ok", "a reviewed exclusion can only narrow the selection");
            await Send(session, empty);
            Check(!Directory.Exists(batch) && !db.Photos.ContainsKey(first.Id), "saved receipt cleans empty batch after reopen");
            var missing = AddRated(db, root, fixture, "missing");
            await Send(session, new { action = "recycle", items = new[] { Key(missing) } });
            var path = db.Photos[missing.Id].ReadPath;
            File.Move(path, path + ".aside");
            await Send(session, new { action = "refreshBin" }, "library");
            await Send(session, new { action = "forgetMissing", item = Key(missing) });
            Check(!db.Photos.ContainsKey(missing.Id) && File.Exists(path + ".aside"), "forget removes only missing record");

            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = Path.Combine(dir, "photos.db"), Pooling = false }.ToString());
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "CREATE TRIGGER fail BEFORE INSERT ON receipts BEGIN SELECT RAISE(ABORT,'test'); END";
            cmd.ExecuteNonQuery();
            var warn = AddRated(db, root, fixture, "receipt");
            var report = await Send(session, new { action = "recycle", items = new[] { Key(warn) } });
            Check(report.GetProperty("count").GetInt32() == 1 && report.GetProperty("issues").GetArrayLength() == 0 &&
                report.GetProperty("warnings").GetArrayLength() == 1 && db.Photos[warn.Id].Trashed,
                "receipt failure reports one warning and no skipped photos");
            await Send(session, new { action = "undoBatch", token = report.GetProperty("token").GetString() });
            Check(File.Exists(warn.Path), "a warning does not prevent batch undo");
        }
    }
}
