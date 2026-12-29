using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace PhotoDesk;

internal sealed record FramePickers(string Home, Func<string[]> Files, Func<string?> Directory);

internal sealed partial class Session
{
    CancellationTokenSource? frameJob;

    // Only native dialogs supply paths. The page keeps opaque tickets for both
    // library photos and temporary picks, and cannot specify an output filename.
    async Task FrameCommand(string action, JsonElement message)
    {
        if (assets == null || framePickers == null) throw new InvalidOperationException("相框功能未就绪");
        if (action == "removeFrames")
        {
            foreach (var id in message.GetProperty("ids").Deserialize<string[]>(Json)!)
                assets.FrameSources.Remove(id);
            return;
        }

        using var job = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        frameJob = job;
        var issues = new List<Issue>();
        var added = new List<object>();
        var saved = new List<string>();
        string? directory = null;
        bool dismissed = false, folderError = false;
        string? warning = null;
        async Task<string?> PickDirectory()
        {
            var path = await dispatcher.InvokeAsync(framePickers.Directory, DispatcherPriority.Normal, job.Token);
            if (path == null) return null;
            return await Task.Run(() => FrameExport.Destination(path, framePickers.Home), job.Token);
        }
        void Progress(int current, int total)
        {
            Post("frameProgress", new { current, total });
        }
        try
        {
            if (action == "setFrameFolder")
            {
                var folders = db.FrameFolders;
                switch (message.GetProperty("mode").GetString())
                {
                    case "pick":
                        var path = await PickDirectory();
                        if (path != null) db.SaveFrameFolders(folders with { Pinned = path, PreferLast = false });
                        break;
                    case "pinned" when folders.Pinned != null:
                        db.SaveFrameFolders(folders with { PreferLast = false });
                        break;
                    case "last":
                        db.SaveFrameFolders(folders with { PreferLast = true });
                        break;
                    case "clear": db.SaveFrameFolders(new()); break;
                    default: throw new InvalidOperationException("请重新选择导出位置");
                }
                dismissed = true;
            }
            else if (action == "pickFrames")
            {
                var paths = await dispatcher.InvokeAsync(framePickers.Files, DispatcherPriority.Normal, job.Token);
                dismissed = paths.Length == 0;
                for (int i = 0; i < paths.Length; i++)
                {
                    job.Token.ThrowIfCancellationRequested();
                    string path = paths[i];
                    try
                    {
                        var photo = await Task.Run(() => FrameExport.Open(path, framePickers.Home), job.Token);
                        assets.FrameSources.Add(photo.Id, photo);
                        added.Add(Show(photo));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        issues.Add(new(path, LocalFile.Reason(path, ex)));
                    }
                    Progress(i + 1, paths.Length);
                }
            }
            else if (action == "exportContactSheet")
            {
                var options = message.GetProperty("options").Deserialize<ContactSheetOptions>(Json)!;
                options.Validate();
                var items = message.GetProperty("items").Deserialize<Ticket[]>(Json)!;
                if (items.Length == 0 || items.Select(t => t.Id).Distinct().Count() != items.Length)
                    throw new InvalidOperationException("请重新选择要导出全览图的照片");
                var remembered = db.FrameFolders.Current;
                folderError = true;
                directory = remembered == null || message.TryGetProperty("chooseFolder", out var choose) && choose.GetBoolean()
                    ? await PickDirectory()
                    : await Task.Run(() => FrameExport.Destination(remembered, framePickers.Home), job.Token);
                folderError = false;
                if (directory == null) { dismissed = true; return; }
                var resolved = new List<Photo>(items.Length);
                for (int i = 0; i < items.Length; i++)
                {
                    var ticket = items[i];
                    var photo = assets.FrameSources.GetValueOrDefault(ticket.Id) ?? db.Photos.GetValueOrDefault(ticket.Id);
                    if (photo != null && photo.Version == ticket.Version &&
                        (assets.FrameSources.ContainsKey(ticket.Id) || db.Active(photo)))
                    {
                        resolved.Add(photo);
                    }
                    else
                    {
                        issues.Add(new(photo?.Path ?? $"第 {i + 1} 张", "原图已变化或移出图库，已跳过"));
                    }
                }
                if (resolved.Count == 0)
                {
                    if (issues.Count == 0) issues.Add(new(directory, "没有可导出的有效照片"));
                }
                else
                {
                    try
                    {
                        var output = await Task.Run(() => ContactSheet.Write(resolved, directory, options,
                            (cur, tot) => dispatcher.BeginInvoke(() => Progress(cur, tot)), job.Token), job.Token);
                        saved.Add(output);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        issues.Add(new(directory, ex.Message));
                        if (ex is FrameDirectoryException) folderError = true;
                    }
                }
            }
            else
            {
                var options = message.GetProperty("options").Deserialize<FrameOptions>(Json)!;
                options.Validate();
                var items = message.GetProperty("items").Deserialize<Ticket[]>(Json)!;
                if (items.Length == 0 || items.Select(t => t.Id).Distinct().Count() != items.Length)
                    throw new InvalidOperationException("请重新选择要导出的照片");
                var remembered = db.FrameFolders.Current;
                folderError = true;
                directory = remembered == null || message.TryGetProperty("chooseFolder",out var choose) && choose.GetBoolean()
                    ? await PickDirectory()
                    : await Task.Run(() => FrameExport.Destination(remembered, framePickers.Home), job.Token);
                folderError = false;
                if (directory == null) { dismissed = true; return; }
                // Compose one canvas at a time, including variable-size originals.
                for (int i = 0; i < items.Length; i++)
                {
                    job.Token.ThrowIfCancellationRequested();
                    var ticket = items[i];
                    var photo = assets.FrameSources.GetValueOrDefault(ticket.Id) ?? db.Photos.GetValueOrDefault(ticket.Id);
                    try
                    {
                        if (photo == null || photo.Version != ticket.Version ||
                            (!assets.FrameSources.ContainsKey(ticket.Id) && !db.Active(photo)))
                            throw new IOException("原图已变化或移出图库，请重新添加");
                        int frameIndex = i;
                        saved.Add(await Task.Run(() => FrameExport.Write(photo, directory, options, job.Token, frameIndex), job.Token));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        issues.Add(new(photo?.Path ?? $"第 {i+1} 张", ex.Message));
                        if (ex is FrameDirectoryException && saved.Count == 0) { folderError = true; break; }
                    }
                    Progress(i + 1, items.Length);
                }
            }
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { }
        catch (Exception ex) { issues.Add(new(directory ?? "", ex.Message)); }
        finally
        {
            frameJob = null;
            if (saved.Count > 0)
            {
                try { db.SaveFrameFolders(db.FrameFolders with { Last = directory }); }
                catch (Exception) { warning = "本次已导出，但未能记住此目录。"; }
            }
            Post("frameFolders", db.FrameFolders);
            Post("frameResult", new { added, saved, directory, issues, dismissed, folderError, warning, cancelled = job.IsCancellationRequested });
        }
    }
}
