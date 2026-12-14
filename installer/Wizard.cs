using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media.Imaging;

internal sealed partial class Wizard
{
    readonly Window window;
    readonly TextBox location;
    readonly TextBlock problem;
    readonly Button primary, secondary;
    readonly string engine, original, version;
    readonly bool removing, installed;
    bool busy, complete, blocked;
    int result = 1; // cancelled
    partial void PrepareTest();

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length != 5) return 2;
        try
        {
            var wizard = new Wizard(args);
            wizard.window.ShowDialog();
            return wizard.result;
        }
        catch (Exception e)
        {
            MessageBox.Show("无法打开安装窗口。\n" + e.Message, "Photo Desk");
            return 2;
        }
    }

    T Find<T>(string name) where T : FrameworkElement { return (T)window.FindName(name); }
    void Show(string name, bool show) { Find<FrameworkElement>(name).Visibility = show ? Visibility.Visible : Visibility.Collapsed; }

    Wizard(string[] args)
    {
        removing = args[0] == "remove";
        engine = args[1];
        original = args[2];
        version = args[4];
        Version previous;
        installed = Version.TryParse(args[3], out previous);
        blocked = !removing && installed && previous > Version.Parse(version);

        var assembly = Assembly.GetExecutingAssembly();
        using (var stream = assembly.GetManifestResourceStream("Wizard.xaml"))
            window = (Window)XamlReader.Load(stream);
        using (var stream = assembly.GetManifestResourceStream("Cover.jpg"))
            Find<Image>("Cover").Source = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        location = Find<TextBox>("Location");
        problem = Find<TextBlock>("Problem");
        primary = Find<Button>("Primary");
        secondary = Find<Button>("Secondary");
        location.Text = original;
        location.CaretIndex = location.Text.Length;
        var operation = removing ? "卸载" : !installed ? "安装" : previous == Version.Parse(version) ? "重新安装" : "升级";
        var heading = "准备" + operation;
        window.Title = operation + " Photo Desk";
        Find<TextBlock>("VersionText").Text = "v" + version;
        string description = installed ?
            "已安装 v" + previous + "。图库、评分和回收站会保留。" :
            "仅为当前用户安装，并在开始菜单中创建快捷方式。";
        Heading(heading, description);
        primary.Content = operation;
        if (removing || blocked)
        {
            Show("Destination", false);
            Summary("安装位置", original);
            if (blocked)
            {
                Heading("已安装更高版本", "当前版本为 v" + previous + "，无需安装较早版本。");
                Show("Secondary", false);
                primary.Content = "关闭";
            }
            else
            {
                Heading("卸载 Photo Desk？", "只移除程序和开始菜单快捷方式。原图、图库、评分、缓存和回收站都会保留。");
                primary.IsDefault = false;
                secondary.IsDefault = true;
            }
        }
        else UpdateSpace();
        location.TextChanged += delegate
        {
            Show("Problem", false);
            Heading(heading, description);
            primary.Content = operation;
            UpdateSpace();
        };
        Find<Button>("Browse").Click += delegate { Browse(); };
        Find<Button>("Dismiss").Click += delegate { Close(); };
        secondary.Click += delegate { Close(); };
        primary.Click += async delegate { await Apply(); };
        window.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        };
        window.Closing += delegate(object sender, CancelEventArgs e) { e.Cancel = busy; };
        window.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
        {
            if (e.GetPosition(window).Y < 85 && e.LeftButton == MouseButtonState.Pressed) window.DragMove();
        };
        window.SourceInitialized += delegate
        {
            int round = 2;
            DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, 33, ref round, sizeof(int));
        };
        window.MaxWidth = SystemParameters.WorkArea.Width;
        window.MaxHeight = SystemParameters.WorkArea.Height;
        PrepareTest();
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attr, ref int value, int size);

    void Heading(string title, string text)
    {
        Find<TextBlock>("Heading").Text = title;
        Find<TextBlock>("Description").Text = text;
    }

    void Summary(string title, string text)
    {
        Show("Summary", true);
        Find<TextBlock>("SummaryTitle").Text = title;
        Find<TextBlock>("SummaryText").Text = text;
        Find<TextBlock>("SummaryText").ToolTip = text;
    }

    void Error(string message)
    {
        problem.Text = message;
        Show("Problem", true);
    }

    void Close() { if (!busy) window.Close(); }

    void Browse()
    {
        try
        {
            string start = location.Text;
            if (!Directory.Exists(start)) start = Path.GetDirectoryName(start);
            var path = FolderPicker.Choose(window, start);
            if (path == null) return;
            // A drive root should never become the application's directory.
            location.Text = Path.GetPathRoot(path) == path ? Path.Combine(path, "PhotoDesk") : path;
            location.CaretIndex = location.Text.Length;
            location.Focus();
        }
        catch (Exception) { Error("无法打开文件夹选择器，请直接输入完整路径。"); }
    }

    void UpdateSpace()
    {
        string note = "请选择本机可写的文件夹";
        try
        {
            string root = Path.GetPathRoot(location.Text);
            if (root.Length == 3 && root[1] == ':')
            {
                var drive = new DriveInfo(root);
                if (drive.DriveType == DriveType.Fixed && drive.IsReady)
                    note = string.Format("所需空间约 {0} MB   ·   可用 {1:0.#} GB",
                        1 + new FileInfo(engine).Length / 1048576, drive.AvailableFreeSpace / 1073741824d);
            }
        }
        catch (Exception) { /* An incomplete path while typing is normal. */ }
        Find<TextBlock>("Space").Text = note;
    }

    static string Destination(string input)
    {
        string path = input.Trim().Replace('/', '\\').TrimEnd('\\');
        if (path.Length < 4 || path[1] != ':' || path[2] != '\\' || !char.IsLetter(path[0]))
            throw new ArgumentException();
        foreach (string part in path.Substring(3).Split('\\'))
            if (part.Length == 0 || part.EndsWith(".") || part.EndsWith(" ") || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException();
        var drive = new DriveInfo(path.Substring(0, 3));
        if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable)
            throw new ArgumentException();
        return Path.GetFullPath(path);
    }

    async Task Apply()
    {
        if (busy) return;
        if (blocked || (complete && removing)) { Close(); return; }
        if (complete)
        {
            try
            {
                Process.Start(new ProcessStartInfo(Path.Combine(location.Text, "PhotoDesk.exe")) { WorkingDirectory = location.Text });
                Close();
            }
            catch (Win32Exception) { Error("无法启动，请稍后从开始菜单打开 Photo Desk。"); }
            return;
        }
        if (!removing)
        {
            if (location.Text.Length > 220) { Error("路径太长，请选择较短的安装路径。"); return; }
            try { location.Text = Destination(location.Text); }
            catch (Exception) { Error("请输入完整的本机文件夹路径，例如 D:\\Apps\\PhotoDesk。"); return; }
        }
        busy = true;
        Show("Destination", false);
        Show("Summary", false);
        Show("Problem", false);
        Show("Progress", true);
        Show("Secondary", false);
        Find<Button>("Dismiss").IsEnabled = primary.IsEnabled = false;
        primary.Content = removing ? "正在卸载…" : "正在安装…";
        Heading(removing ? "正在卸载" : "正在安装", removing ? "正在移除程序和快捷方式。" : "正在写入程序文件和创建快捷方式。");
        int code;
        try
        {
            // NSIS consumes the rest of the command line after /D= or _?=,
            // including spaces. No shell or interpolation of user commands.
            var start = new ProcessStartInfo(engine, (removing ? "/S _?=" : "/S /D=") + location.Text) { UseShellExecute = false };
            code = await Task.Run(delegate
            {
                using (var worker = Process.Start(start))
                {
                    worker.WaitForExit();
                    return worker.ExitCode;
                }
            });
        }
        catch (Win32Exception) { code = -1; }
        busy = false;
        Show("Progress", false);
        Show("Secondary", true);
        Find<Button>("Dismiss").IsEnabled = primary.IsEnabled = true;
        if (code != 0 && code != 6)
        {
            Heading(removing ? "暂时无法卸载" : "暂时无法安装", "请处理下方问题后重试。");
            primary.Content = "重试";
            if (removing) Summary("安装位置", original);
            else Show("Destination", true);
            Error(code == 2 ? "请先退出正在运行的 Photo Desk 或安装程序。" :
                  code == 3 ? "目录中有其他程序文件，请选择另一个文件夹。" :
                  code == 4 ? "已安装更高版本，请关闭安装程序。" :
                  "无法写入，请检查目录权限、磁盘空间和文件占用情况。");
            return;
        }
        complete = true;
        result = 0;
        Heading(removing ? "已卸载 Photo Desk" : "安装完成", removing ?
            "图库和照片已保留，重新安装后可继续使用。" : "已在开始菜单中创建快捷方式。");
        if (code == 6) Error("新版已安装，旧目录中仍有程序文件，请手动核对。");
        Summary(removing ? "保留的数据" : "安装位置", removing ? "原图、图库、评分、预览缓存和回收站" : location.Text);
        Show("Secondary", !removing);
        secondary.Content = "完成";
        secondary.IsDefault = false;
        primary.IsDefault = true;
        primary.Content = removing ? "完成" : "启动 Photo Desk";
    }
}
