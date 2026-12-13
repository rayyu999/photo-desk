using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using PhotoDesk;

internal static class DesktopSmoke
{
    static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    // Every surviving file must still be the exact sample copy that was created here.
    static void VerifyFiles(string root, IReadOnlyDictionary<string, string> hashes, int expected)
    {
        var found = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => !string.Equals(Path.GetFileName(f), "manifest.json", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (found.Length != expected) throw new Exception($"Expected {expected} files, found {found.Length}");
        foreach (var file in found)
            if (!hashes.TryGetValue(Path.GetFileName(file), out var hash) || Hash(file) != hash)
                throw new Exception("Unexpected content " + file);
    }

    public static Task Run(string sampleDir)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var testDir = Directory.CreateTempSubdirectory("PhotoDesk-ui-").FullName;
            var photos = Directory.CreateDirectory(Path.Combine(testDir,"山野 & 海岸线")).FullName;
            var sub = Directory.CreateDirectory(Path.Combine(photos, "沿途")).FullName;
            var home = Path.Combine(testDir,"library");
            var files = Directory.GetFiles(sampleDir,"*.jpg").Order().ToArray();
            var hashes = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            for (int i=0; i<120; i++)
            {
                string dest = Path.Combine(i<100?photos:sub, $"DSC_{8426-i*3}.JPG");
                if (i == 2)
                {
                    dest = Path.ChangeExtension(dest, ".RAF");
                    File.WriteAllBytes(dest, RawPhotoTests.PortraitRaf(File.ReadAllBytes(files[0])));
                }
                else File.Copy(files[i%files.Length],dest);
                File.SetLastWriteTime(dest, new DateTime(2026,10,16,18,54,0).AddMinutes(-i));
                hashes[Path.GetFileName(dest)] = Hash(dest);
            }
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            // Keep the regression window off screen so it never steals focus from the user.
            var window = new DeskWindow(home, () => photos)
            {
                ShowActivated = false, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -2400, Top = -2000
            };
            window.Loaded += async (_,_) =>
            {
                try
                {
                    await window.Start();
                    var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    window.Browser.Environment.BrowserProcessExited += (_, _) => exited.TrySetResult();
                    var (rated, lastEdit) = await Exercise(window, photos, hashes);
                    var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    window.Closed += (_, _) => closed.TrySetResult();
                    window.Close();
                    await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    Photo cached, thumbOnly;
                    using (var db = new Catalog(home))
                    {
                        if (db.Photos.Count != 116 || db.Photos.Values.Any(p => p.Trashed || p.Marked) ||
                            !db.Photos.Values.Any(p=>p.Stars==4) ||
                            !db.Photos.Values.Any(p => Path.GetFileName(p.Path) == rated && p.Stars == 3) ||
                            !db.Photos.Values.Any(p => Path.GetFileName(p.Path) == lastEdit && p.Stars == 2))
                            throw new Exception("Incorrect persisted state");
                        cached = db.Photos.Values.Single(p => Path.GetFileName(p.Path) == rated);
                        thumbOnly = db.Photos.Values.Where(p => p.Stars == 0)
                            .OrderByDescending(p => p.Info.Date)
                            .First(p => !File.Exists(Path.Combine(PreviewCache.DirectoryFor(home), PreviewCache.Name(p,3072))));
                        await new Assets(db,new PreviewCache(home)).Preview(thumbOnly,512);
                    }
                    VerifyFiles(photos, hashes, 116);
                    Console.WriteLine("PASS WebView2 -> SQLite persistence");
                    await exited.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    await OfflineRestart(home, photos, cached, thumbOnly);
                    VerifyFiles(photos, hashes, 116);
                    Directory.Delete(testDir, true);
                    finished.TrySetResult();
                }
                catch (Exception ex) { finished.TrySetException(ex); }
                finally { app.Shutdown(); }
            };
            app.Run(window);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return finished.Task;
    }

    static Task<string> Evaluate(CoreWebView2 core, string body)
    {
        const string helpers = "const q=s=>document.querySelector(s),hit=s=>q(s).click(),key=(k,ctrlKey=false)=>document.body.dispatchEvent(new KeyboardEvent('keydown',{key:k,ctrlKey,bubbles:true}));";
        return core.ExecuteScriptAsync("(()=>{"+helpers+body+"})()");
    }

    static async Task WaitFor(CoreWebView2 core, string expression)
    {
        var until=Stopwatch.StartNew();
        while(await Evaluate(core, "return !!("+expression+")")!="true")
        {
            if(until.ElapsedMilliseconds>10000)
                throw new Exception(expression+" failed. URL "+core.Source+" "+await Evaluate(core, "return document.body?.innerText.slice(0,750)"));
            await Task.Delay(40);
        }
        Console.WriteLine("PASS "+expression);
    }

