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
                File.Copy(files[i%files.Length],dest);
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
                    await Exercise(window.Browser, photos, hashes);
                    window.Close();
                    using (var db = new Catalog(home))
                    {
                        if (db.Photos.Count != 116 || db.Photos.Values.Any(p => p.Trashed || p.Marked) ||
                            !db.Photos.Values.Any(p=>p.Stars==4)) throw new Exception("Incorrect persisted state");
                    }
                    VerifyFiles(photos, hashes, 116);
                    Console.WriteLine("PASS WebView2 -> SQLite persistence");
                    await exited.Task.WaitAsync(TimeSpan.FromSeconds(10));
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

    static async Task Exercise(CoreWebView2 core, string photos, IReadOnlyDictionary<string,string> hashes)
    {
        const string helpers = "const q=s=>document.querySelector(s),hit=s=>q(s).click(),key=(k,ctrlKey=false)=>document.body.dispatchEvent(new KeyboardEvent('keydown',{key:k,ctrlKey,bubbles:true}));";
        Task<string> Eval(string body) => core.ExecuteScriptAsync("(()=>{"+helpers+body+"})()");
        async Task<string> Text(string expression) => JsonSerializer.Deserialize<string>(await Eval("return "+expression))!;
        async Task Wait(string expression)
        {
            var until=Stopwatch.StartNew();
            while(await Eval("return !!("+expression+")")!="true")
            {
                if(until.ElapsedMilliseconds>10000)
                    throw new Exception(expression+" failed. URL "+core.Source+" "+await Eval("return document.body?.innerText.slice(0,750)"));
                await Task.Delay(40);
            }
            Console.WriteLine("PASS "+expression);
        }
        async Task Shot(string label)
        {
            await Task.Delay(250);
            await using var output=File.Create("desktop-"+label+".png");
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,output);
        }
        // Marks one photo from the far end of the list and returns its file name.
        async Task<string> MarkOne()
        {
            await Eval("hit('[data-view=all]');q('#gridView').scrollTop=1e6");
            await Wait("document.querySelectorAll('.tile').length>0");
            await Eval("hit('.tile')");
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

        await Wait("q('#startImport')");
        await Shot("empty");
        await Eval("hit('#startImport')");
        await Wait("q('#recursive')?.checked && document.activeElement.id==='cancel'");
        await Eval("hit('#accept')");
        await Wait("q('#amount').innerText.includes('120') && q('#stop').hidden && q('.tile img')?.naturalWidth>0");
        await Wait("q('#name').textContent==='DSC_8426.JPG' && q('.tile.selected')!==null");
        await Wait("document.querySelectorAll('.tile').length < 60 && document.querySelectorAll('.tile').length > 2");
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

        // 2. Undo the whole batch from the completion prompt.
        var secondName = await MarkOne();
        await Eval("hit('[data-view=trash]');hit('#review')");
        await Wait("document.activeElement.id==='cancel' && q('.reviewItem b')");
        var second = await Text("q('.reviewItem small').textContent");
        if (Path.GetFileName(second) != secondName) throw new Exception("Unexpected review item");
        await Eval("hit('#accept')");
        await Wait("document.body.dataset.busy==='false' && q('#undo') && q('#toast').innerText.includes('已移入回收站')");
        ExpectMoved(second, "moved photo is not in the recycle bin");
        await Eval("hit('#undo')");
        await Wait("document.body.dataset.busy==='false' && q('#toast').innerText.includes('已撤销')");
        ExpectAt(second, "undone photo is not back at its original path");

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
        await Eval("hit('#cancel')");
        await Wait("!q('#modal').open && q('[data-view=bin] .qty').textContent==='2'");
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
        await Eval("hit('#forget')");
        await Wait("q('#modal').open && document.activeElement.id==='cancel'");
        await Eval("hit('#accept')");
        await Wait("document.body.dataset.busy==='false' && q('[data-view=bin] .qty').textContent==='0'");
        ExpectGone(lost, "removed record left its file behind");
        await Task.Delay(200);
    }
}
