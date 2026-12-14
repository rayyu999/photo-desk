using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Compiled into the isolated test installer only. Drive the same WPF window
// and NSIS worker as the real installation, without launching the user's app.
internal sealed partial class Wizard
{
    readonly string testRoot = Environment.GetEnvironmentVariable("PHOTO_DESK_WIZARD_ROOT");

    static void Require(bool ok, string what)
    {
        if (!ok) throw new Exception(what);
    }

    void Capture(string label)
    {
        window.UpdateLayout();
        var image = new RenderTargetBitmap(1080, 660, 144, 144, PixelFormats.Pbgra32);
        image.Render(window.Content as Visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using (var output = File.Create(Path.Combine(testRoot, label + ".png"))) png.Save(output);
    }

    partial void PrepareTest()
    {
        window.ShowInTaskbar = window.ShowActivated = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Top = window.Left = -10000;
        window.ContentRendered += async delegate
        {
            try
            {
                string scenario = Environment.GetEnvironmentVariable("PHOTO_DESK_WIZARD_TEST");
                var chosen = Path.Combine(testRoot, "自选 目录 & 相片", "PhotoDesk");
                var original = Path.Combine(testRoot, "Test App");
                Require(Path.GetFullPath(location.Text).StartsWith(testRoot + "\\", StringComparison.OrdinalIgnoreCase), "outside test root");
                if (scenario == "cancel")
                {
                    Require(location.Text == original, "default location");
                    Close();
                    return;
                }
                if (scenario == "custom")
                {
                    Require(location.Text == original, "initial location");
                    // Illustrate the editable field without exposing host-specific paths.
                    location.Text = @"C:\Apps\PhotoDesk";
                    await Task.Delay(200);
                    Capture("install");
                    location.Text = "relative";
                    await Apply();
                    Require(!busy && !complete && problem.IsVisible, "relative path accepted");
                    location.Text = Path.Combine(testRoot, "conflict");
                    await Apply();
                    Require(!complete && problem.IsVisible, "unrelated uninstaller overwritten");
                    location.Text = chosen;
                    await Task.Delay(300);
                    Require(!problem.IsVisible && primary.Content.ToString() == "安装", "stale error after editing");
                }
                else if (scenario == "upgrade" || scenario == "relocate" || scenario == "remove")
                {
                    string moved = Path.Combine(testRoot, "Moved");
                    Require(location.Text == (removing ? moved : chosen), "did not remember custom location");
                    if (scenario == "relocate") location.Text = moved;
                    Require(removing == (scenario == "remove"), "incorrect mode");
                    Capture(scenario);
                }
                else throw new Exception("Unspecified test scenario");
                await Apply();
                Require(complete && !busy && !problem.IsVisible, "worker failed: " + problem.Text);
                Capture(scenario + "-done");
                Close();
            }
            catch (Exception e)
            {
                File.WriteAllText(Path.Combine(testRoot, "wizard-error.txt"), e.ToString());
                Environment.Exit(12);
            }
        };
    }
}
