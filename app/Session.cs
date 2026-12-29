using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace PhotoDesk;

// Only the native picker can supply a new path. All other commands refer to
// known library records, never to arbitrary filesystem paths from HTML.
internal sealed partial class Session(Catalog db, Dispatcher dispatcher, Func<string?> picker,
                              Action<string> send, CancellationToken lifetime, Assets? assets = null,
                              FramePickers? framePickers = null, Updates? updates = null, EditorHooks? editorHooks = null,
                              Action? requestClose = null)
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    CancellationTokenSource? scanning;
    string? chosen;
    readonly Updates releases = updates ?? new();
    bool checkingUpdate;
    CancellationTokenSource? downloadingUpdate;
    bool choosing;
    bool closing;
    Task lastCommand = Task.CompletedTask;
    Task lastWrite = Task.CompletedTask;
    public bool Recycling { get; private set; }

    Task PendingRemovals => assets?.PendingRemovals ?? Task.CompletedTask;

    public Task StopAndDrain()
    {
        closing = true;
        scanning?.Cancel();
        frameJob?.Cancel();
        downloadingUpdate?.Cancel();
        return Task.WhenAll(lastWrite, PendingRemovals);
    }

    object Show(Photo p)
    {
        var info = p.CameraOverride != null || p.LensOverride != null || p.FilmOverride != null || p.RollOverride != null
            ? p.Info with
            {
                Camera = p.CameraOverride != null ? (p.CameraOverride.Length == 0 ? null : p.CameraOverride) : p.Info.Camera,
                Lens = p.LensOverride != null ? (p.LensOverride.Length == 0 ? null : p.LensOverride) : p.Info.Lens,
                Film = p.FilmOverride != null ? (p.FilmOverride.Length == 0 ? null : p.FilmOverride) : p.Info.Film,
                Roll = p.RollOverride != null ? (p.RollOverride.Length == 0 ? null : p.RollOverride) : p.Info.Roll
            }
            : p.Info;
        return new
        {
            p.Id, p.Path, p.Version, p.Stars, tags = PhotoTags.Split(p.Tags), p.Trashed, p.TrashRoot, p.TrashPath, p.TrashBatch, p.TrashAt,
            binStatus = db.BinStatus(p), offline = db.Offline(p), info,
            exifCamera = p.Info.Camera, exifLens = p.Info.Lens, exifFilm = p.Info.Film, exifRoll = p.Info.Roll,
            cameraOverride = p.CameraOverride, lensOverride = p.LensOverride, filmOverride = p.FilmOverride, rollOverride = p.RollOverride,
            p.Stamp.Bytes, file = Path.GetFileName(p.Path), directory = Path.GetDirectoryName(p.Path)
        };
    }

    void Post(string type, object data)
    {
        if (!lifetime.IsCancellationRequested) send(JsonSerializer.Serialize(new { type, data }, Json));
    }

    void Library() => Post("library", new { folders = db.Folders, photos = db.Photos.Values.Where(p => p.Trashed || db.Active(p)).Select(Show) });

    static PhotoEdit ParseEdit(JsonElement item)
    {
        var key = item.Deserialize<Ticket>(Json)!;
        int? stars = item.TryGetProperty("stars", out var rating) && rating.ValueKind != JsonValueKind.Null ? rating.GetInt32() : null;
        string[]? tags = item.TryGetProperty("tags", out var list) && list.ValueKind != JsonValueKind.Null ? list.Deserialize<string[]>(Json) : null;
        bool hasCamera = item.TryGetProperty("camera", out var cam);
        string? camera = hasCamera ? (cam.ValueKind == JsonValueKind.Null ? null : cam.GetString()) : null;
        bool hasLens = item.TryGetProperty("lens", out var len);
        string? lens = hasLens ? (len.ValueKind == JsonValueKind.Null ? null : len.GetString()) : null;
        bool hasFilm = item.TryGetProperty("film", out var flm);
        string? film = hasFilm ? (flm.ValueKind == JsonValueKind.Null ? null : flm.GetString()) : null;
        bool hasRoll = item.TryGetProperty("roll", out var rl);
        string? roll = hasRoll ? (rl.ValueKind == JsonValueKind.Null ? null : rl.GetString()) : null;
        return new PhotoEdit(key.Id, key.Version, stars, tags, hasCamera, camera, hasLens, lens, hasFilm, film, hasRoll, roll);
    }

    async Task Edit(JsonElement message)
    {
        long editId = message.TryGetProperty("editId", out var id) ? id.GetInt64() : 0;
        bool writeFile = message.TryGetProperty("writeFile", out var wf) && wf.ValueKind == JsonValueKind.True;
        if (message.TryGetProperty("items", out var items))
        {
            var edits = items.EnumerateArray().Select(ParseEdit).ToArray();
            if (writeFile && edits.Any(e => e.HasCamera || e.HasLens || e.HasFilm || e.HasRoll || e.Stars != null || e.Tags != null))
            {
                try
                {
                    var (updated, summary, _) = await db.EditWithFilesAsync(edits, lifetime);
                    Post("editResult", new { editId, photos = updated.Select(Show), fileWrite = summary });
                }
                catch (Exception ex)
                {
                    var photos = edits.Select(e => db.Photos.GetValueOrDefault(e.Id))
                        .OfType<Photo>().Where(db.Active).Select(Show);
                    Post("editResult", new { editId, error = ex.Message, photos, partial = ex is PartialFileWriteException });
                }
                return;
            }
            try { await db.EditBatchAsync(edits, lifetime); }
            catch (Exception ex)
            {
                var photos = edits.Select(e => db.Photos.GetValueOrDefault(e.Id))
                    .OfType<Photo>().Where(db.Active).Select(Show);
                Post("editResult", new { editId, error = ex.Message, photos });
                return;
            }
            Post("editResult", new { editId });
            return;
        }
        var edit = ParseEdit(message);
        if (writeFile && (edit.HasCamera || edit.HasLens || edit.HasFilm || edit.HasRoll || edit.Stars != null || edit.Tags != null))
        {
            try
            {
                var (updated, summary, _) = await db.EditWithFilesAsync([edit], lifetime);
                Post("editResult", new { editId, photo = Show(updated[0]), fileWrite = summary });
            }
            catch (Exception ex)
            {
                var current = db.Photos.GetValueOrDefault(edit.Id);
                var photo = current != null && db.Active(current) ? Show(current) : null;
                Post("editResult", new { editId, error = ex.Message, photo });
            }
            return;
        }
        try
        {
            await db.EditAsync(new Ticket(edit.Id, edit.Version), edit.Stars, edit.Tags,
                edit.HasCamera, edit.Camera, edit.HasLens, edit.Lens, edit.HasFilm, edit.Film, edit.HasRoll, edit.Roll, lifetime);
        }
        catch (Exception ex)
        {
            // Only roll back this command. Other edits may already be visible
            // in WebView2 while they are still waiting for verification.
            var current = db.Photos.GetValueOrDefault(edit.Id);
            var photo = current != null && db.Active(current) ? Show(current) : null;
            Post("editResult", new { editId, error = ex.Message, photo });
            return;
        }
        Post("editResult", new { editId });
    }

    async Task ScanFolders(Folder[] folders, bool imported, bool fast = false)
    {
        if (folders.Length == 0) return;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        scanning = cancel;
        var issues = new List<Issue>();
        int read = 0, skipped = 0, unsupported = 0;
        try
        {
            if (imported)
            {
                Post("scanning", new { folders = db.Folders, folders[0].Path, imported = false, checking = true });
                var root = await Task.Run(() => LocalFile.Prepare(folders[0]), cancel.Token).WaitAsync(cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                db.RegisterChecked(root);
                folders = [root];
                Library();
            }
            foreach (var root in folders)
            {
                var known = db.Snapshot();
                var scan = db.CreateScan(fastUnchanged: fast);
                Post("scanning", new { root.Path, imported, folders = db.Folders });
                await Task.Run(() => scan.Run(root, known, batch => dispatcher.InvokeAsync(() =>
                {
                    cancel.Token.ThrowIfCancellationRequested();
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
            Post("done", new { read, skipped, unsupported, issues, cancelled = cancel.IsCancellationRequested });
        }
    }

    public async Task Receive(string payload)
    {
        if (closing || Recycling || lifetime.IsCancellationRequested) return;
        // WebView2 delivers another message while an earlier command awaits I/O.
        // Serialize edits and commands that consume them. Release the queue as
        // soon as a scan starts so the user can keep working during discovery.
        var previous = lastCommand;
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task StartScan(Folder[] folders, bool imported, bool fast = false)
        {
            var task = ScanFolders(folders, imported, fast);
            finished.TrySetResult();
            await task;
        }
        try
        {
            var m = JsonSerializer.Deserialize<JsonElement>(payload);
            var action = m.GetProperty("action").GetString();
            // Update checks and downloads are independent of the scan and photo write queue.
            if (action == "checkUpdate")
            {
                if (checkingUpdate || downloadingUpdate != null) return;
                checkingUpdate = true;
                try
                {
                    var include = m.TryGetProperty("includePrerelease", out var flag) && flag.ValueKind == JsonValueKind.True;
                    Post("updateResult", await releases.Check(lifetime, include));
                }
                finally { checkingUpdate = false; }
                return;
            }
            if (action == "downloadUpdate")
            {
                if (downloadingUpdate != null) return;
                var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                downloadingUpdate = cts;
                try
                {
                    var result = await releases.DownloadAsync(ev => Post("updateDownload", ev), cts.Token);
                    Post("updateDownload", result);
                    if (result.State == "ready") LaunchDownloadedUpdate();
                }
                finally
                {
                    downloadingUpdate = null;
                    cts.Dispose();
                }
                return;
            }
            if (action == "cancelDownload")
            {
                downloadingUpdate?.Cancel();
                return;
            }
            if (action == "installUpdate")
            {
                LaunchDownloadedUpdate();
                return;
            }
            if (action == "mapLicense")
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "https://www.openstreetmap.org/copyright") { UseShellExecute = true });
                return;
            }
            if (action == "openRelease")
            {
                if (!releases.OpenRelease()) Post("releaseError", "无法打开默认浏览器，请检查 Windows 的默认应用设置。");
                return;
            }
            if (action == "stop") { scanning?.Cancel(); return; }
            if (action == "stopFrames") { frameJob?.Cancel(); return; }
            bool frame = action is "pickFrames" or "exportFrames" or "exportContactSheet" or "removeFrames" or "setFrameFolder";
            bool editor = action is "listEditors" or "addEditor" or "removeEditor" or "openEditor";
            var write = frame || action is "edit" or "addEditor" or "removeEditor" or "openEditor" or "recycle" or "restore" or "undoBatch" or "purge" or "emptyBin" or "forgetMissing";
            if (write) lastWrite = finished.Task;
            lastCommand = finished.Task;
            await previous;
            if (closing && !write || lifetime.IsCancellationRequested) return;
            if (frame)
            {
                if (!closing) await FrameCommand(action!, m);
                return;
            }
            if (editor)
            {
                if (!closing) await EditorCommand(action!, m);
                return;
            }
            if (refreshing) throw new InvalidOperationException("正在核对回收记录，请稍后重试");
            if (scanning != null && action != "edit") throw new InvalidOperationException("请先等待扫描完成或停止扫描");
            switch (action)
            {
                case "ready":
                    Post("appVersion", Updates.Current);
                    Post("frameFolders", db.FrameFolders);
                    await RefreshBin(inspectAll: false);
                    if (db.Interrupted != 0) Post("message", "上次回收中断，已停止操作，请重新核对文件。");
                    await StartScan(db.Folders.ToArray(), false, fast: true);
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
                    var root = new Folder(chosen, m.GetProperty("recursive").GetBoolean());
                    chosen = null;
                    await StartScan([root], true);
                    break;
                case "refreshBin": await RefreshBin(); break;
                case "refresh":
                    await RefreshBin();
                    await StartScan(db.Folders.ToArray(), false);
                    break;
                case "detach":
                    db.Detach(db.Folders.Single(f => f.Path == m.GetProperty("path").GetString()));
                    Library();
                    break;
                case "edit":
                    await Edit(m);
                    break;
                case "recycle" or "restore" or "undoBatch" or "purge" or "emptyBin" or "forgetMissing":
                    Recycling = true;
                    try { await BinCommand(action, m); }
                    finally { Recycling = false; }
                    break;
            }
        }
        catch (Exception ex)
        {
            if (lifetime.IsCancellationRequested) return;
            Library();
            Post("error", ex.Message);
        }
        finally { finished.TrySetResult(); }
    }

    void LaunchDownloadedUpdate()
    {
        var (ok, launchedInstaller, err) = releases.InstallDownloaded();
        if (!ok)
        {
            Post("releaseError", err ?? "无法打开安装包。");
            return;
        }
        if (launchedInstaller)
        {
            if (!Recycling && requestClose != null)
            {
                Post("updateDownload", new UpdateDownloadEvent("installing",
                    Message: "已启动安装程序，当前窗口将自动关闭以便直接升级…"));
                requestClose();
            }
            else
            {
                Post("updateDownload", new UpdateDownloadEvent("ready",
                    Message: "已启动安装程序，请先关闭当前 Photo Desk 窗口后继续安装。", ActionLabel: "重新启动安装程序"));
            }
        }
    }
}
