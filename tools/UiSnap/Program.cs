// Renders Amethyst's pages to PNG for design review and layout checks.
//   UiSnap <outDir> [WxH] [page,page,...]
// The window sits off-screen, never takes focus and isn't in the taskbar. Pages only read this PC; nothing is applied.
// Settings, backups and history go to a throwaway data folder, and the launch-time network checks are off.
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Amethyst.App;
using Amethyst.Core;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Navigation;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 0) { Console.Error.WriteLine("usage: UiSnap <outDir> [WxH] [page,page,...]"); return 2; }
        var outDir = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(outDir);
        var size = (args.Length > 1 ? args[1] : "1320x840").Split('x').Select(double.Parse).ToArray();
        var keys = args.Length > 2 ? args[2].Split(',') : NavCatalog.AllPages.Select(p => p.Key).ToArray();

        var data = Path.Combine(Path.GetTempPath(), "amethyst-uisnap-" + Environment.ProcessId);
        AppPaths.OverrideDataRoot(data);
        AppSettings.Current.CheckForUpdatesOnLaunch = false;
        AppSettings.Current.CheckPlaybookUpdatesOnLaunch = false;

        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        var failed = 0;
        try
        {
            var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
            w.MinWidth = w.MinHeight = 0;
            w.Width = size[0];
            w.Height = size[1];
            w.Show();
            Pump(700);
            foreach (var key in keys)
            {
                try
                {
                    w.Navigate(key);
                    Pump(key is "gpudebloat" or "nvidia" || key.StartsWith("net") ? 4000 : 1800);
                    Save((FrameworkElement)w.Content, Path.Combine(outDir, key + ".png"));
                    Console.WriteLine("ok   " + key);
                }
                catch (Exception ex) { failed++; Console.WriteLine($"FAIL {key}: {ex.Message}"); }
            }
            w.Close();
        }
        finally
        {
            try { Directory.Delete(data, true); } catch (IOException) { }
        }
        return failed;
    }

    /// <summary>Lets the page load and its animations finish.</summary>
    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); frame.Continue = false; };
        t.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void Save(FrameworkElement root, string path)
    {
        var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen()) dc.DrawRectangle((Brush)Application.Current.Resources["Bg.Window"], null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        bmp.Render(bg);
        bmp.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var s = File.Create(path);
        enc.Save(s);
    }
}
