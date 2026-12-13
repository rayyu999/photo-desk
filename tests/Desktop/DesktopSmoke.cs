using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using PhotoDesk;

internal static class DesktopSmoke
{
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
            for (int i=0; i<120; i++)
            {
                string dest = Path.Combine(i<100?photos:sub, $"DSC_{8426-i*3}.JPG");
                File.Copy(files[i%files.Length],dest);
                File.SetLastWriteTime(dest, new DateTime(2026,10,16,18,54,0).AddMinutes(-i));
            }
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var window = new DeskWindow(home, () => photos) { ShowActivated = false };
            window.Loaded += async (_,_) =>
            {
                try
                {
                    await window.Start();
                    var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    window.Browser.Environment.BrowserProcessExited += (_, _) => exited.TrySetResult();
                    await Exercise(window.Browser, photos);
                    window.Close();
                    using (var db = new Catalog(home))
                    {
                        if (db.Photos.Count != 120 || db.Photos.Values.Count(p=>p.Marked)!=1 ||
                            !db.Photos.Values.Any(p=>p.Stars==4)) throw new Exception("Incorrect persisted state");
                    }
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

    static async Task Exercise(CoreWebView2 core, string photos)
    {
        const string helpers = "const q=s=>document.querySelector(s),hit=s=>q(s).click(),key=(k,ctrlKey=false)=>document.body.dispatchEvent(new KeyboardEvent('keydown',{key:k,ctrlKey,bubbles:true}));";
        Task<string> Eval(string body) => core.ExecuteScriptAsync("(()=>{"+helpers+body+"})()");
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
        await Wait("document.activeElement.id==='cancel' && q('.reviewItem b')");
        await Shot("review");
        await Eval("hit('#cancel');hit('#mark')");
        await Wait("!q('#empty').hidden");
        await Eval("hit('#back');key('Delete')");
        await Wait("q('#amount').innerText.includes('119')");
        await Eval("hit('[data-view=trash]');hit('#review')");
        var path = JsonSerializer.Deserialize<string>(await Eval("return q('.reviewItem small').textContent"))!;
        if (!Path.GetFullPath(path).StartsWith(photos + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new Exception("Expected private test copy");
        // Replace the item after the dialog has captured its snapshot. Even a new
        // photo with identical bytes at that path must not inherit the approval.
        File.Move(path, path + ".old");
        File.Copy(path + ".old", path);
        await Eval("hit('#accept')");
        await Wait("q('#modal').open && q('.issueList') && !q('#layout').inert");
        if (!File.Exists(path)) throw new Exception("Replacement file is missing");
        await Eval("hit('#accept');hit('#back');hit('#demo')");
        await Wait("q('#stop').hidden && q('#amount').innerText.includes('120') && !q('.tile .missing:not([hidden])')");
        await Eval("key('Delete')");
        await Wait("q('#amount').innerText.includes('119')");
        await Task.Delay(200);
    }
}
