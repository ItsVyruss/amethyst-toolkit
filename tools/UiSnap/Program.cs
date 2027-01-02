// Renders Amethyst's pages to PNG for design review and layout checks.
//   UiSnap <outDir> [WxH] [page,page,...]     "page*" also opens that page's first row
//   Also "search:words", "item:id", "tag:Tag", "path:category/subcategory", "filters:page" "narrow:page" (collapsed sidebar),
//   Set UISNAP_DRIVER to show NVIDIA Driver Builder with a made-up package.
//   "flyout:Category" (that sidebar's menu) and "groups:open" or "groups:closed" (every category unfolded or folded).
// The window sits off-screen, never takes focus and isn't in the taskbar. Pages only read this PC; nothing is applied.
// Settings, backups and history go to a throwaway data folder, and the launch-time network checks are off.
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Amethyst.App;
using Amethyst.Core;
using Amethyst.Core.Diagnostics;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Library;
using Amethyst.Core.Navigation;
using Amethyst.Core.Registry;
using Amethyst.Core.Services;
using Amethyst.Core.Tweaks;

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
        ReadOnlySession.Begin(); // from here on nothing in this process can change Windows or start a program
        AppSettings.Current.CheckForUpdatesOnLaunch = false;
        AppSettings.Current.CheckPlaybookUpdatesOnLaunch = false;

        SampleData();
        // UISNAP_PLAYBOOK=file.apbx puts a playbook in the library. Pages behave differently with one, so check both.
        if (Environment.GetEnvironmentVariable("UISNAP_PLAYBOOK") is { Length: > 0 } apbx) Amethyst.Core.Playbooks.PlaybookLibrary.Import(apbx);

        if (Environment.GetEnvironmentVariable("UISNAP_BIOS") != null) SampleBios();

        if (Environment.GetEnvironmentVariable("UISNAP_DRIVER") != null) SampleDriver();

        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        // UISNAP_THEME=black renders the Black theme.
        App.ApplyTheme(Environment.GetEnvironmentVariable("UISNAP_THEME") ?? "");
        var failed = 0;
        try
        {
            var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
            w.MinWidth = w.MinHeight = 0;
            w.Width = size[0];
            w.Height = size[1];
            w.Show();
            Pump(700);
            foreach (var arg in keys)
            {
                var key = arg.TrimEnd('*');
                try
                {
                    var special = key.Split(':', 2);
                    // Through the dispatcher, like a click, so async work in the app comes back to this thread.
                    w.Dispatcher.Invoke(() => { switch (special[0])
                    {
                        case "search": w.OpenSearch(special[1].Replace('+', ' ')); break;
                        case "item": w.OpenItem(special[1]); break;
                        case "tag": w.OpenTag(special[1].Replace('+', ' ')); break;
                        case "path": w.OpenCategory(special[1]); break;
                        case "filters": w.Navigate(special[1]); Pump(1200); foreach (var b in Descendants(w).OfType<System.Windows.Controls.Primitives.ToggleButton>().Where(b => b.Name == "FilterToggle")) b.IsChecked = true; break;
                        // Switches the first tweak without applying it: shows the bar with the staged changes.
                        case "staged": w.Navigate(special[1]); Pump(1500); foreach (var i in Descendants(w).OfType<FrameworkElement>().Select(f => f.DataContext).OfType<Amethyst.App.Pages.TweakItem>().Distinct().Take(2)) i.Desired = !i.Desired; break;
                        case "collection": w.Navigate("library"); Pump(800); foreach (var b in Descendants(w).OfType<System.Windows.Controls.RadioButton>().Where(b => System.Windows.Automation.AutomationProperties.GetName(b) == special[1].Replace('+', ' '))) b.IsChecked = true; break;
                        // Runs a real, read-only scan and opens the page with its results. "scanning:page" is taken partway.
                        case "scan": w.Navigate(special[1]); _ = ScanRunner.StartAsync(); for (var n = 0; ScanRunner.Running && n < 120; n++) Pump(250); break;
                        case "scanning": w.Navigate(special[1]); Pump(1500); _ = ScanRunner.StartAsync(); Pump(150); break;
                        case "entry": w.Navigate("verify"); Pump(4000); Descendants(w).OfType<Amethyst.App.Pages.VerifyPage>().FirstOrDefault()?.ShowEntry(special[1].Replace('+', ' ') is var e && e.Contains(':') ? e : "t:" + e); break;
                        // A tab of the BIOS page, by its label. Use it with UISNAP_BIOS.
                        case "bios" when special.Length > 1: w.Navigate("bios"); Pump(1500); foreach (var b in Descendants(w).OfType<System.Windows.Controls.RadioButton>().Where(b => b.GroupName == "biosTabs" && Equals(b.Content, special[1].Replace('+', ' ')))) b.IsChecked = true; break;
                        // Presses a button by name and waits. Only for buttons that read, such as "press:drivercenter:Check for drivers".
                        case "press": var (on, what) = (special[1].Split(':')[0], special[1].Split(':')[1]); w.Navigate(on); Pump(2500); Descendants(w).OfType<System.Windows.Controls.Primitives.ButtonBase>().First(b => System.Windows.Automation.AutomationProperties.GetName(b) == what).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); if (what.Contains("drivers")) for (var n = 0; n < 160 && Amethyst.App.Pages.DriverCheck.Running; n++) Pump(250); Pump(800); break;
                        case "bottom": w.Navigate(special[1]); Pump(2500); foreach (var v in Descendants(w).OfType<System.Windows.Controls.ScrollViewer>()) v.ScrollToEnd(); break;
                        case "narrow": AppSettings.Current.SidebarCollapsed = false; w.ToggleSidebar(); w.Navigate(special[1]); break;
                        // The collapsed sidebar's menu for one category, as an image of its own: a popup isn't part of the window.
                        case "flyout": AppSettings.Current.SidebarCollapsed = false; w.ToggleSidebar(); Pump(300); foreach (var b in Descendants((DependencyObject)w.FindName("NavRail")).OfType<System.Windows.Controls.RadioButton>().Where(b => (string)b.Content == special[1])) b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); break;
                        case "groups": w.SidebarGroups(special[1] == "open"); w.Navigate("dashboard"); break;
                        default: w.Navigate(key); break;
                    } });
                    Pump(key.StartsWith("scanning") ? 60 : key is "gpudebloat" or "nvidia" or "verify" || key.StartsWith("net") || key.StartsWith("entry") ? 4000 : key == "monitor" ? 9000 : 1800);
                    if (arg.EndsWith('*')) { OpenFirstRow(w); Pump(500); }
                    Save(key.StartsWith("flyout:") ? (FrameworkElement)((System.Windows.Controls.Primitives.Popup)w.FindName("NavFlyout")).Child : (FrameworkElement)w.Content, Path.Combine(outDir, string.Concat(key.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_')) + ".png"));
                    Console.WriteLine("ok   " + key);
                }
                catch (Exception ex) { failed++; Console.WriteLine($"FAIL {key}: {ex.Message}"); }
            }
            w.Close();
            if (File.Exists(Log.CurrentFile)) // timings and anything that went wrong while the pages were open
                foreach (var line in File.ReadLines(Log.CurrentFile).Where(l => l.Contains("ERROR") || l.Contains("WARN") || l.Contains("Search:"))) Console.WriteLine("log  " + line);
        }
        finally
        {
            try { Directory.Delete(data, true); } catch (IOException) { }
        }
        return failed;
    }

    /// <summary>A made-up driver package with a build of it, to show NVIDIA Driver Builder with something in it. No NVIDIA file is used.</summary>
    private static void SampleDriver()
    {
        var source = new Amethyst.Core.Gpu.DriverSource { Id = "617.14-5a3b1e00", FileName = "sample-package.exe", Origin = "Sample", Sha256 = new string('0', 64), Signer = "Sample", Version = "617.14", Prepared = DateTime.Now };
        void Put(string path, string text, int kb = 1) { var f = Path.Combine(source.Folder, path); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text + new string(' ', kb * 1024)); }
        void Nvi(string folder, string name, string needs = "", int kb = 400) => Put($"{folder}\\{folder}.nvi", $"<nvi name=\"{name}\" version=\"1.0\"><dependencies>{(needs.Length > 0 ? $"<package type=\"requires\" package=\"{needs}\"/>" : "")}</dependencies></nvi>", kb);
        Put("setup.exe", ""); Put("NVI2\\NVI2.dll", "", 900); Put("Display.Driver\\NV_DISP.CAT", ""); Put("Display.Driver\\NVCPL\\panel.appx", "", 300);
        Put("Display.Driver\\nv_dispi.inf", "[Version]\nDriverVer = 09/17/2026, 32.0.16.1714\n[D.NTamd64.10.0...17134]\n%A% = S, PCI\\VEN_10DE&DEV_2C05\n");
        Put("setup.cfg", "<setup version=\"617.14\"><filter name=\"isDCHPackage\"/><install><sub-package name=\"Display.Driver\" disposition=\"critical\"/></install></setup>");
        Nvi("Display.Driver", "Display.Driver", kb: 9000); Nvi("PhysX", "Display.PhysX"); Nvi("HDAudio", "HDAudio.Driver"); Nvi("PPC", "USBC"); Nvi("NvApp", "Display.NvApp", kb: 3000); Nvi("ShadowPlay", "ShadowPlay", "Display.NvApp"); Nvi("FrameViewSDK", "FrameViewSdk"); Nvi("NvTelemetry", "NvTelemetry"); Nvi("NvSample", "NvSample");
        Json.Save(source.Folder + ".json", source);
        var package = Amethyst.Core.Gpu.NvidiaPackage.Analyse(source.Folder);
        new Amethyst.Core.Gpu.NvidiaBuilder((_, _) => new(true, "Sample", "")).Build(source, Amethyst.Core.Gpu.BuildPlan.FromPreset(package, Amethyst.Core.Gpu.BuildPreset.Minimal, new()), "sample");
    }

    /// <summary>A made-up firmware export, to show the BIOS pages with something in them. No BIOS is read.</summary>
    private static void SampleBios()
    {
        var n = 0;
        string Q(string name, string now, string? def, params string[] options) => $"Setup Question\t= {name}\r\nHelp String\t= Sample\r\nToken\t={++n:X}\t// Do NOT change this line\r\nOffset\t={n:X}\r\nWidth\t=01\r\n"
            + (def == null ? "" : $"BIOS Default\t=[{Array.IndexOf(options, def):00}]{def}\r\n") + "Options\t=" + string.Join("\r\n         ", options.Select((o, i) => $"{(o == now ? "*" : "")}[{i:00}]{o}" + (i == 0 ? "\t// Move \"*\" to the desired Option" : ""))) + "\r\n\r\n";
        var text = "HIICrc32= 1\r\n\r\n" + Q("Above 4G Decoding", "Disabled", "Disabled", "Disabled", "Enabled") + Q("Re-Size BAR Support", "Disabled", "Disabled", "Disabled", "Enabled", "Auto") + Q("CPPC", "Disabled", "Disabled", "Disabled", "Enabled", "Auto") + Q("CPPC Preferred Cores", "Disabled", "Auto", "Disabled", "Enabled", "Auto") + Q("IOMMU", "Disabled", "Auto", "Disabled", "Enabled", "Auto") + Q("Global C-state Control", "Auto", "Auto", "Disabled", "Enabled", "Auto") + Q("Memory Context Restore", "Auto", "Auto", "Disabled", "Enabled", "Auto")
                   + Q("Secure Boot", "Disabled", "Disabled", "Disabled", "Enabled") + Q("Core Performance Boost", "Auto", "Auto", "Disabled", "Auto") + Q("Sample setting", "Enabled", "Disabled", "Disabled", "Enabled") + Q("Another one", "Enabled", null, "Disabled", "Enabled");
        File.WriteAllText(Amethyst.Core.Bios.BiosStore.CurrentPath, text);
        Json.Save(Path.Combine(Amethyst.Core.Bios.BiosStore.Root, "current.json"), new Amethyst.Core.Bios.BiosSnapshotInfo { Id = "current", Created = DateTime.Now, Kind = "read", HiiCrc32 = "1" });
        var change = Amethyst.Core.Bios.BiosChange.For(Amethyst.Core.Bios.NvramScript.Parse(text).Settings[3], "Enabled", "Sample")!;
        Json.Save(Path.Combine(Amethyst.Core.Bios.BiosStore.RunsDir, "sample.json"), new Amethyst.Core.Bios.BiosApplyRecord { Id = "sample", Started = DateTime.Now.AddHours(-1), Finished = DateTime.Now.AddHours(-1), Source = "Sample", BackupId = "sample", HiiCrc32 = "1", Changes = [new() { Change = change, Status = Amethyst.Core.Bios.BiosChangeStatus.Written, Detail = "Sample" }] });
    }

    /// <summary>Made-up backups, history and snapshots in the throwaway folder, so those pages have something to show.</summary>
    private static void SampleData()
    {
        foreach (var (id, n) in new[] { "privacy.advertising-id", "explorer.widgets", "gaming.mouse-acceleration" }.Select((x, i) => (x, i)))
        {
            if (DefinitionCatalog.Default.Find(id) is not { } t) continue;
            BackupStore.AddIfMissing(id, new TweakBackup
            {
                Captured = DateTime.Now.AddDays(-n), AppVersion = AppInfo.Version, WindowsBuild = WindowsVersion.Build,
                Values = t.AllRegistryChanges().Select(c => new RegistrySnapshot { Path = c.Path, Name = c.Name, Existed = n != 1, Kind = "dword", Data = "1" }).ToList(),
            });
            OperationHistory.Add("Windows Optimization", $"{t.Category?.Title}: {t.Name}", n == 1 ? OperationOutcome.Partial : OperationOutcome.Success, n == 1 ? "Sample detail" : "");
        }
        var l = UserLibrary.Current;
        l.SetFavorite("explorer.dark-mode", true);
        l.SetFavorite("tool:game-mode", true);
        var c = l.AddCollection("My Gaming Setup");
        foreach (var id in new[] { "gaming.mouse-acceleration", "gaming.sticky-keys", "tool:net-latency" }) l.SetInCollection(c.Id, id, true);
        l.Touch("privacy.recall");
        l.AddSearch("ping");
        foreach (var page in new[] { "netdns", "services", "cat-gaming" }) l.TouchPage(page);
        ServiceBackups.AddIfMissing("MapsBroker", new ServiceBackup { Captured = DateTime.Now, Start = ServiceStart.AutomaticDelayed, DisplayName = "Downloaded Maps Manager", AppVersion = AppInfo.Version, WindowsBuild = WindowsVersion.Build });
        var folder = AppPaths.Sub("snapshots");
        for (var i = 0; i < 2; i++)
            Json.Save(Path.Combine(folder, $"sample-{i}.json"), new SystemSnapshot
            {
                Id = $"sample-{i}", Name = i == 0 ? "Before" : "After", Taken = DateTime.Now.AddHours(i - 2), AppVersion = AppInfo.Version, Windows = "Windows 11 (sample)", UptimeMinutes = 90,
                Metrics = [new("cpu", "Processor use", "%", 3.1 - i * 0.4, MetricBetter.Lower, 1.5), new("memory", "Memory in use", "MB", 9120 - i * 610, MetricBetter.Lower, 250), new("processes", "Running processes", "", 212 - i * 14, MetricBetter.Lower, 5), new("gateway", "Latency to the router", "ms", 0.6 + i * 0.1, MetricBetter.Lower, 1)],
                Config = new() { ["Startup app: Example"] = i == 0 ? "On" : "Off", ["Power plan"] = "Balanced" },
            });
    }

    private static void OpenFirstRow(DependencyObject root)
    {
        foreach (var b in Descendants(root).OfType<System.Windows.Controls.Primitives.ButtonBase>())
        {
            if (b is System.Windows.Controls.Primitives.ToggleButton t && t.Style == Application.Current.Resources["RowToggle"]) { t.IsChecked = true; return; }
            if (System.Windows.Automation.AutomationProperties.GetName(b).EndsWith(", details")) { b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); return; }
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject d)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            yield return c;
            foreach (var x in Descendants(c)) yield return x;
        }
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
