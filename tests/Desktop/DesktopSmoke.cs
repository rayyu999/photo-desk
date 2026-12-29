using System.Diagnostics;
using System.IO;
using System.Net.Http;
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
                else if (i < 2) File.WriteAllBytes(dest, LocationTests.Tagged(File.ReadAllBytes(files[i])));
                else File.Copy(files[i%files.Length],dest);
                File.SetLastWriteTime(dest, new DateTime(2026,10,16,18,54,0).AddMinutes(-i));
                hashes[Path.GetFileName(dest)] = Hash(dest);
            }
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            // Keep the regression window off screen so it never steals focus from the user.
            var direct = Directory.CreateDirectory(Path.Combine(testDir,"临时选图")).FullName;
            var output = Directory.CreateDirectory(Path.Combine(testDir,"output")).FullName;
            var external = new[]{ Path.Combine(direct,"海岸 & 山野.jpg"), Path.Combine(direct,"DSC_8426.JPG") };
            File.Copy(files[8], external[0]); File.Copy(files[5], external[1]);
            int folderChoices = 0;
            var pinned = Directory.CreateDirectory(Path.Combine(testDir,"默认 & 输出")).FullName;
            var once = Directory.CreateDirectory(Path.Combine(testDir,"只用一次")).FullName;
            var framePickers = new FramePickers(home, () => external, () => ++folderChoices switch
            {
                1 or 5 => null, 2 or 6 => output, 3 => pinned, 4 => once,
                _ => throw new Exception("Unexpected folder picker")
            });
            var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new UpdateTests.Stub(_ => response.Task);
            using var http = new HttpClient(handler);
            var opened = new List<string>();
            var updates = new Updates(http, opened.Add);
            var editorDir = Directory.CreateDirectory(Path.Combine(testDir, "editors")).FullName;
            var fakeLr = Path.Combine(editorDir, "Lightroom.exe");
            var fakeXt = Path.Combine(editorDir, "Xingtu.exe");
            File.WriteAllText(fakeLr, "stub");
            File.WriteAllText(fakeXt, "stub");
            var editorLaunches = new List<(string Exe, string[] Files)>();
            var editorHooks = new EditorHooks(
                PickExecutable: () => fakeXt,
                LaunchProcess: (exe, paths) => editorLaunches.Add((exe, [.. paths])),
                Detect: () => [new("detected:lightroom-classic", "Adobe Lightroom Classic", "Lightroom.exe", "detected", fakeLr)]);
            var window = new DeskWindow(home, () => photos, framePickers, updates, editorHooks)
            {
                ShowActivated = false, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -2400, Top = -2000
            };
            async Task CheckUpdates()
            {
                if (handler.Calls != 0) throw new Exception("Unrequested network check");
                await Evaluate(window.Browser, "hit('#checkUpdate');hit('#checkUpdate');key('Escape');hit('#settings')");
                await WaitFor(window.Browser, "q('#settingsDialog').open && q('#checkUpdate').disabled && q('#releaseActions').hidden");
                response.SetException(new HttpRequestException());
                await WaitFor(window.Browser, "q('#updateStatus').textContent.includes('无法连接') && !q('#checkUpdate').disabled && !q('#releaseActions').hidden && !q('#openRelease').hidden");
                if (handler.Calls != 1) throw new Exception("Duplicate update check");
                response = new(TaskCreationOptions.RunContinuationsAsynchronously);
                await Evaluate(window.Browser, "hit('#openRelease');hit('#checkUpdate')");
                response.SetResult(UpdateTests.Redirect(UpdateTests.Releases + "tag/v99.1.2"));
                await WaitFor(window.Browser, "q('#updateStatus').textContent.includes('v99.1.2') && !q('#downloadUpdate').hidden && q('#openRelease').hidden");
                if (opened.Count != 1 || opened[0] != UpdateTests.Releases + "latest")
                    throw new Exception("Offline download fallback");
                await Evaluate(window.Browser, "hit('#later')");
                await WaitFor(window.Browser, "!q('#settingsDialog').open");
                response = new(TaskCreationOptions.RunContinuationsAsynchronously);
                await Evaluate(window.Browser, "hit('#settings');hit('#checkUpdate')");
                response.SetResult(UpdateTests.Redirect(UpdateTests.Releases + "tag/v0.0.1"));
                await WaitFor(window.Browser, "q('#updateStatus').textContent.includes('无需更新') && q('#updateTime').textContent && q('#releaseActions').hidden");
                await Evaluate(window.Browser, "hit('#closeSettings')");
                if (handler.Calls != 3 || opened.Count != 1)
                    throw new Exception("Incorrect browser request");
            }
            window.Loaded += async (_,_) =>
            {
                try
                {
                    await window.Start();
                    var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    window.Browser.Environment.BrowserProcessExited += (_, _) => exited.TrySetResult();
                    var (rated, lastEdit) = await Exercise(window, photos, hashes, CheckUpdates, editorLaunches, fakeLr);
                    if (folderChoices!=6) throw new Exception("Wrong number of native directory prompts");
                    if (Hash(external[0]) != Hash(files[8]) || Hash(external[1]) != Hash(files[5]))
                        throw new Exception("Private frame input changed");
                    var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    window.Closed += (_, _) => closed.TrySetResult();
                    window.Close();
                    await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    Photo cached, thumbOnly;
                    using (var db = new Catalog(home))
                    {
                        if (db.Photos.Count != 116 || db.Photos.Values.Any(p => p.Trashed) ||
                            !db.Photos.Values.Any(p=>p.Stars==4) ||
                            !db.Photos.Values.Any(p => Path.GetFileName(p.Path) == rated && p.Stars == 3) ||
                            !db.Photos.Values.Any(p => Path.GetFileName(p.Path) == lastEdit && p.Stars == 2))
                            throw new Exception("Incorrect persisted state");
                        cached = db.Photos.Values.Single(p => Path.GetFileName(p.Path) == rated);
                        var uncached = db.Photos.Values.Where(p => p.Stars == 0)
                            .OrderByDescending(p => p.Info.Date)
                            .Where(p => !File.Exists(Path.Combine(PreviewCache.DirectoryFor(home), PreviewCache.Name(p,3072))))
                            .ToList();
                        // Prefer a portrait photo so detail upgrade (edge*scale > 512) triggers even on 1024x768 1x DPI CI runners.
                        thumbOnly = uncached.FirstOrDefault(p => p.Info.Height > p.Info.Width) ?? uncached.First();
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
            await WaitFor(core, "document.body.dataset.busy==='false' && !q('#homePage').hidden && q('#layout').hidden && " +
                "!q('#homePage').classList.contains('welcome') && !q('#homeGallery').disabled && " +
                "!q('#homeReel .loaded') && q('#homeReel').style.getPropertyValue('--ink')==='1'");
            await Evaluate(core, "hit('#homeGallery')");
            await WaitFor(core, "q('#homePage').hidden && !q('#layout').hidden && q('.tile .state')?.textContent==='文件离线'");
            await Evaluate(core, "hit('#frameEntry')");
            await WaitFor(core, "q('#frameFolderName').textContent.endsWith('默认 & 输出') && q('#frameFolderMode').textContent==='固定默认'");
            await Evaluate(core, "hit('#frameDestination');hit('#frameLast')");
            await WaitFor(core, "!q('#frameStatus').open && q('#frameFolderName').textContent.endsWith('output')");
            await WaitFor(core, """
                !q('#frameEmpty').hidden && q('#frameExport').disabled &&
                q('#frameDimensions').textContent==='4096 × 4096 px' && q('#frameMarginText').textContent==='8% · 328 px' &&
                q('#frameStroke').hidden && q('#frameFormat [aria-pressed=true]').dataset.value==='png'
                """);
            await Evaluate(core, "hit('#frameBackground [data-value=white]')");
            await WaitFor(core, "!q('#frameStroke').hidden && q('#frameBorderText').textContent==='14 px' && q('#frameBorderAt [aria-pressed=true]').dataset.value==='canvas'");
            await Evaluate(core, "hit('#frameReset');hit('#frameBack')");
            await WaitFor(core, "q('#framePage').hidden && q('#frameMargin').value==='6' && q('#frameBorder').value==='0' && q('#frameFolderName').textContent.endsWith('output')");
            Console.WriteLine("PASS WebView2 restart remembers frame controls without restoring the queue");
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

    static async Task<(string, string)> Exercise(DeskWindow window, string photos, IReadOnlyDictionary<string,string> hashes, Func<Task> checkUpdates, List<(string Exe, string[] Files)> editorLaunches, string fakeLr)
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
        async Task SelectNearEnd(bool pair)
        {
            await Eval("hit('[data-view=all]');q('#gridView').scrollTop=1e6");
            await Wait("Array.from(document.querySelectorAll('.tile')).filter(t=>t.offsetTop>=q('#gridView').scrollTop).length>=2");
            await Eval("""
                const tiles=Array.from(document.querySelectorAll('.tile')).filter(t=>t.offsetTop>=q('#gridView').scrollTop);
                tiles[0].click();
                """ + (pair ? "tiles[1].dispatchEvent(new MouseEvent('click',{ctrlKey:true,bubbles:true}))" : ""));
        }
        async Task<string> RecycleOne()
        {
            await SelectNearEnd(false);
            var path = await Text("q('#name').title");
            await Eval("key('Delete')");
            await Wait("document.body.dataset.busy==='false' && !q('#modal').open && q('#undo') && q('[data-view=bin] .qty').textContent==='1'");
            return path;
        }
        async Task<string[]> ReviewPair()
        {
            await SelectNearEnd(true);
            await Eval("key('Delete')");
            await Wait("q('#modal').open && document.activeElement.id==='cancel' && document.querySelectorAll('.reviewItem').length===2");
            var paths = JsonSerializer.Deserialize<string[]>(await Eval("return Array.from(document.querySelectorAll('.reviewItem small'),n=>n.textContent)"))!;
            if (paths.Distinct().Count() != 2 || paths.Any(path => !Path.GetFullPath(path).StartsWith(photos + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                throw new Exception("Expected two distinct private test copies");
            return paths;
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
            id, path, version = "v1", stars = 0, trashed,
            trashRoot = trashed ? Path.GetDirectoryName(path) : null,
            trashPath = trashed ? path : null,
            trashBatch = trashed ? "synthetic" : null,
            trashAt = trashed ? "2026-12-13T10:00:00+08:00" : null,
            binStatus = trashed ? "ok" : null, offline,
            info = new { width = 1600, height = 1200, orientation = 1, date = "2026.10.16 18:54:00",
                         camera = (string?)null, lens = (string?)null, fromExif = false },
            bytes = 1048576L, file = Path.GetFileName(path), directory = Path.GetDirectoryName(path)
        };

        async Task BackdropClick(string selector)
        {
            await Eval($$"""
                const d=q('{{selector}}');
                d.dispatchEvent(new PointerEvent('pointerdown',{bubbles:true,clientX:4,clientY:4}));
                d.dispatchEvent(new MouseEvent('click',{bubbles:true,clientX:4,clientY:4}));
                """);
        }
        async Task CheckHomeLayout(bool empty)
        {
            var prevW = window.Width;
            var prevH = window.Height;
            try
            {
                foreach (var (w, h) in new[] { (1440d, 930d), (1024d, 700d), (760d, 600d), (560d, 500d) })
                {
                    window.Width = w;
                    window.Height = h;
                    await Wait($"Math.abs(innerWidth-({w}-16))<=32 || innerWidth<={w}");
                    await Task.Delay(120);
                    var ok = await Eval("""
                        const home=q('#homePage'),reel=q('#homeReel');
                        const noOverflow=home.scrollWidth<=home.clientWidth;
                        const buttons=[...home.querySelectorAll('button')].filter(b=>b.offsetParent!==null);
                        const fits=buttons.every(b=>b.getBoundingClientRect().bottom<=innerHeight+1 && b.getBoundingClientRect().right<=innerWidth+1);
                        const mono=[...new Set([...home.querySelectorAll('*')].flatMap(el=>{
                          const st=getComputedStyle(el);
                          return ['color','backgroundColor','borderTopColor','outlineColor','boxShadow','fill','stroke'].flatMap(f=>st[f].match(/rgba?\([^)]+\)/g)||[]);
                        }))].filter(str=>{const [r,g,b]=str.match(/\d+/g);return r!==g||g!==b});
                        const scenes=[...reel.querySelectorAll('svg')].filter(s=>s.getClientRects().length);
                        const artOk=scenes.length===1;
                        return noOverflow && fits && mono.length===0 && artOk;
                        """);
                    if (ok != "true") throw new Exception($"Desktop home layout check failed at {w}x{h} (empty={empty})");
                }
            }
            finally
            {
                window.Width = prevW;
                window.Height = prevH;
                await Task.Delay(120);
            }
        }

        await Wait("document.body.dataset.busy==='false' && !q('#homePage').hidden && q('#layout').hidden && " +
                   "q('#homePage').classList.contains('welcome') && !q('#homeIntro').hidden && q('#homeGallery').hidden && " +
                   "!q('#homeImport').disabled && q('#homeBin').hidden && q('#homeReel').style.getPropertyValue('--ink')==='1'");
        await CheckHomeLayout(true);
        await Shot("home-empty");
        var weighted = await Eval("""
            let seed=12345;
            const rand=()=>((seed=(Math.imul(seed,1664525)+1013904223)>>>0)/4294967296);
            const items=[0,1,2,3,4,5].map(s=>({id:'p'+s,stars:s,offline:false,trashed:false}));
            const hits=[0,0,0,0,0,0];
            for(let i=0;i<6300;i++)hits[pickHomePhotos(items,1,[],rand)[0].stars]++;
            const batch=pickHomePhotos([...items,{id:'off',stars:5,offline:true},{id:'tr',stars:5,trashed:true}],6,[],rand);
            const kept=pickHomePhotos(items,6,batch.slice(0,2),rand);
            return batch.length===6 && new Set(batch.map(p=>p.id)).size===6 &&
                   !batch.some(p=>p.offline||p.trashed) &&
                   kept[0].id===batch[0].id && kept[1].id===batch[1].id &&
                   hits.every((n,i)=>n>0&&(!i||n>hits[i-1])) && hits[5]>3000 && hits[5]<3450;
            """);
        if (weighted != "true") throw new Exception("Desktop home weighted photo sampling failed");
        Console.WriteLine("PASS desktop home weighted sampling by star rating");
        await Eval("key('?')");
        await Wait("q('#settingsDialog').open && q('#shortcutsTitle').textContent==='首页快捷键' && document.querySelectorAll('#shortcutList kbd').length===4");
        await BackdropClick("#settingsDialog");
        await Wait("!q('#settingsDialog').open && !q('#homePage').hidden");
        await Eval("key('1');key('Delete');key(' ');hit('#homeFrames')");
        await Wait("q('#homePage').hidden && !q('#framePage').hidden && q('#frameBack').textContent.trim()==='返回首页'");
        await Eval("key('?')");
        await Wait("q('#settingsDialog').open && q('#shortcutList').textContent.includes('返回首页')");
        await Eval("key('Escape')");
        await Wait("!q('#settingsDialog').open && !q('#framePage').hidden");
        await Eval("key('Escape')");
        await Wait("!q('#homePage').hidden && q('#layout').hidden");
        await Eval("key('i',true)");
        await Wait("q('#modal').open && q('#recursive')?.checked && q('#modal').textContent.includes('富士 RAF') && document.activeElement.id==='cancel'");
        await BackdropClick("#modal");
        await Wait("q('#modal').open");
        await Eval("hit('#cancel')");
        await Wait("!q('#modal').open && !q('#homePage').hidden");
        await Eval("hit('#homeImport')");
        await Wait("q('#modal').open && q('#recursive')?.checked && document.activeElement.id==='cancel'");
        await Eval("hit('#accept')");
        await Wait("q('#homePage').hidden && !q('#layout').hidden && q('#amount').innerText.includes('120') && q('#stop').hidden && q('.tile img')?.naturalWidth>0");
        await Wait("q('#name').textContent==='DSC_8426.JPG' && q('.tile.selected')!==null");
        await Wait("document.querySelectorAll('.tile').length < 60 && document.querySelectorAll('.tile').length > 2");
        await Eval("hit('#settings');key('5');key('Delete');key('ArrowRight')");
        await Wait("q('#settingsDialog').open && !q('#checkUpdate').disabled && q('#appVersion').textContent==='当前版本 v" + Updates.Current + "'");
        await Wait("!q('#keys') && q('#shortcutsTitle').textContent==='选片快捷键' && document.querySelectorAll('#shortcutList kbd').length===16 && q('#metaSyncFile')?.checked===true && !q('#includePrereleaseWrap').hidden && q('#includePrerelease')?.checked===false");
        // Keep DesktopSmoke's original sample copies byte-identical for VerifyFiles(); XMP writeback is covered by MetadataWriteTests.
        await Eval("hit('#metaSyncFile')");
        await Wait("q('#metaSyncFile')?.checked===false");
        await Shot("settings");
        await Eval("key('Escape');key('?')");
        await Wait("q('#settingsDialog').open && document.activeElement.id==='shortcutsTitle'");
        await checkUpdates();
        await Wait("!q('#settingsDialog').open && q('#name').textContent==='DSC_8426.JPG' && !q('#rating .lit')");
        await Eval("hit('#infoButton')");
        await Wait("q('#showLocation')?.textContent.includes('22.25000° S') && q('#showLocation').textContent.includes('114.10208° W')");
        await Eval("hit('#showLocation')");
        await Wait("q('#photoMap').open && !!window.PhotoAtlas && q('.mapPin span')?.textContent==='2' && q('#mapStrip img')?.naturalWidth>0");
        await Eval("hit('#mapBrowse')");
        await Wait("!q('#mapBar').hidden && q('#amount').textContent==='2 张' && !q('#gridView').hidden");
        await Eval("hit('#returnMap')");
        await Wait("q('#photoMap').open && q('#mapTiles').childElementCount===0 && q('.mapPin img')?.naturalWidth>0");
        await Eval("hit('#mapClose');hit('#folderList button')");
        await Wait("q('#mapBar').hidden && q('#amount').textContent==='120 张' && q('#name').textContent==='DSC_8426.JPG'");
        Console.WriteLine("PASS WebView2 GPS info, offline map cluster, drill-down and return");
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
        await Wait("q('#name').textContent==='DSC_8417.JPG' && " +
                   "q('.tile.current img').naturalWidth>(Math.max(q('.tile.current .frame').getBoundingClientRect().width,q('.tile.current .frame').getBoundingClientRect().height)*devicePixelRatio>512?512:400) && " +
                   "q('.tile.current').getBoundingClientRect().top<q('#gridView').getBoundingClientRect().bottom && " +
                   "q('.tile.current').getBoundingClientRect().bottom>q('#gridView').getBoundingClientRect().top");
        await Eval("key('ArrowLeft');zoomGrid(43)");
        await Wait("q('#name').textContent==='DSC_8420.RAF' && q('.tile.current img').naturalHeight===512");
        await Eval("key(' ');hit('#infoButton')");
        await Wait("q('#large').naturalWidth===800 && q('#large').naturalHeight===1200 && " +
                   "q('#infoPanel').textContent.includes('内嵌预览') && q('#infoPanel').textContent.includes('X-T5')");
        await Eval("hit('#infoButton');key('Escape');key('ArrowLeft');key('ArrowLeft')");
        await Wait("q('#name').textContent==='DSC_8426.JPG' && !q('#gridView').hidden");
        // Gear tab in sidebar + top visual dropdown filter bar: synthetic RAF exposes X-T5 with retro SLR icon.
        await Eval("hit('[data-view=gear]')");
        await Wait("q('#title').textContent==='设备与镜头' && !q('#gearBar').hidden");
        await Eval("hit('#cameraPick')");
        await Wait("!q('#gearMenu').hidden && q('#gearMenu [data-key=\"X-T5\"] img.gearImg')?.naturalWidth>0");
        await Eval("hit('#gearMenu [data-key=\"X-T5\"]')");
        await Wait("q('#amount').textContent==='1 张' && q('#name').textContent==='DSC_8420.RAF' && q('#cameraPick .gearImg')?.dataset.symbol==='cam-retro-slr' && q('#cameraPick img.gearImg')?.naturalWidth>0");
        await Eval("hit('#clearGearBar');hit('#folderList button')");
        await Wait("q('#amount').textContent==='120 张' && q('#gearBar').hidden && q('#name').textContent==='DSC_8426.JPG'");
        Console.WriteLine("PASS WebView2 gear tab and top visual dropdown filter");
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
        // External editor handoff with multi-select via E shortcut, custom add/remove, and Escape guard.
        await Eval("key('e')");
        await Wait("q('#editorDialog').open && q('#editorSummary').textContent.includes('已选 2 张照片') && q('#editorOpenWith').disabled && q('#editorList [data-editor=\"detected:lightroom-classic\"]')");
        await Eval("hit('#editorAdd')");
        await Wait("document.querySelectorAll('#editorList .editorApp').length===2 && q('#editorList [data-remove]')");
        await Eval("hit('#editorList [data-remove]')");
        await Wait("q('#editorList [data-remove]').dataset.confirm==='1'");
        await Eval("hit('#editorList [data-remove]')");
        await Wait("document.querySelectorAll('#editorList .editorApp').length===1");
        await Eval("hit('#editorList [data-editor=\"detected:lightroom-classic\"]')");
        await Wait("!q('#editorDialog').open && q('#toast').textContent.includes('已在 Adobe Lightroom Classic 中打开 2 张')");
        if (editorLaunches.Count != 1 || editorLaunches[0].Exe != fakeLr || editorLaunches[0].Files.Length != 2)
            throw new Exception("External editor multi-select launch mismatch");
        Console.WriteLine("PASS WebView2 external editor shortcut, custom add/remove and multi-file launch");
        await Refresh();
        // Framing keeps the current gallery selection and has a private, mixed-source queue.
        await Eval("key(' ');hit('#frameCurrent')");
        await Wait("!q('#framePage').hidden && q('#frameName').textContent===q('#name').textContent && q('#framePosition').textContent==='1 / 1'");
        await Eval("hit('#frameBack');hit('#frameCurrent')");
        await Wait("q('#framePosition').textContent==='1 / 1' && !q('#frameCanvas').hidden");
        await Eval("hit('#frameClear');key('?')");
        await Wait("q('#settingsDialog').open && q('#shortcutsTitle').textContent==='相框快捷键' && !q('#shortcutList').textContent.includes('Delete')");
        await Eval("key('Escape')");
        await Wait("!q('#settingsDialog').open && !q('#framePage').hidden");
        await Eval("key('Delete');key('1');key('z',true);hit('#frameLibrary')");
        await Wait("!q('#framePage').hidden && q('#galleryPage').hidden && q('#framePicker').open && document.querySelectorAll('#frameGrid button').length===120");
        await Eval("q('#frameRating').value='4';q('#frameRating').dispatchEvent(new Event('change'));hit('#frameSelectAll')");
        await Wait("q('#frameConfirm').textContent==='添加 3 张' && document.querySelectorAll('#frameGrid button').length===3");
        await Eval("hit('#frameConfirm')");
        await Wait("!q('#framePicker').open && !q('#frameCanvas').hidden && document.querySelectorAll('#frameStrip button').length===3");
        await Eval("hit('#frameFiles')");
        await Wait("!q('#frameStatus').open && !q('#frameCanvas').hidden && document.querySelectorAll('#frameStrip button').length===5 && q('#frameName').textContent==='海岸 & 山野.jpg'");
        await Eval("""
            for(const [id,value] of [['frameBorder',14],['frameMargin',8]]){
              const slider=q('#'+id);slider.value=value;slider.dispatchEvent(new Event('input'));
            }
            hit('#frameFormat [data-value=png]');
            """);
        await Wait("q('#frameMarginText').textContent==='8% · 164 px' && q('#frameBorderText').textContent==='14 px' && Array.from(document.querySelectorAll('#frameStrip img')).every(i=>i.naturalWidth>0)");
        await Shot("frames");
        var frameOutput = Path.Combine(Path.GetDirectoryName(photos)!, "output");
        await Eval("hit('#frameExport')");
        await Wait("!q('#frameStatus').open && !q('#framePage').hidden");
        if (Directory.GetFiles(frameOutput).Length != 0) throw new Exception("Picker cancellation wrote files");
        await Eval("hit('#frameExport')");
        await Wait("q('#frameStatus').open && q('#frameStatusTitle').textContent==='已导出 5 张'");
        await Wait("q('#frameFolderMode').textContent==='上次导出' && q('#frameFolderName').textContent.endsWith('output')");
        var outputs = Directory.GetFiles(frameOutput);
        if (outputs.Length != 5 || !outputs.Any(p=>p.EndsWith("DSC_8426-相框 (2).png")) || !outputs.Any(p=>p.EndsWith("DSC_8420-相框.png")))
            throw new Exception("Unexpected frame names");
        foreach (var file in outputs)
        {
            using var stream = LocalFile.Open(file, out var stamp);
            if (Imaging.ReadInfo(stream, stamp) is not { Width: 2048, Height: 2048 })
                throw new Exception("Incorrect square frame dimensions");
        }
        await Eval("hit('#frameFinish');hit('#frameSize [data-value=\"0\"]')");
        await Wait("q('#frameDimensions').textContent==='1462 × 1462 px' && q('#framePhotoPixels').textContent.includes('1200 × 800 px · 原尺寸')");
        await Eval("hit('#frameOne')");
        await Wait("q('#frameStatusTitle').textContent==='已导出 1 张' && q('#frameDetails').textContent.endsWith('海岸 & 山野-相框 (2).png')");
        using (var stream=LocalFile.Open(Path.Combine(frameOutput,"海岸 & 山野-相框 (2).png"),out var stamp))
            if (Imaging.ReadInfo(stream,stamp) is not {Width:1462, Height:1462})
                throw new Exception("Original frame export did not match the displayed canvas");
        // A cancelled batch retains the completed file but no unfinished output.
        await Eval("""
            hit('#frameFinish');
            hit('#frameSize [data-value="2048"]');
            chrome.webview.addEventListener('message',function onProgress(e){
              if(e.data.type!=='frameProgress')return;
              chrome.webview.removeEventListener('message',onProgress);
              hit('#frameFinish');
            });
            hit('#frameExport');
            """);
        await Wait("q('#frameStatusTitle').textContent.includes('已停止') && q('#frameFinish').textContent==='完成'");
        var afterStop = Directory.GetFiles(frameOutput);
        if (afterStop.Length <= 6 || afterStop.Length >= 11 || afterStop.Any(f=>!f.EndsWith(".png")))
            throw new Exception("Stopped frame export lost completed photos or left a partial file");
        // A missing direct pick must be reported without blocking the other four.
        var missingInput = Path.Combine(Path.GetDirectoryName(photos)!, "临时选图", "海岸 & 山野.jpg");
        File.Move(missingInput, missingInput + ".away");
        try
        {
            await Eval("hit('#frameFinish');hit('#frameFormat [data-value=jpg]');hit('#frameExport')");
            await Wait("q('#frameStatusTitle').textContent==='已导出 4 张，跳过 1 项' && q('#frameIssues').textContent.includes('海岸 & 山野.jpg')");
            if (Directory.GetFiles(frameOutput, "*.jpg").Length != 4)
                throw new Exception("Partial frame export produced the wrong number of files");
        }
        finally { File.Move(missingInput + ".away", missingInput); }
        await Eval("hit('#frameFinish');hit('#frameDestination');hit('#framePinned')");
        await Wait("!q('#frameStatus').open && q('#frameFolderName').textContent.endsWith('默认 & 输出')");
        await Eval("hit('#frameOne')");
        await Wait("q('#frameStatusTitle').textContent==='已导出 1 张' && q('#frameDetails').textContent.includes('默认 & 输出')");
        await Eval("hit('#frameFinish');hit('#frameDestination');hit('#frameOnce');hit('#frameOne')");
        await Wait("q('#frameStatusTitle').textContent==='已导出 1 张' && q('#frameDetails').textContent.includes('只用一次') && q('#frameFolderName').textContent.endsWith('默认 & 输出')");
        await Eval("hit('#frameFinish');hit('#frameDestination');hit('#frameOnce');hit('#frameOne')");
        await Wait("!q('#frameStatus').open && q('#frameFolderMode').textContent==='固定默认'");
        await Eval("hit('#frameDestination');hit('#frameLast')");
        await Wait("!q('#frameStatus').open && q('#frameFolderName').textContent.endsWith('只用一次')");
        var last=Path.Combine(Path.GetDirectoryName(photos)!,"只用一次");
        Directory.Move(last,last+".away");
        await Eval("hit('#frameOne')");
        await Wait("q('#frameStatusTitle').textContent==='导出目录不可用' && !q('#frameRetry').hidden");
        await Eval("hit('#frameRetry')");
        await Wait("q('#frameStatusTitle').textContent==='已导出 1 张' && q('#frameFolderName').textContent.endsWith('output')");
        await Eval("hit('#frameFinish');hit('#frameDestination');hit('#framePinned')");
        await Wait("!q('#frameStatus').open && q('#frameFolderName').textContent.endsWith('默认 & 输出')");
        Console.WriteLine("PASS WebView2 frame shortcut, last, pinned, one-off, cancelled and unavailable destination");
        await Eval("key('Escape')");
        await Wait("q('#framePage').hidden && !q('#bigView').hidden && q('#selectionCount').textContent==='已选 2 张' && q('#amount').textContent==='120 张' && q('[data-view=bin] .qty').textContent==='0'");
        await Eval("""
            hit('#frameEntry');hit('#frameRemove');hit('#frameClear');
            hit('#frameSize [data-value="4096"]');hit('#frameBorderAt [data-value=canvas]');
            hit('#frameBackground [data-value=black]');hit('#frameFormat [data-value=png]');
            hit('#frameBack');hit('#showGrid');
            """);
        await Wait("q('#frameExport').disabled && document.querySelectorAll('.tile.selected').length===2 && document.querySelectorAll('.tile[data-stars=\"4\"]').length===2");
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
        await Wait("q('#modal').open && document.activeElement.id==='cancel' && document.querySelectorAll('.reviewItem').length===3");
        await Eval("key('Escape')");
        await Wait("!q('#modal').open && q('[data-view=bin] .qty').textContent==='0' && q('#selectionCount').textContent==='已选 3 张'");
        await Eval("hit('#mark');hit('#accept')");
        await Wait("document.body.dataset.busy==='false' && q('[data-view=bin] .qty').textContent==='3' && q('#clearFilter') && !q('#empty').hidden");
        await Eval("key('z',true)");
        await Wait("document.body.dataset.busy==='false' && q('[data-view=bin] .qty').textContent==='0' && q('#selectionCount').textContent==='已选 3 张' && q('#ratingFilter').value==='4' && !q('#bigView').hidden");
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
        // Consecutive single moves advance the lightbox and undo in reverse order.
        var other = Path.Combine(photos, "DSC_8423.JPG");
        await Eval("key(' ');key('Delete')");
        await Wait("document.body.dataset.busy==='false' && !q('#modal').open && !q('#bigView').hidden && q('#name').textContent==='DSC_8423.JPG' && q('[data-view=bin] .qty').textContent==='1'");
        ExpectMoved(unavailable, "single Delete did not move its file");
        // A new rating must retire the earlier recycle toast. Its undo goes first.
        await Eval("key('3')");
        await Wait("q('#toast').hidden && document.querySelectorAll('#rating .lit').length===3");
        await Eval("key('z',true)");
        await Wait("!q('#rating .lit') && q('[data-view=bin] .qty').textContent==='1'");
        await Eval("hit('#mark')");
        await Wait("document.body.dataset.busy==='false' && q('#name').textContent==='DSC_8420.RAF' && q('[data-view=bin] .qty').textContent==='2'");
        ExpectMoved(other, "single footer action did not move its file");
        await Eval("key('z',true)");
        await Wait("document.body.dataset.busy==='false' && q('#name').textContent==='DSC_8423.JPG' && q('[data-view=bin] .qty').textContent==='1'");
        ExpectAt(other, "undo lost the second copy");
        await Eval("key('z',true)");
        await Wait("document.body.dataset.busy==='false' && q('#name').textContent==='DSC_8426.JPG' && q('[data-view=bin] .qty').textContent==='0'");
        ExpectAt(unavailable, "undo lost the first copy");
        await Eval("key('Escape')");
        await Refresh();

        // Both read-only refresh paths must preserve a committed edit.
        await Eval("key('4')");
        await Refresh();
        if (await Eval("key('z',true);return !q('#rating .lit')") != "true")
            throw new Exception("F5 lost a rating undo");
        await Eval("key('5');hit('[data-view=bin]')");
        await Wait("document.body.dataset.busy==='false' && q('#empty strong').textContent==='回收站是空的'");
        await Eval("hit('[data-view=all]');key('z',true)");
        await Wait("!q('#rating .lit') && q('#toast').textContent.includes('已撤销')");

        // Offline files stay in the gallery. Delete must never move them.
        File.Move(unavailable, unavailable + ".aside");
        File.Move(other, other + ".aside");
        try
        {
            await Refresh();
            await Wait("document.querySelectorAll('.tile .state').length===2 && q('#mark').disabled && !q('#rating button:enabled')");
            await Eval("key('Delete')");
            await Wait("!q('#modal').open && q('#toast').textContent.includes('离线') && q('[data-view=bin] .qty').textContent==='0'");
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
                window.laterSecond=q('#name').textContent;key('2');
                """);
            await Wait("q('#modal').open && q('#dialogTitle').textContent==='操作未完成'");
        }
        finally { File.Move(unavailable + ".aside", unavailable); }
        await Wait("q('.tile[data-stars=\"2\"]') && q('.tile[data-stars=\"3\"]') && !q('.tile[data-stars=\"5\"]')");
        await Eval("hit('#accept');key('z',true)");
        await Wait("q('#name').textContent===window.laterSecond && !q('#rating .lit')");
        await Eval("key('z',true)");
        await Wait("q('#name').textContent===window.laterRated && !q('#rating .lit')");
        await Refresh();
        await Wait("q('#left').textContent==='未评 120' && q('[data-view=bin] .qty').textContent==='0'");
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

        // Verify populated desktop home page, thumbnail fallback, scroll/filter preservation, and dialog backdrops.
        await Eval("q('#gridView').scrollTop=600");
        await Wait("q('#gridView').scrollTop>=400");
        await Eval("hit('#homeEntry')");
        await Wait("!q('#homePage').hidden && q('#layout').hidden && !q('#homePage').classList.contains('welcome') && " +
                   "q('#homeIntro').hidden && !q('#homeGallery').hidden && q('#homeSummary').textContent.includes('120 张照片') && " +
                   "q('#homeImport small').textContent==='已导入 1 个' && !q('#homeBin').hidden && q('#homeBin small').textContent==='空'");
        await Wait("document.querySelectorAll('#homeReel .loaded img').length===6 && " +
                   "Array.from(document.querySelectorAll('#homeReel .loaded img')).every(i=>i.naturalWidth>0) && " +
                   "q('#homeReel').style.getPropertyValue('--ink')==='0'");
        await Shot("home");
        await CheckHomeLayout(false);
        await Eval("window.badHomeUrl=q('#homeReel img').getAttribute('src');q('#homeReel img').dispatchEvent(new Event('error'))");
        await Wait("document.querySelectorAll('#homeReel .loaded img').length===6 && " +
                   "Array.from(document.querySelectorAll('#homeReel img')).every(i=>i.getAttribute('src')!==window.badHomeUrl && i.naturalWidth>0)");
        await Eval("hit('#homeGallery')");
        await Wait("q('#homePage').hidden && !q('#layout').hidden && q('#title').textContent==='未评分' && " +
                   "q('#amount').innerText.includes('116') && q('#advance').getAttribute('aria-checked')==='true' && q('#gridView').scrollTop>=400");
        await Eval("hit('#frameEntry')");
        await Wait("!q('#framePage').hidden && q('#frameBack').textContent.trim()==='返回选片'");
        await Eval("hit('#frameDestination')");
        await Wait("q('#frameFolderDialog').open");
        await BackdropClick("#frameFolderDialog");
        await Wait("!q('#frameFolderDialog').open");
        await Eval("hit('#frameLibrary')");
        await Wait("q('#framePicker').open");
        await BackdropClick("#framePicker");
        await Wait("!q('#framePicker').open");
        await Eval("hit('#homeEntry')");
        await Wait("!q('#homePage').hidden && q('#layout').hidden");
        await Eval("hit('#homeBin')");
        await Wait("document.body.dataset.busy==='false' && q('#homePage').hidden && q('#title').textContent==='回收站'");
        await Eval("hit('#homeEntry')");
        await Wait("!q('#homePage').hidden");
        await Eval("hit('#homeGallery')");
        await Wait("q('#homePage').hidden && q('#title').textContent==='全部照片' && q('#amount').innerText.includes('120')");
        Console.WriteLine("PASS desktop home page, sidebar return, state preservation, and dialog backdrops");
        var reviewed = await ReviewPair();
        await Shot("review");
        await Eval("hit('#cancel')");
        await Wait("!q('#modal').open && q('#selectionCount').textContent==='已选 2 张' && q('[data-view=bin] .qty').textContent==='0'");
        foreach (var item in reviewed) ExpectAt(item, "cancelling a batch moved a file");
        await Eval("hit('#mark')");
        await Wait("document.activeElement.id==='cancel' && document.querySelectorAll('.reviewItem').length===2");
        // Replacing a reviewed photo with identical bytes invalidates its approval.
        var path = reviewed[0];
        File.Move(path, path + ".old");
        File.Copy(path + ".old", path);
        await Eval("hit('#accept')");
        await Wait("q('#modal').open && q('.issueList') && !q('#layout').inert && document.body.dataset.busy==='false' && q('[data-view=bin] .qty').textContent==='1'");
        ExpectAt(path, "replaced photo was moved");
        ExpectMoved(reviewed[1], "other reviewed photo did not move");
        File.Delete(path + ".old");
        await Eval("hit('#accept');key('z',true)");
        await Wait("document.body.dataset.busy==='false' && q('[data-view=bin] .qty').textContent==='0'");
        ExpectAt(reviewed[1], "undo lost the successfully moved photo");
        await Refresh();
        await Wait("q('#amount').innerText.includes('120') && !q('.tile .missing:not([hidden])')");

        // 1. Move one photo into the software recycle bin and restore it.
        var first = await RecycleOne();
        ExpectMoved(first, "moved photo is not in the recycle bin");
        await Eval("hit('[data-view=bin]')");
        await Wait("q('[data-view=bin]')");
        await Wait("document.body.dataset.busy==='false' && q('#title').textContent==='回收站' && q('#amount').innerText.includes('1') && q('.tile img')?.naturalWidth>0");
        await Shot("bin");
        var lit = await Eval("return document.querySelectorAll('#rating .lit').length");
        await Eval("key('3');key('0');key('Delete')");
        await Wait("document.querySelectorAll('#rating .lit').length==="+lit+" && document.querySelectorAll('#rating button:disabled').length===5 && q('#advance').hidden && q('[data-view=bin] .qty').textContent==='1' && !q('#modal').open");
        await Eval("hit('#mark')");
        await Wait("document.body.dataset.busy==='false' && q('[data-view=bin] .qty').textContent==='0' && q('#empty strong').textContent==='回收站是空的' && q('#toast').innerText.includes('已恢复')");
        ExpectAt(first, "restored photo is not back at its original path");

        // 2. Verify both files before and after undoing the batch.
        var batch = await ReviewPair();
        await Eval("hit('#accept')");
        await Wait("document.body.dataset.busy==='false' && q('#undo') && q('#toast').innerText.includes('已移入回收站 2 张')");
        foreach (var item in batch) ExpectMoved(item, "moved photo is not in the recycle bin");
        await Eval("hit('#undo')");
        await Wait("document.body.dataset.busy==='false' && q('#toast').innerText.includes('已撤销 2 张') && q('[data-view=bin] .qty').textContent==='0'");
        foreach (var item in batch) ExpectAt(item, "undone photo is not back at its original path");
        await Wait("q('#selectionCount').textContent==='已选 2 张'");

        // The unselected photo between two selected ones must never move.
        await Eval("hit('[data-view=all]');pickTile(0);pickTile(2,{ctrlKey:true});hit('#mark')");
        await Wait("document.activeElement.id==='cancel' && document.querySelectorAll('.reviewItem').length===2");
        var subset = JsonSerializer.Deserialize<string[]>(await Eval("return Array.from(document.querySelectorAll('.reviewItem small'),n=>n.textContent)"))!;
        var untouched = await Text("q('.tile:not(.selected)').title");
        await Eval("hit('#accept')");
        await Wait("document.body.dataset.busy==='false' && q('#undo') && q('[data-view=bin] .qty').textContent==='2'");
        foreach (var item in subset) ExpectMoved(item, "selected photo was not moved");
        ExpectAt(untouched, "unselected photo moved");
        await Eval("hit('#undo')");
        await Wait("document.body.dataset.busy==='false' && q('[data-view=bin] .qty').textContent==='0'");
        foreach (var item in subset) ExpectAt(item, "selected photo was not restored");
        await Wait("q('#selectionCount').textContent==='已选 2 张'");

        // 3. Purge one photo. Cancel, Esc and a view switch must never delete.
        var third = await RecycleOne();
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

        // 4. A failing item remains in the gallery and undo only affects successful moves.
        var pair = await ReviewPair();
        File.SetAttributes(pair[1], FileAttributes.ReadOnly);
        await Eval("hit('#accept')");
        await Wait("document.body.dataset.busy==='false' && q('#modal').open && q('.issueList')");
        ExpectAt(pair[1], "failed item lost its original file");
        ExpectMoved(pair[0], "successful item stayed at its original path");
        await Eval("hit('#accept')");
        File.SetAttributes(pair[1], FileAttributes.Normal);
        await Wait("q('[data-view=bin] .qty').textContent==='1' && q('#amount').textContent==='118 张'");
        await Eval("key('z',true)");
        await Wait("document.body.dataset.busy==='false' && q('[data-view=bin] .qty').textContent==='0' && q('#amount').textContent==='119 张'");
        if (await Text("q('#name').title") != pair[0])
            throw new Exception("Partial undo should focus the photo that was restored");
        ExpectAt(pair[0], "restored photo is not back at its original path");
        ExpectAt(pair[1], "undo changed the file skipped by the batch");

        // 5. Empty the recycle bin, first cancelling the confirmation.
        await ReviewPair();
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
        var lost = await RecycleOne();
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
        var kept = await RecycleOne();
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
              const active=!q('#stop').hidden && q('#import').disabled && q('#mark').disabled;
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
                   q('[data-view=bin] .qty').textContent==='0';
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