    // Start a new catalog, Assets instance and browser process while the entire
    // sample root is unavailable. No previous in-memory image can satisfy a hit.
    static async Task OfflineRestart(string home, string photos, Photo cached, Photo thumbOnly)
    {
        Directory.Move(photos, photos + ".away");
        var window = new DeskWindow(home)
        {
            ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -2400, Top = -2000
        };
        try
        {
            window.Show();
            await window.Start();
            var core = window.Browser;
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            core.Environment.BrowserProcessExited += (_, _) => exited.TrySetResult();
            var responses = new HashSet<string>();
            int misses = 0;
            core.WebResourceResponseReceived += (_, e) =>
            {
                if (e.Request.Uri.EndsWith($"/large/{thumbOnly.Id}/{thumbOnly.Version}", StringComparison.Ordinal) &&
                    e.Response.StatusCode == 404) misses++;
                if (e.Request.Uri.EndsWith($"/{cached.Id}/{cached.Version}", StringComparison.Ordinal) &&
                    e.Response.StatusCode == 200 && e.Response.Headers.GetHeader("Cache-Control") == "no-store")
                    responses.Add(new Uri(e.Request.Uri).Segments[1]);
            };
            await WaitFor(core, "document.body.dataset.busy==='false' && q('.tile .state')?.textContent==='文件离线'");
            await Evaluate(core, "hit('[data-view=none]')");
            var small = $".tile[data-id='{thumbOnly.Id}']";
            await WaitFor(core, $"q(\"{small} img\")?.naturalWidth>0");
            await Evaluate(core, $"hit(\"{small}\");q('#size').value=q('#size').max;q('#size').dispatchEvent(new Event('input'))");
            await WaitFor(core, $"q(\"{small}\")?.dataset.detail && q(\"{small} img\").currentSrc.includes('/thumb/') && " +
                $"q(\"{small} img\").naturalWidth>0 && q(\"{small} .missing\").hidden");
            await Evaluate(core, "q('#size').dispatchEvent(new Event('input'))");
            await Task.Delay(350);
            if (misses != 1) throw new Exception($"Expected one offline detail request, got {misses}");
            await Evaluate(core, "q('#size').value=43;q('#size').dispatchEvent(new Event('input'))");
            await Evaluate(core, "q('#ratingFilter').value='3';q('#ratingFilter').dispatchEvent(new Event('change',{bubbles:true}))");
            var tile = $".tile[data-id='{cached.Id}']";
            await WaitFor(core, $"q(\"{tile} .state\")?.textContent==='文件离线' && q(\"{tile} img\")?.naturalWidth>0");
            await Evaluate(core, $"hit(\"{tile}\");key(' ')");
            await WaitFor(core, $"q('#large').currentSrc.endsWith('/large/{cached.Id}/{cached.Version}') && " +
                "q('#large').naturalWidth>0 && q('#largeError').hidden && q('#folderName').textContent==='文件离线' && " +
                "document.querySelectorAll('#rating .lit:disabled').length===3 && q('#mark').disabled");
            if (!responses.SetEquals(["thumb/", "large/"]))
                throw new Exception("Expected offline previews with no-store headers, got " + string.Join(", ", responses));
            Console.WriteLine("PASS offline WebView2 restart loads thumbnail and full preview from native disk cache");
            window.Close();
            await exited.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            if (window.IsVisible) window.Close();
            Directory.Move(photos + ".away", photos);
        }
    }

