using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace PhotoDesk;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Contains("--smoke-test", StringComparer.OrdinalIgnoreCase))
        {
            Environment.ExitCode = args is ["--smoke-test"] ? SmokeTest() : 2;
            return;
        }
        using var mutex = new Mutex(true, @"Local\PhotoDesk.LocalLibrary.v1", out bool first);
        if (!first) { MessageBox.Show("选片台已打开，请切换到现有窗口。", "Photo Desk"); return; }
        try
        {
            var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhotoDesk");
            var app = new Application();
            var window = new DeskWindow(home);
            window.Loaded += async (_, _) =>
            {
                try { await window.Start(); }
                catch (Exception ex)
                {
                    MessageBox.Show("无法启动选片台。请确认已安装 Microsoft Edge WebView2。\n" + ex.Message, "Photo Desk");
                    window.Close();
                }
            };
            app.Run(window);
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Photo Desk"); }
    }

    // A published executable must reach the real empty-library UI without
    // opening the user's database, profile, folder picker or application mutex.
    static int SmokeTest()
    {
        try
        {
            if (LocalFile.IsNetwork(Path.GetTempPath())) return 1;
            var home = Directory.CreateTempSubdirectory("PhotoDesk-smoke-");
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var window = new DeskWindow(home.FullName, () => null)
                {
                    ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = SystemParameters.VirtualScreenLeft - 2000, Top = SystemParameters.VirtualScreenTop - 2000
                };
                var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(35) };
                timeout.Tick += (_, _) => app.Shutdown(1);
                timeout.Start();
                window.Loaded += async (_, _) =>
                {
                    try
                    {
                        await window.Start();
                        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        window.Browser.Environment.BrowserProcessExited += (_, _) => exited.TrySetResult();
                        const string ready = "document.readyState==='complete' && !document.querySelector('#homePage').hidden" +
                            " && document.querySelector('#layout').hidden && !document.querySelector('#homeImport').disabled" +
                            " && document.querySelector('[data-view=bin] .qty')?.textContent==='0'";
                        while (await window.Browser.ExecuteScriptAsync(ready) != "true") await Task.Delay(50);
                        window.Close();
                        await exited.Task;
                        app.Shutdown(0);
                    }
                    catch { app.Shutdown(1); }
                };
                return app.Run(window);
            }
            finally { home.Delete(recursive: true); }
        }
        catch { return 1; }
    }
}

internal sealed class DeskWindow : Window
{
    readonly string home;
    readonly Catalog catalog;
    readonly Func<string?> picker;
    readonly FramePickers framePickers;
    readonly EditorHooks editorHooks;
    readonly Updates? updates;
    readonly WebView2 web = new();
    readonly Assets assets;
    readonly CancellationTokenSource lifetime = new();
    Session? session;
    internal CoreWebView2 Browser => web.CoreWebView2;

    internal DeskWindow(string home, Func<string?>? picker = null, FramePickers? frames = null, Updates? updates = null, EditorHooks? editors = null)
    {
        this.home = home;
        this.updates = updates;
        this.picker = picker ?? (() => PickFolder("选择照片目录"));
        catalog = new Catalog(home);
        framePickers = frames ?? new FramePickers(home, PickFrameFiles,
            () => PickFolder("选择相框导出文件夹", catalog.FrameFolders.Last ?? catalog.FrameFolders.Pinned));
        editorHooks = editors ?? new EditorHooks(PickEditorExecutable);
        assets = new Assets(catalog, new PreviewCache(home, liveIds: catalog.Photos.Keys.ToHashSet()));
        Title = "Photo Desk  ·  选片台";
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = Math.Min(1440, SystemParameters.WorkArea.Width);
        Height = Math.Min(930, SystemParameters.WorkArea.Height);
        MinWidth = 560;
        MinHeight = 500;
        Content = web;
        bool draining = false;
        Closing += async (_, args) =>
        {
            if (session?.Recycling == true) { args.Cancel = true; return; }
            // Edits already accepted from WebView2 must reach SQLite. A scan
            // can be cancelled without waiting for a stalled network read.
            var writes = session?.StopAndDrain();
            if (writes is { IsCompleted: false })
            {
                args.Cancel = true;
                if (draining) return;
                draining = true;
                IsEnabled = false;
                await writes;
                await Dispatcher.InvokeAsync(Close);
                return;
            }
            lifetime.Cancel();
        };
        Closed += (_, _) => { web.Dispose(); catalog.Dispose(); };
    }

    string[] PickFrameFiles()
    {
        var dialog = new OpenFileDialog
        {
            Title = "添加图片到相框", Multiselect = true,
            Filter = "图片和相机 RAW|*.jpg;*.jpeg;*.png;*.raf;*.arw;*.nef;*.nrw;*.cr2;*.cr3;*.dng;*.orf;*.rw2;*.pef"
        };
        return dialog.ShowDialog(this) == true ? dialog.FileNames : [];
    }

    string? PickEditorExecutable()
    {
        var dialog = new OpenFileDialog
        {
            Title = "添加修图软件", Multiselect = false, CheckFileExists = true,
            Filter = "可执行程序 (*.exe)|*.exe"
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    string? PickFolder(string title, string? initial = null)
    {
        var dialog = new OpenFolderDialog { Title = title, Multiselect = false };
        if (initial != null) dialog.InitialDirectory = initial;
        return dialog.ShowDialog(this) == true ? Path.TrimEndingDirectorySeparator(dialog.FolderName) : null;
    }

    internal async Task Start()
    {
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(home, "WebView"));
        await web.EnsureCoreWebView2Async(env);
        var core = Browser;
        // Evict v0.1's cached thumbnails once. Local responses use no-store,
        // while optional map tiles must retain their normal HTTP cache lifetime.
        string migrated = Path.Combine(home, "WebView", "local-cache-migrated");
        if (!File.Exists(migrated))
        {
            try
            {
                await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache);
                File.WriteAllText(migrated, "");
            }
            catch (Exception ex) when (ex is NotImplementedException or System.Runtime.InteropServices.COMException
                or IOException or UnauthorizedAccessException) { }
        }
        core.Settings.UserAgent += " PhotoDesk/" + Updates.Current + " (+https://github.com/rayyu999/photo-desk)";
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.NavigationStarting += (_, e) => e.Cancel = e.Uri != Assets.Origin;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (e.ResourceContext == CoreWebView2WebResourceContext.Image && e.Request.Method == "GET" &&
                System.Text.RegularExpressions.Regex.IsMatch(e.Request.Uri,
                    @"^https://tile\.openstreetmap\.org/[0-9]{1,2}/[0-9]{1,6}/[0-9]{1,6}\.png$")) return;
            assets.Handle(env, e, lifetime.Token);
        };
        session = new Session(catalog, Dispatcher, picker, core.PostWebMessageAsJson, lifetime.Token, assets, framePickers, updates, editorHooks,
            requestClose: () => Dispatcher.BeginInvoke(Close));
        core.WebMessageReceived += async (_, e) =>
        {
            if (e.Source == Assets.Origin) await session.Receive(e.WebMessageAsJson);
        };
        core.Navigate(Assets.Origin);
        if (ShowActivated) web.Focus();
    }
}
