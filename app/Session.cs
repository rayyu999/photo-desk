using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace PhotoDesk;

// Only the native picker can supply a new path. All other commands refer to
// known library records, never to arbitrary filesystem paths from HTML.
internal sealed class Session(Catalog db, Dispatcher dispatcher, Func<string?> picker,
                              Action<string> send, CancellationToken lifetime)
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    CancellationTokenSource? scanning;
    string? chosen;
    bool choosing;
    public bool Recycling { get; private set; }

    static object Show(Photo p) => new
    {
        p.Id, p.Path, p.Version, p.Stars, p.Marked, p.Offline, p.Info, p.Stamp.Bytes,
        file = Path.GetFileName(p.Path), directory = Path.GetDirectoryName(p.Path)
    };

    void Post(string type, object data)
    {
        if (!lifetime.IsCancellationRequested) send(JsonSerializer.Serialize(new { type, data }, Json));
    }

    void Library() => Post("library", new { folders = db.Folders, photos = db.Photos.Values.Where(db.Active).Select(Show) });

    async Task ScanFolders(Folder[] folders, bool imported)
    {
        if (folders.Length == 0) return;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        scanning = cancel;
        var issues = new List<Issue>();
        int read = 0, skipped = 0, unsupported = 0, invalidated = 0;
        try
        {
            foreach (var root in folders)
            {
                var known = db.Snapshot();
                var scan = new Scan();
                Post("scanning", new { root.Path, imported, folders = db.Folders });
                await Task.Run(() => scan.Run(root, known, batch => dispatcher.InvokeAsync(() =>
                {
                    cancel.Token.ThrowIfCancellationRequested();
                    invalidated += batch.Count(item => known.TryGetValue(item.Path, out var old) &&
                        old.Marked && old.Stamp != item.Stamp);
                    var changes = db.Merge(batch);
                    Post("batch", new { photos = changes.Select(Show), count = read + scan.Seen.Count,
                        skipped = skipped + scan.Skipped, unsupported = unsupported + scan.Unsupported });
                }, DispatcherPriority.Background, cancel.Token).Task, cancel.Token), cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                var missing = db.Finish(root, scan);
                if (missing.Count != 0) Post("batch", new { photos = missing.Select(Show) });
                read += scan.Seen.Count;
                skipped += scan.Skipped;
                unsupported += scan.Unsupported;
                issues.AddRange(scan.Issues);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        finally
        {
            scanning = null;
            Post("done", new { read, skipped, unsupported, invalidated, issues, cancelled = cancel.IsCancellationRequested });
        }
    }

    public async Task Receive(string payload)
    {
        try
        {
            var m = JsonSerializer.Deserialize<JsonElement>(payload);
            var action = m.GetProperty("action").GetString();
            if (Recycling || lifetime.IsCancellationRequested) return;
            if (scanning != null && action is not ("stop" or "edit")) throw new InvalidOperationException("请先等待扫描完成或停止扫描");
            switch (action)
            {
                case "ready":
                    Library();
                    if (db.Interrupted != 0) Post("message", "上次回收中断，已停止操作，请重新核对文件。");
                    await ScanFolders(db.Folders.ToArray(), false);
                    break;
                case "choose":
                    if (choosing) return;
                    choosing = true;
                    // Leave the WebView2 callback before opening a modal Windows picker.
                    try { chosen = await dispatcher.InvokeAsync(picker, DispatcherPriority.Normal, lifetime); }
                    finally { choosing = false; }
                    if (chosen != null) Post("chosen", chosen);
                    break;
                case "import":
                    if (chosen == null) return;
                    var root = new Folder(Path.GetFullPath(chosen), m.GetProperty("recursive").GetBoolean());
                    chosen = null;
                    db.Register(root);
                    Library();
                    await ScanFolders([root], true);
                    break;
                case "refresh": await ScanFolders(db.Folders.ToArray(), false); break;
                case "stop": scanning?.Cancel(); break;
                case "detach":
                    db.Detach(db.Folders.Single(f => f.Path == m.GetProperty("path").GetString()));
                    Library();
                    break;
                case "edit":
                    var key = m.Deserialize<Ticket>(Json)!;
                    db.Edit(key, m.TryGetProperty("stars", out var s) ? s.GetInt32() : null,
                        m.TryGetProperty("marked", out var mark) ? mark.GetBoolean() : null);
                    break;
                case "recycle":
                    var snapshot = db.Review(m.GetProperty("items").Deserialize<Ticket[]>(Json)!);
                    Recycling = true;
                    var errors = new List<Issue>();
                    try
                    {
                        foreach (var p in snapshot)
                        {
                            var error = await db.Recycle(p, photo => RecycleBin.Send(photo));
                            if (error != null) errors.Add(error);
                        }
                    }
                    finally { Recycling = false; }
                    Library();
                    Post("recycled", new { count = snapshot.Length - errors.Count, issues = errors });
                    break;
            }
        }
        catch (Exception ex)
        {
            if (lifetime.IsCancellationRequested) return;
            Library();
            Post("error", ex.Message);
        }
    }
}