    static async Task<(string, string)> Exercise(DeskWindow window, string photos, IReadOnlyDictionary<string,string> hashes)
    {
        var core = window.Browser;
        Task<string> Eval(string body) => Evaluate(core, body);
        Task Wait(string expression) => WaitFor(core, expression);
        async Task<string> Text(string expression) => JsonSerializer.Deserialize<string>(await Eval("return "+expression))!;
        async Task Shot(string label)
        {
            await Task.Delay(250);
            await using var output=File.Create("desktop-"+label+".png");
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,output);
        }
        // Wait for this scan, not the gap between its library and scanning events.
        async Task Refresh()
        {
            await Eval("""
                window.scanDone=false;
                chrome.webview.addEventListener('message',function done(e){
                  if(e.data.type!=='done')return;
                  chrome.webview.removeEventListener('message',done);
                  window.scanDone=true;
                });
                key('F5');
                """);
            await Wait("window.scanDone && document.body.dataset.busy==='false'");
        }
        // Marks one photo from the far end of the list and returns its file name.
        async Task<string> MarkOne()
        {
            await Eval("hit('[data-view=all]');q('#gridView').scrollTop=1e6");
            await Wait("Array.from(document.querySelectorAll('.tile')).some(t=>t.offsetTop>=q('#gridView').scrollTop)");
            await Eval("Array.from(document.querySelectorAll('.tile')).find(t=>t.offsetTop>=q('#gridView').scrollTop).click()");
            var name = await Text("q('#name').textContent");
            await Eval("key('Delete')");
            return name;
        }
        // The recycle bin lives under the same root, so "moved" and "gone" differ.
        void ExpectAt(string path, string what)
        {
            if (!File.Exists(path) || Hash(path) != hashes[Path.GetFileName(path)]) throw new Exception(what);
        }
        void ExpectMoved(string path, string what)
        {
            var name = Path.GetFileName(path);
            var matches = Directory.GetFiles(photos, name, SearchOption.AllDirectories);
            if (File.Exists(path) || matches.Length != 1 || Hash(matches[0]) != hashes[name]) throw new Exception(what);
        }
        void ExpectGone(string path, string what)
        {
            if (Directory.GetFiles(photos, Path.GetFileName(path), SearchOption.AllDirectories).Length != 0)
                throw new Exception(what);
        }
        // Unknown IDs get a 404 from the local catalog. No path is sent to the file system.
        void Post(string type, object data) =>
            core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type, data }));
        object Row(string id, string path, bool trashed = false, bool offline = false) => new
        {
            id, path, version = "v1", stars = 0, marked = false, trashed,
            trashRoot = trashed ? Path.GetDirectoryName(path) : null,
            trashPath = trashed ? path : null,
            trashBatch = trashed ? "synthetic" : null,
            trashAt = trashed ? "2026-12-13T10:00:00+08:00" : null,
            binStatus = trashed ? "ok" : null, offline,
            info = new { width = 1600, height = 1200, orientation = 1, date = "2026.10.16 18:54:00",
                         camera = (string?)null, lens = (string?)null, fromExif = false },
            bytes = 1048576L, file = Path.GetFileName(path), directory = Path.GetDirectoryName(path)
        };

        await Wait("q('#startImport')");
        await Shot("empty");
        await Eval("hit('[data-view=bin]')");
        await Wait("document.body.dataset.busy==='false' && !q('#empty').hidden && q('#empty strong').textContent==='回收站是空的' && " +
                   "q('#empty p').textContent.includes('恢复或彻底删除') && !q('#startImport') && !q('#back')");
        await Eval("hit('[data-view=all]')");
        await Eval("hit('#startImport')");
        await Wait("q('#recursive')?.checked && q('#modal').textContent.includes('富士 RAF') && document.activeElement.id==='cancel'");
        await Eval("hit('#accept')");
        await Wait("q('#amount').innerText.includes('120') && q('#stop').hidden && q('.tile img')?.naturalWidth>0");
        await Wait("q('#name').textContent==='DSC_8426.JPG' && q('.tile.selected')!==null");
        await Wait("document.querySelectorAll('.tile').length < 60 && document.querySelectorAll('.tile').length > 2");
        await Eval("key('ArrowRight');key('ArrowRight')");
        await Wait("q('#name').textContent==='DSC_8420.RAF' && q('.tile.selected img').naturalHeight===512");
        await Eval("""
            window.zoomGrid=value=>{
              const slider=q('#size');
              slider.value=value;
              slider.dispatchEvent(new Event('input',{bubbles:true}));
            };
            zoomGrid(100);
            window.previousMax=q('.tile.current').offsetWidth;
            zoomGrid(150);
            """);
        await Wait("q('.tile.current').offsetWidth>=window.previousMax && q('#size').getAttribute('aria-valuetext')==='每行 2 张' && " +
                   "Array.from(document.querySelectorAll('.tile')).filter(t=>t.offsetTop===q('.tile.current').offsetTop).length===2 && " +
                   "q('#name').textContent==='DSC_8420.RAF' && q('.tile.current img').naturalHeight===1200 && q('#size').style.getPropertyValue('--fill')==='100%'");
        await Eval("key('ArrowRight')");
        await Wait("q('#name').textContent==='DSC_8417.JPG' && q('.tile.current img').naturalWidth>512 && " +
                   "q('.tile.current').getBoundingClientRect().top<q('#gridView').getBoundingClientRect().bottom && " +
                   "q('.tile.current').getBoundingClientRect().bottom>q('#gridView').getBoundingClientRect().top");
        await Eval("key('ArrowLeft');zoomGrid(43)");
        await Wait("q('#name').textContent==='DSC_8420.RAF' && q('.tile.current img').naturalHeight===512");
        await Eval("key(' ');hit('#infoButton')");
        await Wait("q('#large').naturalWidth===800 && q('#large').naturalHeight===1200 && " +
                   "q('#infoPanel').textContent.includes('内嵌预览') && q('#infoPanel').textContent.includes('X-T5')");
        await Eval("hit('#infoButton');key('Escape');key('ArrowLeft');key('ArrowLeft')");
        await Wait("q('#name').textContent==='DSC_8426.JPG' && !q('#gridView').hidden");
        await Eval("""
            window.selectRating=value=>{
              const select=q('#ratingFilter');select.value=value;
              select.dispatchEvent(new Event('change',{bubbles:true}));
            };
            window.pickTile=(n,mod={})=>Array.from(document.querySelectorAll('.tile'))
              .sort((a,b)=>a.offsetTop-b.offsetTop||a.offsetLeft-b.offsetLeft)[n]
              .dispatchEvent(new MouseEvent('click',{bubbles:true,...mod}));
            key('3');key('ArrowRight');key('5');pickTile(0);pickTile(2,{ctrlKey:true});
            """);
        await Wait("q('#selectionCount')?.textContent==='已选 2 张' && document.querySelectorAll('.tile.selected').length===2 && !q('#rating .lit')");
        await Eval("hit('[data-rate=\"4\"]')");
        await Wait("document.querySelectorAll('.tile[data-stars=\"4\"]').length===2 && q('#advance').hidden");
        await Refresh();
        if (await Eval("return CSS.supports('appearance:base-select')") == "true")
        {
            // Use actual pointer input inside the off-screen WebView so its popup and
            // focus behavior are exercised without moving the user's mouse.
            async Task Click(string selector)
            {
                var point = JsonSerializer.Deserialize<double[]>(await Eval(
                    $"const r=q('{selector}').getBoundingClientRect();return [r.left+r.width/2,r.top+r.height/2]"))!;
                foreach (var type in new[] { "mousePressed", "mouseReleased" })
                    await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(
                        new { type, x = point[0], y = point[1], button = "left", clickCount = 1 }));
            }
            await Click("#ratingFilter");
            await Wait("q('#ratingFilter:open') && q('#ratingFilter option').offsetWidth >= 160 && " +
                       "getComputedStyle(q('#ratingFilter')).outlineStyle==='none'");
            await Shot("rating-menu");
            await Click("#ratingFilter option[value=only4]");
            await Wait("!q('#ratingFilter:open') && !document.activeElement.closest('select')");
        }
        else await Eval("selectRating('only4')");
        await Wait("q('#amount').textContent==='2 张' && !q('.tile[data-stars=\"5\"]')");
        await Eval("selectRating('below4')");
        await Wait("q('#ratingFilter').value==='below4' && q('#clearFilter') && !q('#empty').hidden");
        await Eval("selectRating('below5');key(' ')");
        await Wait("!q('#bigView').hidden && q('#amount').textContent==='2 张' && " +
                   "document.querySelectorAll('#strip button[data-stars=\"4\"]').length===2");
        await Eval("selectRating('4')");
        await Wait("!q('#bigView').hidden && q('#ratingFilter').offsetWidth>0 && q('#amount').textContent==='3 张'");
        await Eval("key('a',true);key('Delete')");
        await Wait("q('[data-view=trash] .qty').textContent==='3' && q('#clearFilter') && !q('#empty').hidden");
        await Eval("key('z',true)");
        await Wait("q('#selectionCount').textContent==='已选 3 张' && q('#ratingFilter').value==='4' && !q('#bigView').hidden");
        await Eval("key('Escape');key('Escape');key('z',true)");
        await Wait("q('#amount').textContent==='120 张' && q('.tile[data-stars=\"3\"]') && q('.tile[data-stars=\"5\"]') && !q('.tile[data-stars=\"4\"]')");
        await Eval("key('z',true);key('z',true);pickTile(0);pickTile(3,{shiftKey:true})");
        await Wait("document.querySelectorAll('.tile.selected').length===4 && q('#left').textContent==='未评 120'");
        await Eval("key('a',true);key('2')");
        await Wait("q('#selectionCount').textContent==='已选 120 张' && q('#left').textContent==='未评 0'");
        await Refresh();
        await Eval("selectRating('only2')");
        await Wait("q('#amount').textContent==='120 张'");
        await Eval("key('z',true);key('Escape');pickTile(0)");
        await Refresh();
        await Wait("q('#left').textContent==='未评 120' && q('#name').textContent==='DSC_8426.JPG' && !q('#modal').open");
        var unavailable = Path.Combine(photos, "DSC_8426.JPG");
        File.Move(unavailable, unavailable + ".aside");
        try
        {
            await Eval("pickTile(1,{ctrlKey:true});key('4')");
            await Wait("q('#modal').open && q('#modal').textContent.includes('这批更改均未保存') && q('#left').textContent==='未评 120'");
        }
        finally { File.Move(unavailable + ".aside", unavailable); }
        await Eval("hit('#accept');pickTile(0)");
        // Undo unmark fails while disconnected, but undo mark succeeds. A later
        // Ctrl-Z must not replay the failed re-mark after the photo returns.
        await Eval("""
            window.undoResults=0;
            chrome.webview.addEventListener('message',function count(e){
              if(e.data.type==='editResult' && ++window.undoResults===4)
                chrome.webview.removeEventListener('message',count);
            });
            key('Delete');hit('[data-view=trash]');hit('#mark');hit('[data-view=all]');
            """);
        await Wait("window.undoResults===2 && q('[data-view=trash] .qty').textContent==='0'");
        File.Move(unavailable, unavailable + ".aside");
        try
        {
            await Eval("key('z',true);key('z',true)");
            await Wait("window.undoResults===4 && q('#modal').open");
        }
        finally { File.Move(unavailable + ".aside", unavailable); }
        await Eval("hit('#accept');key('z',true)");
        if (await Text("q('[data-view=trash] .qty').textContent") != "0")
            throw new Exception("A stale failed undo marked a reconnected photo");
        await Refresh();
        await Wait("q('[data-view=trash] .qty').textContent==='0' && q('#name').textContent==='DSC_8426.JPG'");

        // Both read-only refresh paths must preserve a committed edit.
        await Eval("key('4')");
        await Refresh();
        if (await Eval("key('z',true);return !q('#rating .lit')") != "true")
            throw new Exception("F5 lost a rating undo");
        await Eval("key('5');hit('[data-view=bin]')");
        await Wait("document.body.dataset.busy==='false' && q('#empty strong').textContent==='回收站是空的'");
        await Eval("hit('[data-view=all]');key('z',true)");
        await Wait("!q('#rating .lit') && q('#toast').textContent.includes('已撤销')");

        // Mark both before moving the copies. Undo and the restore button
        // can each clear a mark offline, but cannot rate or re-mark them.
        var other = Path.Combine(photos, "DSC_8423.JPG");
        await Eval("key('Delete');key('Delete');hit('[data-view=trash]')");
        await Refresh();
        File.Move(unavailable, unavailable + ".aside");
        File.Move(other, other + ".aside");
        try
        {
            await Refresh();
            await Wait("document.querySelectorAll('.tile .state').length===2 && !q('#mark').disabled");
            await Eval("key('z',true)");
            await Wait("q('[data-view=trash] .qty').textContent==='1' && q('#name').textContent==='DSC_8423.JPG' && " +
                       "q('#mark').disabled && !q('#rating button:enabled')");
            await Eval("hit('[data-view=trash]');hit('#mark')");
            await Refresh();
            await Wait("q('[data-view=trash] .qty').textContent==='0' && !q('#modal').open");
            await Eval("hit('.manage');hit('#accept')");
            await Wait("!q('#folderList .dir') && q('#startImport')");
            await Eval("key('z',true)");
            await Wait("q('#toast').textContent==='没有可撤销的操作'");
        }
        finally
        {
            File.Move(unavailable + ".aside", unavailable);
            File.Move(other + ".aside", other);
        }
        await Eval("hit('#startImport')");
        await Wait("q('#modal').open && q('#recursive')?.checked");
        await Eval("hit('#accept')");
        await Wait("document.body.dataset.busy==='false' && q('#amount').textContent==='120 张' && !q('.tile .state')");
        await Eval("hit('[data-view=all]')");

        // A replaced file must neither receive an undo nor block an older
        // edit on a different, unchanged photo.
        await Eval("key('5');key('ArrowRight');key('4')");
        await Refresh();
        var beforeSwap = Path.Combine(Path.GetDirectoryName(photos)!, "before-swap.jpg");
        File.Move(other, beforeSwap);
        File.Copy(beforeSwap, other);
        await Refresh();
        await Eval("key('z',true)");
        await Wait("q('#name').textContent==='DSC_8426.JPG' && !q('#rating .lit') && q('#left').textContent==='未评 120'");

        // Force the same image error callback in each virtualized view.
        // F5 should retry just the failed nodes despite unchanged stamps.
        await Eval("""
            window.gridOk=q('.tile:not(.selected)');
            q('.tile.selected img').dispatchEvent(new Event('error'));
            key(' ');
            """);
        await Wait("q('#strip .selected img')?.naturalWidth>0");
        await Eval("""
            window.filmOk=q('#strip button:not(.selected)');
            q('#strip .selected img').dispatchEvent(new Event('error'));
            """);
        await Wait("!q('.tile.selected img[src]') && !q('#strip .selected img[src]')");
        await Refresh();
        await Wait("q('#strip .selected img')?.naturalWidth>0 && window.filmOk.isConnected");
        await Eval("key('Escape')");
        await Wait("q('.tile.selected img')?.naturalWidth>0 && q('.tile.selected .missing').hidden && window.gridOk.isConnected");

        // One rejected edit must not overwrite later optimistic edits or erase their undo entries.
        File.Move(unavailable, unavailable + ".aside");
        try
        {
            await Eval("""
                key('5');key('ArrowRight');
                window.laterRated=q('#name').textContent;key('3');key('ArrowRight');
                window.laterMarked=q('#name').textContent;key('Delete');
                """);
            await Wait("q('#modal').open && q('#dialogTitle').textContent==='操作未完成'");
        }
        finally { File.Move(unavailable + ".aside", unavailable); }
        await Wait("q('[data-view=trash] .qty').textContent==='1' && q('.tile[data-stars=\"3\"]') && !q('.tile[data-stars=\"5\"]')");
        await Eval("hit('#accept');key('z',true)");
        await Wait("q('#name').textContent===window.laterMarked && q('[data-view=trash] .qty').textContent==='0'");
        await Eval("key('z',true)");
        await Wait("q('#name').textContent===window.laterRated && !q('#rating .lit')");
        await Refresh();
        await Wait("q('#left').textContent==='未评 120' && q('[data-view=trash] .qty').textContent==='0'");
        await Eval("hit('[data-view=all]')");
        await Eval("hit('#hideScan');key('4');key('ArrowRight');key('5');key('ArrowRight');key('2');key('ArrowRight');key('4')");
        await Wait("document.querySelectorAll('#rating .lit').length===4 && q('#left').innerText.includes('116')");
        await Wait("Array.from(document.querySelectorAll('.tile img')).every(im=>im.naturalWidth>0) && q('#small').currentSrc===q('.tile.selected img').currentSrc");
        await Shot("grid");
        await Eval("key(' ');key('ArrowRight');key('ArrowLeft')");
        await Wait("q('#large').src.includes('/large/') && q('#large').naturalWidth>0");
        await Wait("Array.from(document.querySelectorAll('#strip img')).every(im=>im.naturalWidth>0) && q('#large').src.endsWith(q('#strip .selected img').src.split('/').at(-1))");
        await Shot("big");
        await Eval("key('i')");
        await Wait("q('#infoPanel').innerText.includes(q('#name').innerText)");
        await Eval("key('Escape');key('Escape');hit('#advance');hit('[data-view=none]');key('3')");
        await Wait("q('#amount').innerText.includes('115')");
        await Eval("key('z',true)");
        await Wait("q('#amount').innerText.includes('116')");
        await Eval("hit('[data-view=all]');q('#gridView').scrollTop=1e6");
        await Wait("Array.from(document.querySelectorAll('.caption')).some(n=>n.innerText.includes('8069'))");
        await Eval("hit('.tile');key('Delete');hit('[data-view=trash]');hit('#review')");
        await Wait("document.activeElement.id==='cancel' && q('.reviewItem b') && q('#dialogTitle').textContent.includes('移入回收站')");
        await Shot("review");
        await Eval("hit('#cancel');hit('#mark')");
        await Wait("!q('#empty').hidden");
        await Eval("hit('#back');key('Delete')");
        await Wait("q('#amount').innerText.includes('119')");
        await Eval("hit('[data-view=trash]');hit('#review')");
        var path = await Text("q('.reviewItem small').textContent");
        if (!Path.GetFullPath(path).StartsWith(photos + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new Exception("Expected private test copy");
        // Replace the item after the dialog has captured its snapshot. Even a new
        // photo with identical bytes at that path must not inherit the approval.
        File.Move(path, path + ".old");
        File.Copy(path + ".old", path);
        await Eval("hit('#accept')");
        await Wait("q('#modal').open && q('.issueList') && !q('#layout').inert && document.body.dataset.busy==='false'");
        if (!File.Exists(path)) throw new Exception("Replacement file is missing");
        File.Delete(path + ".old");
        await Eval("hit('#accept');hit('#back');hit('#demo')");
        await Wait("q('#stop').hidden && q('#amount').innerText.includes('120') && !q('.tile .missing:not([hidden])')");
        await Eval("key('Delete')");
        await Wait("q('#amount').innerText.includes('119')");

        // 1. Move one photo into the software recycle bin and restore it.
        await Eval("hit('[data-view=trash]');hit('#review')");
        await Wait("document.activeElement.id==='cancel' && q('.reviewItem b')");
        var first = await Text("q('.reviewItem small').textContent");
        await Eval("hit('#accept')");
        await Wait("document.body.dataset.busy==='false' && q('#undo') && q('#toast').innerText.includes('已移入回收站')");
        ExpectMoved(first, "moved photo is not in the recycle bin");
        await Eval("hit('[data-view=bin]')");
        await Wait("q('[data-view=bin]')");
        await Wait("document.body.dataset.busy==='false' && q('#title').textContent==='回收站' && q('#amount').innerText.includes('1') && q('.tile img')?.naturalWidth>0");
        await Shot("bin");
        var lit = await Eval("return document.querySelectorAll('#rating .lit').length");
        await Eval("key('3');key('0');key('Delete')");
        await Wait("document.querySelectorAll('#rating .lit').length==="+lit+" && document.querySelectorAll('#rating button:disabled').length===5 && q('#advance').hidden && q('[data-view=trash] .qty').textContent==='0'");
        await Eval("hit('#mark')");
        await Wait("document.body.dataset.busy==='false' && q('[data-view=bin] .qty').textContent==='0' && q('#empty strong').textContent==='回收站是空的' && q('#toast').innerText.includes('已恢复')");
        ExpectAt(first, "restored photo is not back at its original path");

        // 2. Verify both files before and after undoing the batch.
        var secondName = await MarkOne();
        var thirdName = await MarkOne();
        await Eval("hit('[data-view=trash]');hit('#review')");
        await Wait("document.activeElement.id==='cancel' && document.querySelectorAll('.reviewItem').length===2");
        var batch = JsonSerializer.Deserialize<string[]>(await Eval("return Array.from(document.querySelectorAll('.reviewItem small')).map(n=>n.textContent)"))!;
        if (secondName == thirdName || !batch.Any(x => Path.GetFileName(x) == secondName) || !batch.Any(x => Path.GetFileName(x) == thirdName))
            throw new Exception("Unexpected review items");
        await Eval("hit('#accept')");
        await Wait("document.body.dataset.busy==='false' && q('#undo') && q('#toast').innerText.includes('已移入回收站 2 张')");
        foreach (var item in batch) ExpectMoved(item, "moved photo is not in the recycle bin");
        await Eval("hit('#undo')");
        await Wait("document.body.dataset.busy==='false' && q('#toast').innerText.includes('已撤销 2 张') && q('[data-view=bin] .qty').textContent==='0'");
        foreach (var item in batch) ExpectAt(item, "undone photo is not back at its original path");
        await Eval("key('z',true)");
        await Wait("q('#toast').textContent==='没有可撤销的操作' && q('[data-view=trash] .qty').textContent==='0'");

        // Three pending photos, but only the two explicitly reviewed may move.
        await Eval("hit('[data-view=all]');pickTile(0);pickTile(2,{shiftKey:true});key('Delete');hit('[data-view=trash]')");
        await Wait("q('#amount').textContent==='3 张' && document.querySelectorAll('.tile').length===3");
        await Eval("pickTile(0);pickTile(2,{ctrlKey:true});hit('#review')");
        await Wait("document.activeElement.id==='cancel' && document.querySelectorAll('.reviewItem').length===2");
        var subset = JsonSerializer.Deserialize<string[]>(await Eval("return Array.from(document.querySelectorAll('.reviewItem small'),n=>n.textContent)"))!;
        var untouched = await Text("q('.tile:not(.selected)').title");
        await Eval("hit('#accept')");
        await Wait("document.body.dataset.busy==='false' && q('#undo') && q('[data-view=trash] .qty').textContent==='1' && q('[data-view=bin] .qty').textContent==='2'");
        foreach (var item in subset) ExpectMoved(item, "selected pending photo was not moved");
        ExpectAt(untouched, "unselected pending photo moved");
        await Eval("hit('#undo')");
        await Wait("document.body.dataset.busy==='false' && q('[data-view=bin] .qty').textContent==='0'");
        foreach (var item in subset) ExpectAt(item, "selected pending photo was not restored");
        await Eval("hit('#mark')");
        await Wait("q('[data-view=trash] .qty').textContent==='0'");

        // 3. Purge one photo. Cancel, Esc and a view switch must never delete.
        await MarkOne();
        await Eval("hit('[data-view=trash]');hit('#review')");
        await Wait("document.activeElement.id==='cancel' && q('.reviewItem b')");
        var third = await Text("q('.reviewItem small').textContent");
        await Eval("hit('#accept')");
        await Wait("document.body.dataset.busy==='false' && q('#toast').innerText.includes('已移入回收站')");
        await Eval("hit('[data-view=bin]')");
        await Wait("document.body.dataset.busy==='false' && q('#amount').innerText.includes('1')");
        await Eval("hit('#purge')");
        await Wait("q('#modal').open && document.activeElement.id==='cancel' && q('.reviewItem b') && q('#modal').innerText.includes('永久删除，不进入 Windows 回收站，无法恢复')");
        await Shot("purge");
        await Eval("key('Escape')");
        await Wait("!q('#modal').open && q('[data-view=bin] .qty').textContent==='1'");
        await Eval("hit('#purge');hit('[data-view=all]')");
        await Wait("q('#modal').open && q('#title').textContent==='回收站' && q('[data-view=bin] .qty').textContent==='1'");
        await Eval("hit('#cancel')");
        await Wait("!q('#modal').open && q('[data-view=bin] .qty').textContent==='1' && q('#amount').innerText.includes('1')");
        ExpectMoved(third, "cancelled purge removed the photo");
        await Eval("hit('#purge')");
        await Wait("document.activeElement.id==='cancel'");
        await Eval("hit('#accept')");
        await Wait("document.body.dataset.busy==='false' && q('[data-view=bin] .qty').textContent==='0' && q('#empty strong').textContent==='回收站是空的'");
        ExpectGone(third, "purged photo still exists");

        // 4. A failing item keeps its mark and its file; the rest of the batch moves.
        await MarkOne();
        await MarkOne();
        await Eval("hit('[data-view=trash]');hit('#review')");
        await Wait("document.activeElement.id==='cancel' && document.querySelectorAll('.reviewItem').length===2");
        var pair = JsonSerializer.Deserialize<string[]>(await Eval("return Array.from(document.querySelectorAll('.reviewItem small')).map(n=>n.textContent)"))!;
        File.SetAttributes(pair[1], FileAttributes.ReadOnly);
        await Eval("hit('#accept')");
        await Wait("document.body.dataset.busy==='false' && q('#modal').open && q('.issueList')");
        ExpectAt(pair[1], "failed item lost its original file");
        ExpectMoved(pair[0], "successful item stayed at its original path");
        await Eval("hit('#accept')");
        File.SetAttributes(pair[1], FileAttributes.Normal);
        await Wait("q('[data-view=trash] .qty').textContent==='1' && q('[data-view=bin] .qty').textContent==='1'");
        await Eval("hit('#mark')");
        await Wait("q('[data-view=trash] .qty').textContent==='0'");
        await Eval("hit('[data-view=bin]')");
        await Wait("document.body.dataset.busy==='false' && q('#amount').innerText.includes('1')");
        await Eval("hit('#mark')");
        await Wait("document.body.dataset.busy==='false' && q('[data-view=bin] .qty').textContent==='0' && q('#toast').innerText.includes('已恢复')");
        ExpectAt(pair[0], "restored photo is not back at its original path");

        // 5. Empty the recycle bin, first cancelling the confirmation.
        await MarkOne();
        await MarkOne();
        await Eval("hit('[data-view=trash]');hit('#review')");
        await Wait("document.activeElement.id==='cancel' && document.querySelectorAll('.reviewItem').length===2");
        await Eval("hit('#accept')");
        await Wait("document.body.dataset.busy==='false' && q('#toast').innerText.includes('已移入回收站 2 张')");
        await Eval("hit('[data-view=bin]')");
        await Wait("document.body.dataset.busy==='false' && q('#amount').innerText.includes('2')");
        await Eval("hit('#review')");
        await Wait("q('#modal').open && document.activeElement.id==='cancel' && document.querySelectorAll('.reviewItem').length===2 && q('#modal').innerText.includes('永久删除，不进入 Windows 回收站，无法恢复')");
        await Shot("empty-bin");
        var returning = await Text("q('.reviewItem small').textContent");
        await Eval("hit('#cancel')");
        await Wait("!q('#modal').open && q('[data-view=bin] .qty').textContent==='2'");
        File.Move(returning, returning + ".aside");
        await Refresh();
        await Eval("hit('#review')");
        await Wait("document.activeElement.id==='cancel' && q('#modal').innerText.includes('文件缺失') && q('#modal').innerText.includes('其中 1 个文件')");
        File.Move(returning + ".aside", returning);
        await Eval("hit('#accept')");
        await Wait("q('#modal').open && q('#dialogTitle').textContent==='已彻底删除 1 张，跳过 1 项' && q('[data-view=bin] .qty').textContent==='1'");
        ExpectAt(returning, "empty deleted a file that returned after review");
        await Eval("hit('#accept')");
        await Refresh();
        await Eval("hit('#review')");
        await Wait("document.activeElement.id==='cancel'");
        await Eval("hit('#accept')");
        await Wait("document.body.dataset.busy==='false' && q('[data-view=bin] .qty').textContent==='0' && q('#empty strong').textContent==='回收站是空的'");

        // 6. A file that left the recycle bin by hand only allows removing its record.
        await MarkOne();
        await Eval("hit('[data-view=trash]');hit('#review')");
        await Wait("document.activeElement.id==='cancel' && q('.reviewItem b')");
        var lost = await Text("q('.reviewItem small').textContent");
        await Eval("hit('#accept')");
        await Wait("document.body.dataset.busy==='false' && q('#toast').innerText.includes('已移入回收站')");
        var stored = Directory.GetFiles(photos, Path.GetFileName(lost), SearchOption.AllDirectories).Single();
        File.Move(stored, Path.Combine(Path.GetDirectoryName(photos)!, "moved-away.jpg"));
        await Eval("hit('[data-view=bin]')");
        await Wait("document.body.dataset.busy==='false' && q('#amount').innerText.includes('1') && !q('#forget').hidden && q('#mark').disabled && q('#purge').disabled && q('.tile .state')?.textContent==='文件缺失'");
        await Shot("missing");
        var width = window.Width;
        window.Width = 560;
        await Wait("innerWidth<=610 && q('#purge span').getBoundingClientRect().width>0 && q('#purge').innerText.trim()==='彻底删除…' && " +
                   "q('#forget span').getBoundingClientRect().width>0 && q('#forget').innerText.trim()==='移除记录' && " +
                   "q('#purge').getBoundingClientRect().left>=0 && q('#forget').getBoundingClientRect().right<=innerWidth");
        await Shot("narrow");
        window.Width = width;
        await Wait("innerWidth>610");
        await Eval("hit('#forget')");
        await Wait("q('#modal').open && document.activeElement.id==='cancel'");
        await Eval("hit('#accept')");
        await Wait("document.body.dataset.busy==='false' && q('[data-view=bin] .qty').textContent==='0'");
        ExpectGone(lost, "removed record left its file behind");

        // 7. Check the lock synchronously, before WebView2 delivers the library reply.
        var keptName = await MarkOne();
        await Eval("hit('[data-view=trash]');hit('#review')");
        await Wait("document.activeElement.id==='cancel' && q('.reviewItem b')");
        var kept = await Text("q('.reviewItem small').textContent");
        if (Path.GetFileName(kept) != keptName) throw new Exception("Unexpected review item");
        await Eval("hit('#accept')");
        await Wait("document.body.dataset.busy==='false' && q('#toast').innerText.includes('已移入回收站')");
        ExpectMoved(kept, "moved photo is not in the recycle bin");
        var guarded = await Eval("""
            hit('[data-view=bin]');
            hit('.manage');
            key('i', true);
            return document.body.dataset.busy==='true' && !q('#modal').open && q('#import').disabled &&
                   q('#demo').disabled && q('#review').disabled && q('#mark').disabled && q('#purge').disabled;
            """);
        if (guarded != "true") throw new Exception("Bin verification left a write path open");
        await Wait("document.body.dataset.busy==='false' && !q('#modal').open && q('#title').textContent==='回收站' && !q('#purge').disabled");
        await Eval("hit('#demo')");
        await Wait("document.body.dataset.busy==='false' && q('#stop').hidden && q('#progress').textContent.includes('收录 115 张')");

        // 8. Reject a stale ticket, then use the unlocked footer to restore the real copy.
        Post("library", new {
            folders = new[] { new { path = photos, recursive = true } },
            photos = new[] { Row("ghost", Path.Combine(photos, "ghost.jpg"), trashed: true) } });
        await Wait("!q('#purge').hidden && !q('#purge').disabled && q('#name').textContent==='ghost.jpg'");
        await Eval("hit('#purge')");
        await Wait("q('#modal').open && document.activeElement.id==='cancel' && q('#dialogTitle').textContent.includes('彻底删除')");
        await Eval("hit('#accept')");
        await Wait("q('#modal').open && q('#dialogTitle').textContent==='操作未完成' && !q('#layout').inert && document.body.dataset.busy==='false'");
        await Wait("!q('#purge').disabled && !q('#mark').disabled && q('[data-view=bin] .qty').textContent==='1' && q('#name').textContent!=='ghost.jpg'");
        await Eval("hit('#accept');hit('#mark')");
        await Wait("document.body.dataset.busy==='false' && q('[data-view=bin] .qty').textContent==='0' && q('#empty strong').textContent==='回收站是空的'");
        ExpectAt(kept, "restored photo is not back at its original path");

        // 9. Act on the actual scan notification even if the entire scan fits between polls.
        await Eval("""
            hit('[data-view=all]');
            if(q('#advance').getAttribute('aria-checked')==='true')hit('#advance');
            for(let i=0;i<12;i++)key('ArrowRight');
            chrome.webview.addEventListener('message',function onScan(e){
              if(e.data.type!=='scanning')return;
              chrome.webview.removeEventListener('message',onScan);
              const stars=()=>document.querySelectorAll('#rating .lit').length;
              const active=!q('#stop').hidden && q('#import').disabled && !q('#mark').disabled;
              hit('#rating [data-rate="5"]');
              const clicked=stars()===5;
              key('z',true);
              const undone=stars()===0;
              key('3');
              window.scanEdited=active && clicked && undone && stars()===3;
            });
            """);
        await Wait("!q('#rating .lit') && q('#advance').getAttribute('aria-checked')==='false'");
        var ratedName = await Text("q('#name').textContent");
        if (await Eval("""
            key('F5');
            key('4');
            key('Delete');
            return document.body.dataset.busy==='true' && q('#import').disabled &&
                   q('#mark').disabled && !q('#rating button:enabled') && !q('#rating .lit') &&
                   q('[data-view=trash] .qty').textContent==='0';
            """) != "true") throw new Exception("F5 left a write path open while checking the bin");
        await Wait("window.scanEdited && document.body.dataset.busy==='false' && q('#stop').hidden && q('#progress').textContent.includes('收录 116 张')");

        // 10. Make a new large preview fail, then recover the same file and version with F5.
        var pathToRead = Directory.GetFiles(photos, ratedName, SearchOption.AllDirectories).Single();
        var aside = Path.Combine(Path.GetDirectoryName(photos)!, "aside.jpg");
        var version = await Text("q('.tile.selected img').src.split('/').at(-1)");
        File.Move(pathToRead, aside);
        await Eval("key(' ')");
        await Wait("!q('#largeError').hidden && q('#largeError').textContent.includes('无法加载照片')");
        File.Move(aside, pathToRead);
        await Refresh();
        await Wait("q('#largeError').hidden && q('#large').src.includes('/large/') && q('#large').naturalWidth>0");
        if (await Text("q('#large').src.split('/').at(-1)") != version) throw new Exception("Preview version changed during recovery");
        await Eval("key('Escape')");
        ExpectAt(pathToRead, "preview recovery changed the sample");

        // 11. Synthetic UNC display and an offline-to-online batch. Count actual WebView
        // requests without changing the page's image loader or contacting a share.
        var unc = @"\\synthetic.invalid\demo\a&b<img>";
        object Offline(bool offline) => Row("ghost-offline", Path.Combine(unc, "offline.jpg"), offline: offline);
        int requests = 0;
        core.WebResourceRequested += (_, e) =>
        {
            if (e.Request.Uri.EndsWith("/large/ghost-offline/v1", StringComparison.Ordinal)) requests++;
        };
        Post("library", new { folders = new[] { new { path = unc, recursive = true } }, photos = new[] { Offline(true) } });
        await Wait("q('#folderList .nas')?.textContent==='NAS' && q('#folderList .nas').closest('button').title.includes('a&b<img>') && !q('#folderList img')");
        await Wait("q('.tile .state')?.textContent==='文件离线' && document.querySelectorAll('#rating button:disabled').length===5 && q('#mark').disabled");
        await Wait("q('.tile .missing') && !q('.tile .missing').hidden && q('.tile .missing').textContent==='无法读取，请刷新'");
        await Eval("key(' ')");
        await Wait("!q('#largeError').hidden && q('#largeError').textContent.includes('文件离线')");
        Post("batch", new { photos = new[] { Offline(true) } });
        Post("batch", new { photos = new[] { Offline(false) } });
        await Wait("!q('#largeError').hidden && q('#largeError').textContent.includes('无法加载照片')");
        if (requests != 2) throw new Exception($"Expected one offline attempt and one retry after reconnect, saw {requests}");
        await Eval("key('Escape')");

        // 12. Newly discovered rows stay after the selected row until explicit sorting.
        Post("scanning", new { folders = new[] { new { path = unc, recursive = true } }, path = unc, imported = false });
        await Wait("!q('#stop').hidden && q('.tile.selected')");
        await Eval("hit('.tile.selected')");
        Post("batch", new { photos = new[] { Row("a-earlier", Path.Combine(unc, "earlier.jpg")) } });
        await Wait("!q('#resort').hidden && q('.tile.selected').offsetLeft===0 && q('#name').textContent==='offline.jpg'");
        Post("done", new { issues = Array.Empty<string>(), skipped = 0, unsupported = 0 });
        await Wait("q('#stop').hidden && !q('#resort').hidden");
        await Eval("hit('#resort')");
        await Wait("q('#resort').hidden && q('.tile.selected').offsetLeft>0 && q('#name').textContent==='offline.jpg'");
        Post("binResult", new { action = "recycle", count = 2, token = "example", issues = Array.Empty<object>(),
            warnings = new[] { new { path = unc, reason = "回收清单写入失败" } } });
        await Wait("q('#modal').open && q('#dialogTitle').textContent==='已移入回收站 2 张，警告 1 项' && q('.issueList').textContent.includes('回收清单写入失败')");
        await Eval("hit('#accept')");
        await Wait("!q('#toast').hidden && q('#undo') && q('#toast').textContent.includes('已移入回收站 2 张')");
        await Refresh();
        await Wait("q('#amount').textContent==='116 张' && Array.from(document.querySelectorAll('.tile img')).every(im=>im.naturalWidth>0)");

        // 13. Close as soon as the native handler has accepted the last key.
        var lastName = await Text("q('#name').textContent");
        if (lastName == ratedName)
        {
            await Eval("key('ArrowRight')");
            lastName = await Text("q('#name').textContent");
        }
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        core.WebMessageReceived += (_, e) =>
        {
            var message = JsonSerializer.Deserialize<JsonElement>(e.WebMessageAsJson);
            if (message.TryGetProperty("stars", out var value) && value.GetInt32() == 2) accepted.TrySetResult();
        };
        await Eval("key('1');key('5');key('2')");
        await accepted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        return (ratedName, lastName);
    }
}
