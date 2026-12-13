using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace PhotoDesk;

internal sealed record Ticket(string Id, string Version);
internal sealed record PhotoEdit(string Id, string Version, int? Stars = null, bool? Marked = null);
internal sealed partial class Catalog : IDisposable
{
    private readonly SqliteConnection db;
    private readonly string cacheDirectory;
    private readonly Dictionary<string, Photo> byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Photo> byId = [];
    public IReadOnlyDictionary<string, Photo> Photos => byId;
    public List<Folder> Folders { get; } = [];
    public int Interrupted { get; private set; }

    static Catalog() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());

    public Catalog(string home)
    {
        cacheDirectory = PreviewCache.DirectoryFor(home);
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

    public Scan CreateScan() => new(cacheDirectory: cacheDirectory);
    public Dictionary<string, Photo> Snapshot() => new(byPath, StringComparer.OrdinalIgnoreCase);
    // Keep legacy rows intact, but never expose protected locations for preview or editing.
    public bool Active(Photo p) => !p.Trashed && !LocalFile.Excluded(p.Path, cacheDirectory) && Folders.Any(f => f.Contains(p.Path));

    public void Register(Folder root) => RegisterChecked(LocalFile.Prepare(root));

    internal void RegisterChecked(Folder root)
    {
        LocalFile.Validate(root.Path, importing: true);
        if (LocalFile.InCache(root.Path, cacheDirectory))
            throw new IOException("不能导入选片台的预览缓存目录");
        var index = Folders.FindIndex(f => string.Equals(f.Path, root.Path, StringComparison.OrdinalIgnoreCase));
        if (index >= 0 && !root.Recursive && Folders[index].Recursive &&
            byPath.Values.Any(p => p.Marked && Active(p) && Folders[index].Contains(p.Path) && !root.Contains(p.Path)))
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
        if (byPath.Values.Any(p => p.Marked && Active(p) && root.Contains(p.Path)))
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
            if (reserved.Contains(item.Path) || LocalFile.InCache(item.Path, cacheDirectory)) continue;
            byPath.TryGetValue(item.Path, out var old);
            var same = item.Stamp.SameFile(old?.Stamp, item.Legacy);
            var unchanged = item.Stamp.Matches(old?.Stamp, item.Legacy);
            changes.Add(new Photo(old?.Id ?? Guid.NewGuid().ToString("N"), item.Path, item.Stamp, item.Info,
                unchanged ? old!.Version : Guid.NewGuid().ToString("N"), same ? old!.Stars : 0,
                unchanged && old!.Marked));
        }
        Save(changes);
        return changes;
    }

    public List<Photo> Finish(Folder folder, Scan scan)
    {
        if (scan.Cancelled) return [];
        var missing = byPath.Values.Where(p => !p.Offline && !reserved.Contains(p.Path) && folder.Contains(p.Path) &&
                !scan.Seen.Contains(p.Path) && !LocalFile.Excluded(p.Path, cacheDirectory))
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

    // Previews may be requested for any known record, including trash rows whose
    // folder was detached. Cached previews are available even when offline.
    public Photo RequirePreview(Ticket ticket)
    {
        if (!byId.TryGetValue(ticket.Id, out var photo) || photo.Version != ticket.Version ||
            !(photo.Trashed || Active(photo)))
            throw new InvalidOperationException("照片已变化，请刷新图库后重试");
        return photo;
    }

    public bool Offline(Photo p) => p.Trashed ? BinStatus(p) != "ok" : p.Offline;

    Photo CheckEdit(Ticket t, int? stars, bool? marked)
    {
        var old = Require(t);
        if (reserved.Contains(old.Path)) throw new InvalidOperationException("上次操作尚未核实，请刷新图库");
        if ((stars == null) == (marked == null) || stars is < 0 or > 5 || stars != null && old.Marked)
            throw new InvalidOperationException("无效的评分或待删操作");
        if (marked != false && old.Offline) throw new IOException("文件离线，请刷新图库");
        return old;
    }

    static void VerifyEdit(Photo old)
    {
        try { using var check = LocalFile.Verified(old); }
        catch (Exception ex) { throw new IOException(LocalFile.Reason(old.Path, ex), ex); }
    }

    public Photo Edit(Ticket t, int? stars, bool? marked)
    {
        var old = CheckEdit(t, stars, marked);
        if (marked != false) VerifyEdit(old);
        return SaveEdit(old, stars, marked);
    }

    public async Task<Photo> EditAsync(Ticket t, int? stars, bool? marked, CancellationToken cancel)
    {
        var old = CheckEdit(t, stars, marked);
        if (marked != false)
        {
            await Task.Run(() => VerifyEdit(old), cancel);
            cancel.ThrowIfCancellationRequested();
            // A scan may have merged a new version while the file was being verified.
            old = CheckEdit(t, stars, marked);
        }
        return SaveEdit(old, stars, marked);
    }

    public async Task EditBatchAsync(PhotoEdit[] edits, CancellationToken cancel)
    {
        if (edits.Length == 0 || edits.Select(e => e.Id).Distinct().Count() != edits.Length ||
            edits.Any(e => e.Marked != edits[0].Marked))
            throw new InvalidOperationException("无效的批量操作");

        Photo Check(PhotoEdit e) => CheckEdit(new Ticket(e.Id, e.Version), e.Stars, e.Marked);
        var originals = edits.Select(Check).ToArray();
        // Only file verification runs off the dispatcher. Keep the catalog and
        // SQLite transaction on their owner thread, including after a rescan.
        if (edits[0].Marked != false)
        {
            var options = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancel };
            await Parallel.ForEachAsync(originals, options, (photo, _) =>
            {
                VerifyEdit(photo);
                return ValueTask.CompletedTask;
            });
        }
        cancel.ThrowIfCancellationRequested();
        Save(edits.Select(e => ApplyEdit(Check(e), e.Stars, e.Marked)).ToList());
    }

    static Photo ApplyEdit(Photo old, int? stars, bool? marked) =>
        old with { Stars = stars ?? old.Stars, Marked = marked ?? old.Marked };

    Photo SaveEdit(Photo old, int? stars, bool? marked)
    {
        var changed = ApplyEdit(old, stars, marked);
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

    public void Dispose() => db.Dispose();
}
