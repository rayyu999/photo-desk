using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using PhotoDesk;

internal static class EditorTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("FAIL editor " + label);
        Console.WriteLine("PASS editor " + label);
    }

    public static Task Run(string rootHome, string fixture)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try { await RunCore(rootHome, fixture, dispatcher); tcs.TrySetResult(); }
                catch (Exception ex) { tcs.TrySetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    static async Task RunCore(string rootHome, string fixture, Dispatcher dispatcher)
    {
        var work = Directory.CreateDirectory(Path.Combine(rootHome, "editor-tests")).FullName;
        var photosDir = Directory.CreateDirectory(Path.Combine(work, "photos")).FullName;
        var toolsDir = Directory.CreateDirectory(Path.Combine(work, "tools")).FullName;

        string p1 = Path.Combine(photosDir, "shot1.jpg");
        string p2 = Path.Combine(photosDir, "shot2.jpg");
        string p3 = Path.Combine(photosDir, "shot3.jpg");
        File.Copy(fixture, p1);
        File.Copy(fixture, p2);
        File.Copy(fixture, p3);

        string lrExe = Path.Combine(toolsDir, "Lightroom.exe");
        string xtExe = Path.Combine(toolsDir, "Xingtu.exe");
        string missingExe = Path.Combine(toolsDir, "RemovedEditor.exe");
        File.WriteAllText(lrExe, "stub");
        File.WriteAllText(xtExe, "stub");

        // 1. Merge ordering, deduplication, and missing-exe marking
        var detected = new List<ExternalEditorEntry>
        {
            new("detected:lightroom-classic", "Adobe Lightroom Classic", "Lightroom.exe", "detected", lrExe)
        };
        var merged = ExternalEditors.Merge(detected, new ExternalEditorPrefs(
            [
                new CustomEditor("custom:dup", "LR Duplicate", lrExe),
                new CustomEditor("custom:xt", "醒图", xtExe),
                new CustomEditor("custom:gone", "已卸载", missingExe)
            ],
            LastEditorId: "custom:xt"));
        Check(merged.Count == 3, "merge deduplicates matching path");
        Check(merged[0].Id == "custom:xt" && merged[0].Installed, "last used editor floats first");
        Check(merged[1].Id == "detected:lightroom-classic", "detected editor preserved");
        Check(merged[2].Id == "custom:gone" && !merged[2].Installed, "missing custom exe marked uninstalled");

        // 2. Catalog persistence across restart
        var dbHome = Path.Combine(work, "db");
        using (var catalog = new Catalog(dbHome))
        {
            var folder = new Folder(photosDir, false);
            catalog.Register(folder);
            var scan = catalog.CreateScan();
            await scan.Run(folder, catalog.Snapshot(), batch => { catalog.Merge(batch); return Task.CompletedTask; }, default);
            catalog.Finish(folder, scan);
            Check(catalog.Photos.Count == 3, "catalog indexed 3 test photos");

            string? picked = xtExe;
            string? launchedExe = null;
            List<string> launchedArgs = [];
            string? openWithArg = null;
            (string Path, bool Select)? revealed = null;
            var messages = new List<(string Type, JsonElement Data)>();

            var hooks = new EditorHooks(
                PickExecutable: () => picked,
                LaunchProcess: (exe, files) => { launchedExe = exe; launchedArgs = [.. files]; },
                OpenWith: file => openWithArg = file,
                RevealInExplorer: (path, sel) => revealed = (path, sel),
                Detect: () => [.. detected]);

            var session = new Session(catalog, dispatcher, () => null,
                json =>
                {
                    var doc = JsonDocument.Parse(json);
                    messages.Add((doc.RootElement.GetProperty("type").GetString()!,
                        doc.RootElement.GetProperty("data").Clone()));
                },
                CancellationToken.None, editorHooks: hooks);

            // listEditors
            await session.Receive("""{"action":"listEditors"}""");
            var listMsg = messages.Last(m => m.Type == "editorsList").Data;
            Check(listMsg.GetProperty("platform").GetString() == "windows", "listEditors reports windows");
            Check(listMsg.GetProperty("editors").GetArrayLength() == 1, "listEditors returns detected editor");

            // addEditor
            await session.Receive("""{"action":"addEditor"}""");
            var addMsg = messages.Last(m => m.Type == "editorsList").Data;
            string? customId = addMsg.GetProperty("addedId").GetString();
            Check(customId != null && customId.StartsWith("custom:"), "addEditor creates custom entry");
            Check(addMsg.GetProperty("editors").GetArrayLength() == 2, "custom editor appears in list");

            // addEditor duplicate returns same id without adding another row
            await session.Receive("""{"action":"addEditor"}""");
            var dupMsg = messages.Last(m => m.Type == "editorsList").Data;
            Check(dupMsg.GetProperty("addedId").GetString() == customId &&
                  dupMsg.GetProperty("editors").GetArrayLength() == 2, "addEditor deduplicates same exe");

            // addEditor dismissed
            picked = null;
            await session.Receive("""{"action":"addEditor"}""");
            Check(messages.Last(m => m.Type == "editorsList").Data.GetProperty("dismissed").GetBoolean(),
                "addEditor reports dismissal");

            // openEditor single + batch + skips missing file
            var all = catalog.Photos.Values.OrderBy(p => p.Path, StringComparer.OrdinalIgnoreCase).ToList();
            File.Delete(p3); // simulate offline/missing third file
            var payload = JsonSerializer.Serialize(new
            {
                action = "openEditor",
                editorId = customId,
                items = all.Select(p => new { id = p.Id, version = p.Version })
            });
            await session.Receive(payload);
            var openMsg = messages.Last(m => m.Type == "editorResult").Data;
            Check(openMsg.GetProperty("ok").GetBoolean(), "openEditor succeeds with partial offline");
            Check(openMsg.GetProperty("launched").GetInt32() == 2 && openMsg.GetProperty("skipped").GetInt32() == 1,
                "openEditor launches 2 online and skips 1 missing");
            Check(launchedExe == xtExe && launchedArgs.Count == 2 &&
                  launchedArgs.Contains(p1) && launchedArgs.Contains(p2),
                "openEditor passes exact real file paths");
            Check(openMsg.GetProperty("lastEditorId").GetString() == customId, "openEditor remembers lastEditorId");

            // openWith rejects multi, succeeds single
            var multiOpenWith = JsonSerializer.Serialize(new
            {
                action = "openEditor",
                editorId = "openWith",
                items = new[] { new { id = all[0].Id, version = all[0].Version }, new { id = all[1].Id, version = all[1].Version } }
            });
            await session.Receive(multiOpenWith);
            Check(!messages.Last(m => m.Type == "editorResult").Data.GetProperty("ok").GetBoolean(),
                "openWith rejects multiple files");

            var singleOpenWith = JsonSerializer.Serialize(new
            {
                action = "openEditor",
                editorId = "openWith",
                items = new[] { new { id = all[0].Id, version = all[0].Version } }
            });
            await session.Receive(singleOpenWith);
            Check(messages.Last(m => m.Type == "editorResult").Data.GetProperty("ok").GetBoolean() &&
                  openWithArg == all[0].Path, "openWith launches single file");

            // reveal single selects file; multi same folder opens folder
            var singleReveal = JsonSerializer.Serialize(new
            {
                action = "openEditor",
                editorId = "reveal",
                items = new[] { new { id = all[0].Id, version = all[0].Version } }
            });
            await session.Receive(singleReveal);
            Check(revealed == (all[0].Path, true), "reveal single selects file");

            var multiReveal = JsonSerializer.Serialize(new
            {
                action = "openEditor",
                editorId = "reveal",
                items = new[] { new { id = all[0].Id, version = all[0].Version }, new { id = all[1].Id, version = all[1].Version } }
            });
            await session.Receive(multiReveal);
            Check(revealed == (photosDir, false), "reveal multi opens shared folder");
        }

        // 3. Reopen catalog to verify persistence, then test removeEditor
        using (var reopened = new Catalog(dbHome))
        {
            Check(reopened.EditorPrefs.Custom.Count == 1 &&
                  reopened.EditorPrefs.LastEditorId == reopened.EditorPrefs.Custom[0].Id,
                "custom editor and lastEditorId persist across restart");
            var customId = reopened.EditorPrefs.Custom[0].Id;
            var messages = new List<(string Type, JsonElement Data)>();
            var session = new Session(reopened, dispatcher, () => null,
                json =>
                {
                    var doc = JsonDocument.Parse(json);
                    messages.Add((doc.RootElement.GetProperty("type").GetString()!,
                        doc.RootElement.GetProperty("data").Clone()));
                },
                CancellationToken.None, editorHooks: new EditorHooks(() => null, Detect: () => [.. detected]));
            await session.Receive(JsonSerializer.Serialize(new { action = "removeEditor", id = customId }));
            Check(reopened.EditorPrefs.Custom.Count == 0 && reopened.EditorPrefs.LastEditorId == null,
                "removeEditor deletes custom entry and clears matching lastEditorId");
        }

        // 4. LaunchExecutable rejects nonexistent exe
        try
        {
            ExternalEditors.LaunchExecutable(missingExe, [p1]);
            throw new Exception("launched missing exe");
        }
        catch (FileNotFoundException) { Check(true, "LaunchExecutable rejects missing exe"); }
    }
}
