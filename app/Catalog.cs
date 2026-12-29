using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace PhotoDesk;

internal sealed record Ticket(string Id, string Version);
internal sealed record PhotoEdit(string Id, string Version, int? Stars = null, string[]? Tags = null,
                                 bool HasCamera = false, string? Camera = null, bool HasLens = false, string? Lens = null,
                                 bool HasFilm = false, string? Film = null, bool HasRoll = false, string? Roll = null);
internal sealed record FrameFolders(string? Pinned=null, string? Last=null, bool PreferLast=false)
{
    public string? Current => PreferLast ? Last : Pinned ?? Last;
}
internal sealed partial class Catalog : IDisposable
{
    private readonly SqliteConnection db;
    private readonly string cacheDirectory;
    private readonly Dictionary<string, Photo> byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Photo> byId = [];
    public IReadOnlyDictionary<string, Photo> Photos => byId;
    public List<Folder> Folders { get; } = [];
    public FrameFolders FrameFolders { get; private set; } = new();
    public ExternalEditorPrefs EditorPrefs { get; private set; } = new();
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
            CREATE TABLE IF NOT EXISTS frame_folders (id INTEGER PRIMARY KEY, body TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS external_editors (id INTEGER PRIMARY KEY, body TEXT NOT NULL);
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

        try { FrameFolders = Load<FrameFolders>("frame_folders").FirstOrDefault() ?? new(); }
        catch (JsonException) { /* A damaged preference must not block opening the library. */ }
        try { EditorPrefs = Load<ExternalEditorPrefs>("external_editors").FirstOrDefault() ?? new(); }
        catch (JsonException) { /* A damaged preference must not block opening the library. */ }
        foreach (var f in Load<Folder>("roots")) Folders.Add(f);
        // Legacy JSON may contain "Marked". It was only a UI flag, never
        // authorization to move a file. Ignore it in both photos and journal plans.
        foreach (var p in Load<Photo>("photos")) Remember(p);

        // Never execute a pending request on startup. A refresh can reveal a
        // missing/replaced source; never move it without a fresh request.
        command.CommandText = "SELECT photo FROM journal WHERE state='pending' AND detail IS NULL";
        var suspended = new List<Photo>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var item = JsonSerializer.Deserialize<Photo>(reader.GetString(0))!;
                if (byId.TryGetValue(item.Id, out var p) && p.Version == item.Version)
                    suspended.Add(p with { Offline = true });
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

    public void SaveFrameFolders(FrameFolders folders)
    {
        if (folders == FrameFolders) return;
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO frame_folders(id,body) VALUES(1,$body)";
        cmd.Parameters.AddWithValue("$body",JsonSerializer.Serialize(folders));
        cmd.ExecuteNonQuery();
        FrameFolders = folders;
    }

    public void SaveEditorPrefs(ExternalEditorPrefs prefs)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO external_editors(id,body) VALUES(1,$body)";
        cmd.Parameters.AddWithValue("$body", JsonSerializer.Serialize(prefs));
        cmd.ExecuteNonQuery();
        EditorPrefs = prefs;
    }

    private void Remember(Photo photo)
    {
        if (!photo.Trashed) byPath[photo.Path] = photo;
        else if (byPath.GetValueOrDefault(photo.Path)?.Id == photo.Id) byPath.Remove(photo.Path);
        byId[photo.Id] = photo;
    }

    public Scan CreateScan(bool fastUnchanged = false) => new(cacheDirectory: cacheDirectory, fastUnchanged: fastUnchanged);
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
            int nextStars = item.XmpRating ?? (same ? old!.Stars : 0);
            string nextTags = item.XmpTags != null ? PhotoTags.Normalize(item.XmpTags) : (same ? old!.Tags : "");
            changes.Add(new Photo(old?.Id ?? Guid.NewGuid().ToString("N"), item.Path, item.Stamp, item.Info,
                unchanged ? old!.Version : Guid.NewGuid().ToString("N"), nextStars,
                Tags: nextTags,
                CameraOverride: same ? old!.CameraOverride : null,
                LensOverride: same ? old!.LensOverride : null,
                FilmOverride: same ? old!.FilmOverride : null,
                RollOverride: same ? old!.RollOverride : null));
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

    Photo WithEdit(Ticket ticket, int? stars, string[]? tags, bool hasCamera = false, string? camera = null,
                   bool hasLens = false, string? lens = null, bool hasFilm = false, string? film = null,
                   bool hasRoll = false, string? roll = null)
    {
        var photo = Require(ticket);
        if (reserved.Contains(photo.Path)) throw new InvalidOperationException("上次操作尚未核实，请刷新图库");
        if (stars is null && tags is null && !hasCamera && !hasLens && !hasFilm && !hasRoll) throw new InvalidOperationException("没有要保存的更改");
        if (stars is < 0 or > 5) throw new InvalidOperationException("无效的评分");
        if (photo.Offline) throw new IOException("文件离线，请刷新图库");
        return photo with
        {
            Stars = stars ?? photo.Stars,
            Tags = tags is null ? photo.Tags : PhotoTags.Normalize(tags),
            CameraOverride = hasCamera ? PhotoGearText.Normalize(camera) : photo.CameraOverride,
            LensOverride = hasLens ? PhotoGearText.Normalize(lens) : photo.LensOverride,
            FilmOverride = hasFilm ? PhotoGearText.Normalize(film) : photo.FilmOverride,
            RollOverride = hasRoll ? PhotoGearText.Normalize(roll) : photo.RollOverride
        };
    }

    static void VerifyEdit(Photo photo)
    {
        try { using var check = LocalFile.Verified(photo); }
        catch (Exception ex) { throw new IOException(LocalFile.Reason(photo.Path, ex), ex); }
    }

