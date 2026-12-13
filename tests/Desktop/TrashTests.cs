using System.IO;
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
            Check(!p.Trashed && p.Stars == 5 && p.Marked && catalog.Interrupted == 1, "v0.1 photo and pending journal");
            Check(!catalog.Active(old) && !catalog.Snapshot().ContainsKey(original), "trash excluded from gallery");
            Reject(() => catalog.Edit(ticket, 1, null));
            Reject(() => catalog.Review([ticket]));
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
            Check(!p.Trashed && p.Stars == 5 && p.Marked && catalog.Interrupted == 0 &&
                catalog.Photos["pending"] is { Offline: true, Marked: false } &&
                !catalog.Photos.ContainsKey("history"), "legacy data stable on second open");
            var rated = new Ticket(p.Id, p.Version);
            Check(catalog.Review([rated]).Single() == p && !catalog.Edit(rated, null, false).Marked &&
                catalog.Edit(rated, 3, null).Stars == 3, "legacy review, unmark and rate");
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
}
