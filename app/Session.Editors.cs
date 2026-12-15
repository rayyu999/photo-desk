using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace PhotoDesk;

internal sealed partial class Session
{
    List<ExternalEditorEntry>? cachedDetectedEditors;

    async Task<List<ExternalEditorEntry>> LoadEditorsAsync(bool refresh = false)
    {
        if (refresh || cachedDetectedEditors == null)
        {
            var detect = editorHooks?.Detect ?? ExternalEditors.DetectInstalled;
            cachedDetectedEditors = await Task.Run(detect, lifetime);
        }
        return ExternalEditors.Merge(cachedDetectedEditors, db.EditorPrefs);
    }

    object EditorsPayload(List<ExternalEditorEntry> list, string? addedId = null, bool dismissed = false) => new
    {
        platform = "windows",
        lastEditorId = db.EditorPrefs.LastEditorId,
        addedId,
        dismissed,
        editors = list.Select(e => new ExternalEditorView(e.Id, e.Name, e.Detail, e.Source, e.SupportsMultiple, e.Installed))
    };

    async Task EditorCommand(string action, JsonElement message)
    {
        switch (action)
        {
            case "listEditors":
            {
                var list = await LoadEditorsAsync(refresh: true);
                Post("editorsList", EditorsPayload(list));
                break;
            }
            case "addEditor":
            {
                if (editorHooks == null) throw new InvalidOperationException("当前环境不支持添加外部程序");
                if (choosing) return;
                choosing = true;
                string? picked;
                try { picked = await dispatcher.InvokeAsync(editorHooks.PickExecutable, DispatcherPriority.Normal, lifetime); }
                finally { choosing = false; }
                if (string.IsNullOrWhiteSpace(picked))
                {
                    var current = await LoadEditorsAsync();
                    Post("editorsList", EditorsPayload(current, dismissed: true));
                    return;
                }
                var full = Path.GetFullPath(picked);
                if (!File.Exists(full) || !full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("请选择有效的 Windows 可执行程序（.exe）。");

                var list = await LoadEditorsAsync(refresh: true);
                var existing = list.FirstOrDefault(e =>
                    string.Equals(e.ExecutablePath, full, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    Post("editorsList", EditorsPayload(list, addedId: existing.Id));
                    return;
                }
                var name = await Task.Run(() => ExternalEditors.FriendlyName(full), lifetime);
                var custom = new CustomEditor("custom:" + Guid.NewGuid().ToString("N")[..12], name, full);
                var nextCustom = new List<CustomEditor>(db.EditorPrefs.Custom ?? []) { custom };
                db.SaveEditorPrefs(db.EditorPrefs with { Custom = nextCustom });
                var updated = await LoadEditorsAsync();
                Post("editorsList", EditorsPayload(updated, addedId: custom.Id));
                break;
            }
            case "removeEditor":
            {
                var id = message.GetProperty("id").GetString() ?? "";
                var nextCustom = (db.EditorPrefs.Custom ?? []).Where(c => c.Id != id).ToList();
                var nextLast = db.EditorPrefs.LastEditorId == id ? null : db.EditorPrefs.LastEditorId;
                db.SaveEditorPrefs(new ExternalEditorPrefs(nextCustom, nextLast));
                var updated = await LoadEditorsAsync();
                Post("editorsList", EditorsPayload(updated));
                break;
            }
            case "openEditor":
            {
                var editorId = message.GetProperty("editorId").GetString() ?? "";
                var tickets = message.GetProperty("items").Deserialize<Ticket[]>(Json) ?? [];
                if (tickets.Length == 0)
                {
                    Post("editorResult", new EditorLaunchResult(false, 0, 0, [], Error: "请先选择照片"));
                    return;
                }
                var validPaths = new List<string>();
                var issues = new List<Issue>();
                var seenIds = new HashSet<string>();
                foreach (var ticket in tickets)
                {
                    if (!seenIds.Add(ticket.Id)) continue;
                    var photo = db.Photos.GetValueOrDefault(ticket.Id);
                    if (photo == null || photo.Version != ticket.Version || !db.Active(photo))
                    {
                        issues.Add(new(photo?.Path ?? ticket.Id, "照片已变化或已移入回收站"));
                        continue;
                    }
                    bool exists = await Task.Run(() => File.Exists(photo.Path), lifetime);
                    if (!exists)
                    {
                        issues.Add(new(photo.Path, "文件离线或不存在"));
                        continue;
                    }
                    validPaths.Add(photo.Path);
                }
                if (validPaths.Count == 0)
                {
                    Post("editorResult", new EditorLaunchResult(false, 0, issues.Count, issues,
                        Error: "所选照片离线或已变化，请刷新图库后重试"));
                    return;
                }
                if (editorId == "reveal")
                {
                    var reveal = editorHooks?.RevealInExplorer ?? ExternalEditors.RevealInExplorer;
                    if (validPaths.Count == 1)
                    {
                        await Task.Run(() => reveal(validPaths[0], true), lifetime);
                    }
                    else
                    {
                        var dirs = validPaths.Select(p => Path.GetDirectoryName(p) ?? "")
                            .Where(d => d.Length > 0)
                            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                        if (dirs.Count == 1) await Task.Run(() => reveal(dirs[0], false), lifetime);
                        else await Task.Run(() => reveal(validPaths[0], true), lifetime);
                    }
                    Post("editorResult", new EditorLaunchResult(true, validPaths.Count, issues.Count, issues,
                        EditorName: "资源管理器", LastEditorId: db.EditorPrefs.LastEditorId));
                    return;
                }
                if (editorId == "openWith")
                {
                    if (validPaths.Count > 1)
                    {
                        Post("editorResult", new EditorLaunchResult(false, 0, issues.Count, issues,
                            Error: "系统「打开方式」仅支持单张照片，请直接选择修图软件或单选照片"));
                        return;
                    }
                    var openWith = editorHooks?.OpenWith ?? ExternalEditors.LaunchOpenWith;
                    await Task.Run(() => openWith(validPaths[0]), lifetime);
                    Post("editorResult", new EditorLaunchResult(true, 1, issues.Count, issues,
                        EditorName: "系统打开方式", LastEditorId: db.EditorPrefs.LastEditorId));
                    return;
                }
                var editors = await LoadEditorsAsync();
                var target = editors.FirstOrDefault(e => e.Id == editorId);
                if (target == null || !target.Installed)
                {
                    Post("editorResult", new EditorLaunchResult(false, 0, issues.Count, issues,
                        Error: "未找到该修图软件，可能已被移动或卸载"));
                    return;
                }
                var launch = editorHooks?.LaunchProcess ?? ExternalEditors.LaunchExecutable;
                try
                {
                    await Task.Run(() => launch(target.ExecutablePath, validPaths), lifetime);
                }
                catch (Exception ex)
                {
                    Post("editorResult", new EditorLaunchResult(false, 0, issues.Count, issues,
                        EditorName: target.Name, Error: ex.Message));
                    return;
                }
                db.SaveEditorPrefs(db.EditorPrefs with { LastEditorId = target.Id });
                Post("editorResult", new EditorLaunchResult(true, validPaths.Count, issues.Count, issues,
                    EditorName: target.Name, LastEditorId: target.Id));
                break;
            }
        }
    }
}
