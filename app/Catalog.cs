using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace PhotoDesk;

internal sealed record Ticket(string Id, string Version);
internal sealed partial class Catalog : IDisposable
{
    private readonly SqliteConnection db;
    private readonly Dictionary<string, Photo> byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Photo> byId = [];
    public IReadOnlyDictionary<string, Photo> Photos => byId;
    public List<Folder> Folders { get; } = [];
    public int Interrupted { get; private set; }

    static Catalog() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());

    public Catalog(string home)
    {
        Directory.CreateDirectory(home);
        db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(home, "photos.db"), Pooling = false
        }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=FULL;
            CREATE TABLE IF NOT EXISTS photos (id TEXT PRIMARY KEY, body TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS roots (key TEXT PRIMARY KEY, body TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS receipts (
                root TEXT NOT NULL, batch TEXT NOT NULL, digest TEXT NOT NULL, PRIMARY KEY(root,batch));
            CREATE TABLE IF NOT EXISTS unresolved (op TEXT PRIMARY KEY);
            CREATE TABLE IF NOT EXISTS journal (
                op TEXT PRIMARY KEY, photo TEXT NOT NULL, state TEXT NOT NULL, created TEXT DEFAULT CURRENT_TIMESTAMP, detail TEXT);
            """;
        command.ExecuteNonQuery();
        command.CommandText = "PRAGMA table_info(journal)";
        var hasDetail = false;
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
                if (reader.GetString(1).Equals("detail", StringComparison.OrdinalIgnoreCase)) hasDetail = true;
        }
        if (!hasDetail)
        {
            command.CommandText = "ALTER TABLE journal ADD COLUMN detail TEXT";
            command.ExecuteNonQuery();
        }

        foreach (var f in Load<Folder>("roots")) Folders.Add(f);
        foreach (var p in Load<Photo>("photos")) Remember(p);

        // Never execute a pending request on startup. A refresh can reveal a
        // missing/replaced source; in all cases require a new explicit mark.
        command.CommandText = "SELECT photo FROM journal WHERE state='pending' AND detail IS NULL";
        var suspended = new List<Photo>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var item = JsonSerializer.Deserialize<Photo>(reader.GetString(0))!;
                if (byId.TryGetValue(item.Id, out var p) && p.Version == item.Version)
                    suspended.Add(p with { Marked = false, Offline = true });
            }
        }
        Interrupted = suspended.Count;
        Save(suspended);
        command.CommandText = "UPDATE journal SET state='interrupted' WHERE state='pending' AND detail IS NULL";
        command.ExecuteNonQuery();
        LoadOperations();
    }

    private IEnumerable<T> Load<T>(string table)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"SELECT body FROM {table} ORDER BY rowid";
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) yield return JsonSerializer.Deserialize<T>(reader.GetString(0))!;
    }

    private void Remember(Photo photo)
    {
        if (!photo.Trashed) byPath[photo.Path] = photo;
        else if (byPath.GetValueOrDefault(photo.Path)?.Id == photo.Id) byPath.Remove(photo.Path);
        byId[photo.Id] = photo;
    }

    public Dictionary<string, Photo> Snapshot() => new(byPath, StringComparer.OrdinalIgnoreCase);
    public bool Active(Photo p) => !p.Trashed && Folders.Any(f => f.Contains(p.Path));

    public void Register(Folder root)
    {
        if (Path.GetFullPath(root.Path).Split('\\').Contains(Trash.Bin, StringComparer.OrdinalIgnoreCase))
            throw new IOException("不能导入回收目录");
        LocalFile.CheckPath(root.Path);
        if (!Directory.Exists(root.Path)) throw new DirectoryNotFoundException("目录不存在");
        var index = Folders.FindIndex(f => string.Equals(f.Path, root.Path, StringComparison.OrdinalIgnoreCase));
        if (index >= 0 && !root.Recursive && Folders[index].Recursive &&
            byPath.Values.Any(p => p.Marked && Folders[index].Contains(p.Path) && !root.Contains(p.Path)))
            throw new InvalidOperationException("请先处理子目录中的待删除照片，再更改导入范围");
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO roots VALUES($key,$body) ON CONFLICT(key) DO UPDATE SET body=excluded.body";
        cmd.Parameters.AddWithValue("$key", root.Path.ToUpperInvariant());
        cmd.Parameters.AddWithValue("$body", JsonSerializer.Serialize(root));
        cmd.ExecuteNonQuery();
        if (index < 0) Folders.Add(root);
        else Folders[index] = root;
    }

    public void Detach(Folder root)
    {
        if (byPath.Values.Any(p => p.Marked && root.Contains(p.Path)))
            throw new InvalidOperationException("请先恢复或处理此目录中的待删除照片");
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM roots WHERE key=$key";
        cmd.Parameters.AddWithValue("$key", root.Path.ToUpperInvariant());
        cmd.ExecuteNonQuery();
        Folders.Remove(root);
    }

    private void Save(List<Photo> changes)
    {
        if (changes.Count == 0) return;
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT OR REPLACE INTO photos VALUES ($id,$body)";
        var id = cmd.Parameters.Add("$id", SqliteType.Text);
        var body = cmd.Parameters.Add("$body", SqliteType.Text);
        foreach (var photo in changes)
        {
            id.Value = photo.Id;
            body.Value = JsonSerializer.Serialize(photo);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        foreach (var p in changes) Remember(p);
    }

    public List<Photo> Merge(List<Found> batch)
    {
        List<Photo> changes = [];
        foreach (var item in batch)
        {
            if (reserved.Contains(item.Path)) continue;
            byPath.TryGetValue(item.Path, out var old);
            var same = old?.Stamp.Identity == item.Stamp.Identity;
            var unchanged = old?.Stamp == item.Stamp;
            changes.Add(new Photo(old?.Id ?? Guid.NewGuid().ToString("N"), item.Path, item.Stamp, item.Info,
                unchanged ? old!.Version : Guid.NewGuid().ToString("N"), same ? old!.Stars : 0,
                unchanged && old!.Marked));
        }
        Save(changes);
        return changes;
    }

    public List<Photo> Finish(Folder folder, Scan scan)
    {
        var missing = byPath.Values.Where(p => !p.Offline && !reserved.Contains(p.Path) && folder.Contains(p.Path) && !scan.Seen.Contains(p.Path))
            .Select(p => p with { Offline = true }).ToList();
        Save(missing);
        return missing;
    }

    public Photo Require(Ticket ticket)
    {
        if (!byId.TryGetValue(ticket.Id, out var photo) || photo.Version != ticket.Version || !Active(photo))
            throw new InvalidOperationException("照片已变化，请刷新图库后重试");
        return photo;
    }

    public Photo RequireTrash(Ticket ticket)
    {
        if (!byId.TryGetValue(ticket.Id, out var photo) || photo.Version != ticket.Version || !photo.Trashed)
            throw new InvalidOperationException("回收站记录已变化，请刷新后重试");
        return photo;
    }

    public Photo Edit(Ticket t, int? stars, bool? marked)
    {
        var old = Require(t);
        if (reserved.Contains(old.Path)) throw new InvalidOperationException("上次操作尚未核实，请刷新图库");
        if ((stars == null) == (marked == null) || stars is < 0 or > 5 || stars != null && old.Marked)
            throw new InvalidOperationException("无效的评分或待删操作");
        if (marked != false)
        {
            if (old.Offline) throw new IOException("文件离线，请刷新图库");
            using var check = LocalFile.Verified(old);
        }
        var changed = old with { Stars = stars ?? old.Stars, Marked = marked ?? old.Marked };
        Save([changed]);
        return changed;
    }

    public Photo[] Review(Ticket[] selection)
    {
        var pending = byPath.Values.Where(p => p.Marked && Active(p)).ToArray();
        if (selection.Length == 0 || selection.Length != pending.Length ||
            selection.Select(t => t.Id).Distinct().Count() != selection.Length ||
            selection.Any(t => !Require(t).Marked))
            throw new InvalidOperationException("待删清单已变化，请重新确认");
        return selection.Select(Require).ToArray();
    }

    internal string Begin(Photo photo)
    {
        var operation = Guid.NewGuid().ToString("N");
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO journal(op,photo,state) VALUES ($op,$photo,'pending')";
        cmd.Parameters.AddWithValue("$op", operation);
        cmd.Parameters.AddWithValue("$photo", JsonSerializer.Serialize(photo));
        cmd.ExecuteNonQuery();
        return operation;
    }

    public async Task<Issue?> Recycle(Photo photo, Func<Photo, Task> send)
    {
        if (!photo.Marked || byId.GetValueOrDefault(photo.Id) != photo || !Active(photo))
            throw new InvalidOperationException("待删清单已过期");
        var op = Begin(photo);
        Issue? failure = null;
        try
        {
            if (photo.Offline) throw new IOException("文件离线，请恢复目录后刷新");
            using var guard = LocalFile.Verified(photo);
            await send(photo);
        }
        catch (Exception ex)
        {
            failure = new(photo.Path, ex.Message);
            try
            {
                using var input = LocalFile.Open(photo.Path, out var now);
                if (now != photo.Stamp)
                {
                    Save([photo with { Offline = true, Marked = false, Version = Guid.NewGuid().ToString("N"),
                        Stars = now.Identity == photo.Stamp.Identity ? photo.Stars : 0 }]);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                Save([photo with { Offline = true }]);
            }
        }
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE journal SET state=$state WHERE op=$op";
        cmd.Parameters.AddWithValue("$state", failure?.Reason ?? "recycled");
        cmd.Parameters.AddWithValue("$op", op);
        cmd.ExecuteNonQuery();
        if (failure == null)
        {
            cmd.CommandText = "DELETE FROM photos WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", photo.Id);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        if (failure == null) { byId.Remove(photo.Id); byPath.Remove(photo.Path); }
        return failure;
    }

    public void Dispose() => db.Dispose();
}
