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
    static void Main()
    {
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
}

internal sealed class DeskWindow : Window
{
    readonly string home;
    readonly Catalog catalog;
    readonly Func<string?> picker;
    readonly WebView2 web = new();
    readonly Assets assets;
    readonly CancellationTokenSource lifetime = new();
    Session? session;
    internal CoreWebView2 Browser => web.CoreWebView2;

    internal DeskWindow(string home, Func<string?>? picker = null)
    {
        this.home = home;
        this.picker = picker ?? PickFolder;
        catalog = new Catalog(home);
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

    string? PickFolder()
    {
        var dialog = new OpenFolderDialog { Title = "选择照片目录", Multiselect = false };
        return dialog.ShowDialog(this) == true ? Path.TrimEndingDirectorySeparator(dialog.FolderName) : null;
    }

    internal async Task Start()
    {
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(home, "WebView"));
        await web.EnsureCoreWebView2Async(env);
        var core = Browser;
        // v0.1 allowed week-long thumbnail caching in this app's dedicated profile.
        try { await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache); }
        catch (Exception ex) when (ex is NotImplementedException or System.Runtime.InteropServices.COMException)
        { /* Older runtimes may lack this API. All responses still specify no-store. */ }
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
        core.WebResourceRequested += (_, e) => assets.Handle(env, e, lifetime.Token);
        session = new Session(catalog, Dispatcher, picker, core.PostWebMessageAsJson, lifetime.Token, assets);
        core.WebMessageReceived += async (_, e) =>
        {
            if (e.Source == Assets.Origin) await session.Receive(e.WebMessageAsJson);
        };
        core.Navigate(Assets.Origin);
        web.Focus();
    }
}
