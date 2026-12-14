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
        bool dismissed = false;
        void Progress(int current, int total)
        {
            Post("frameProgress", new { current, total });
        }
        try
        {
            if (action == "pickFrames")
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
            else
            {
                var options = message.GetProperty("options").Deserialize<FrameOptions>(Json)!;
                options.Validate();
                var items = message.GetProperty("items").Deserialize<Ticket[]>(Json)!;
                if (items.Length == 0 || items.Select(t => t.Id).Distinct().Count() != items.Length)
                    throw new InvalidOperationException("请重新选择要导出的照片");
                var path = await dispatcher.InvokeAsync(framePickers.Directory, DispatcherPriority.Normal, job.Token);
                if (path == null) { dismissed = true; return; }
                directory = await Task.Run(() => FrameExport.Destination(path, framePickers.Home), job.Token);
                // One file at a time bounds peak memory even at 4096 × 4096.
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
                        saved.Add(await Task.Run(() => FrameExport.Write(photo, directory, options, job.Token), job.Token));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        issues.Add(new(photo?.Path ?? $"第 {i+1} 张", ex.Message));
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
            Post("frameResult", new { added, saved, directory, issues, dismissed, cancelled = job.IsCancellationRequested });
        }
    }
}