    public Photo Edit(Ticket ticket, int? stars = null, string[]? tags = null, bool hasCamera = false, string? camera = null,
                      bool hasLens = false, string? lens = null, bool hasFilm = false, string? film = null,
                      bool hasRoll = false, string? roll = null)
    {
        var changed = WithEdit(ticket, stars, tags, hasCamera, camera, hasLens, lens, hasFilm, film, hasRoll, roll);
        VerifyEdit(changed);
        Save([changed]);
        return changed;
    }

    public Task EditAsync(Ticket ticket, int? stars, CancellationToken cancel) => EditAsync(ticket, stars, null, cancel);

    public Task EditAsync(Ticket ticket, int? stars, string[]? tags, CancellationToken cancel) =>
        EditAsync(ticket, stars, tags, false, null, false, null, false, null, false, null, cancel);

    public Task EditAsync(Ticket ticket, int? stars, string[]? tags, bool hasCamera, string? camera, bool hasLens, string? lens, CancellationToken cancel) =>
        EditAsync(ticket, stars, tags, hasCamera, camera, hasLens, lens, false, null, false, null, cancel);

    public Task EditAsync(Ticket ticket, int? stars, string[]? tags, bool hasCamera, string? camera,
                          bool hasLens, string? lens, bool hasFilm, string? film, CancellationToken cancel) =>
        EditAsync(ticket, stars, tags, hasCamera, camera, hasLens, lens, hasFilm, film, false, null, cancel);

    public async Task EditAsync(Ticket ticket, int? stars, string[]? tags, bool hasCamera, string? camera,
                                bool hasLens, string? lens, bool hasFilm, string? film,
                                bool hasRoll, string? roll, CancellationToken cancel)
    {
        var changed = WithEdit(ticket, stars, tags, hasCamera, camera, hasLens, lens, hasFilm, film, hasRoll, roll);
        await Task.Run(() => VerifyEdit(changed), cancel);
        cancel.ThrowIfCancellationRequested();
        // A scan may have merged a new version while the file was being verified.
        Save([WithEdit(ticket, stars, tags, hasCamera, camera, hasLens, lens, hasFilm, film, hasRoll, roll)]);
    }

    public async Task EditBatchAsync(PhotoEdit[] edits, CancellationToken cancel)
    {
        if (edits.Length == 0 || edits.Select(e => e.Id).Distinct().Count() != edits.Length)
            throw new InvalidOperationException("无效的批量操作");

        Photo Check(PhotoEdit e) => WithEdit(new Ticket(e.Id, e.Version), e.Stars, e.Tags, e.HasCamera, e.Camera, e.HasLens, e.Lens, e.HasFilm, e.Film, e.HasRoll, e.Roll);
        var changes = edits.Select(Check).ToArray();
        // Only file verification runs off the dispatcher. Recheck every ticket
        // before committing the ratings together on the catalog owner thread.
        var options = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancel };
        await Parallel.ForEachAsync(changes, options, (photo, _) =>
        {
            VerifyEdit(photo);
            return ValueTask.CompletedTask;
        });
        cancel.ThrowIfCancellationRequested();
        Save(edits.Select(Check).ToList());
    }

    public async Task<(List<Photo> Updated, FileWriteSummary Summary, bool Partial)> EditWithFilesAsync(
        PhotoEdit[] edits, CancellationToken cancel)
    {
        if (edits.Length == 0 || edits.Select(e => e.Id).Distinct().Count() != edits.Length)
            throw new InvalidOperationException("无效的批量操作");

        Photo Check(PhotoEdit e) => WithEdit(new Ticket(e.Id, e.Version), e.Stars, e.Tags, e.HasCamera, e.Camera, e.HasLens, e.Lens, e.HasFilm, e.Film, e.HasRoll, e.Roll);
        var prepared = edits.Select(e => (Edit: e, Photo: Check(e))).ToArray();
        // Pre-verify every file and its write permissions before modifying anything on disk.
        await Task.Run(() =>
        {
            foreach (var (e, photo) in prepared)
            {
                cancel.ThrowIfCancellationRequested();
                if (e.HasCamera || e.HasLens || e.HasFilm || e.HasRoll || e.Stars != null || e.Tags != null) PhotoMetadata.VerifyWritable(photo);
                else VerifyEdit(photo);
            }
        }, cancel);
        cancel.ThrowIfCancellationRequested();

        var updated = new List<Photo>(prepared.Length);
        int exifCount = 0, xmpCount = 0;
        bool committedAny = false;
        try
        {
            foreach (var (e, _) in prepared)
            {
                cancel.ThrowIfCancellationRequested();
                var current = Check(e);
                if (e.HasCamera || e.HasLens || e.HasFilm || e.HasRoll || e.Stars != null || e.Tags != null)
                {
                    var (next, kind) = await Task.Run(() =>
                        PhotoMetadata.WritePhotoGear(current, e.HasCamera, e.Camera, e.HasLens, e.Lens, e.HasFilm, e.Film,
                            e.Stars != null, current.Stars, e.Tags != null, PhotoTags.Split(current.Tags), e.HasRoll, e.Roll), cancel);
                    Save([next]);
                    updated.Add(next);
                    if (kind == "exif") exifCount++; else xmpCount++;
                    committedAny = true;
                }
                else
                {
                    Save([current]);
                    updated.Add(current);
                    committedAny = true;
                }
            }
        }
        catch (Exception ex) when (committedAny)
        {
            throw new PartialFileWriteException(ex.Message, ex);
        }
        return (updated, new FileWriteSummary(exifCount, xmpCount), false);
    }

    public void Dispose() => db.Dispose();
}

internal sealed class PartialFileWriteException(string message, Exception inner) : IOException(message, inner);
