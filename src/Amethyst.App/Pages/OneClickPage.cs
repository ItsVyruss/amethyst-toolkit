using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using Amethyst.Core;
using Amethyst.Core.Bios;
using Amethyst.Core.Elevation;
using Amethyst.Core.Gpu;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.OneClick;
using Amethyst.Core.Playbooks;
using Amethyst.Core.SystemInfo;
using Amethyst.Core.Tweaks;
using Microsoft.Win32;

namespace Amethyst.App.Pages;

/// <summary>
/// The run in progress, kept outside the page: pages are rebuilt on every visit, and leaving the page mustn't
/// lose the run or let a second one start.
/// </summary>
public static class OneClickSession
{
    public static OneClickRun? Live { get; private set; }
    public static OneClickPlan? Plan { get; private set; }
    public static bool Running { get; private set; }
    public static double Progress { get; private set; }
    public static bool CancelRequested { get; private set; }
    /// <summary>Raised on the UI thread whenever the live run changes.</summary>
    public static event Action? Changed;

    public static async Task<OneClickRun?> RunAsync(MainWindow main, OneClickPlan plan, IReadOnlySet<string> chosen)
    {
        if (Running) return null;
        Running = true;
        CancelRequested = false;
        Progress = 0;
        Plan = plan;
        var dispatcher = main.Dispatcher;
        void Notify() => dispatcher.BeginInvoke(() => Changed?.Invoke());
        try
        {
            var runner = new OneClickRunner((job, needsAdmin, restorePoint, progress) => Jobs.RunAsync(main, job, needsAdmin, restorePoint, progress));
            Live = OneClickRunner.Prepare(plan, chosen);
            runner.StepChanged += _ => { Progress = runner.Progress; Notify(); };
            Notify();
            var run = await runner.ExecuteAsync(Live, plan, chosen);
            return run;
        }
        finally
        {
            Running = false;
            Notify();
        }
    }

    public static void Cancel()
    {
        if (!Running || Live == null) return;
        CancelRequested = true;
        OneClickRunner.RequestCancel(Live.RunId);
        Changed?.Invoke();
    }
}

/// <summary>
/// One-Click Optimization: reads the PC, proposes what Amethyst can do automatically, runs it in one go and
/// reports. It's an extra way in, not a replacement: every step runs through the same jobs the manual pages use,
/// and everything it does can be reviewed and undone there.
/// </summary>
public sealed class OneClickPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _body;
    private readonly Button _refresh;
    private OneClickPlan? _plan;
    private Detection? _info;
    private readonly HashSet<string> _chosen = [];
    private bool _loading;
    private string _view = "overview"; // overview | progress | report
    private OneClickRun? _report;

    private sealed record Detection(SystemSummary System, BiosHardware Hardware, GpuScanResult? Gpu, ScewinTool? Scewin, BiosSnapshotInfo? BiosRead,
        List<PlaybookEntry> Playbooks, int Applied, int Total, int Todo, List<OneClickRun> History, int GpuRuns);

    public OneClickPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("One-Click Optimization",
            "Amethyst reads this PC, proposes every supported optimization it can apply safely, runs them in one go and reports what happened. Every step uses the same engine as the manual pages, so you can review or undo any of it there.");
        _body = body;
        _refresh = Layout.Button("Refresh", "Secondary", async (_, _) => await LoadAsync(), "Read this PC again", "");
        actions.Children.Add(_refresh);
        actions.Children.Add(Layout.Button("History & Rollback", "Secondary", (_, _) => _main.Navigate("history"), "Everything Amethyst changed, with rollback"));
        Content = root;
        Loaded += async (_, _) =>
        {
            OneClickSession.Changed += OnSessionChanged;
            if (OneClickSession.Running) { _view = "progress"; Render(); }
            else await LoadAsync();
        };
        Unloaded += (_, _) => { OneClickSession.Changed -= OnSessionChanged; _redraw.Stop(); };
    }

    /// <summary>Progress can arrive many times a second (a playbook reports every action): redraw at most every 150 ms.</summary>
    private readonly System.Windows.Threading.DispatcherTimer _redraw = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private bool _redrawHooked;

    private void OnSessionChanged()
    {
        if (!OneClickSession.Running) return;
        _view = "progress";
        if (!_redrawHooked)
        {
            _redrawHooked = true;
            _redraw.Tick += (_, _) => { _redraw.Stop(); if (_view == "progress") Render(); };
        }
        if (!_redraw.IsEnabled) _redraw.Start();
    }

    // ---------- Detection and planning ----------

    private async Task LoadAsync()
    {
        if (_loading || OneClickSession.Running) return;
        _loading = true;
        _refresh.IsEnabled = false;
        _body.Children.Clear();
        _body.Children.Add(Layout.Empty("Reading this PC: hardware, Windows, GPU software, BIOS tools, playbooks and every tweak…", ""));
        try
        {
            var (plan, info) = await Task.Run(Detect);
            _plan = plan;
            _info = info;
            _chosen.Clear();
            foreach (var s in plan.Steps.Where(s => s.State == PlanState.Ready && s.DefaultOn)) _chosen.Add(s.Id);
            _main.SetStatus((info.Applied, info.Total, info.Todo));
            _view = "overview";
            Render();
        }
        catch (Exception ex)
        {
            Log.Error("One-Click detection", ex);
            _body.Children.Clear();
            _body.Children.Add(Layout.Notice("This PC couldn't be read: " + ex.Message + " Details are in the log. The manual pages still work.", Tone.Bad,
                Layout.Button("Try again", "Secondary", async (_, _) => await LoadAsync())));
        }
        finally
        {
            _loading = false;
            _refresh.IsEnabled = true;
        }
    }

    private static async Task<(OneClickPlan, Detection)> Detect()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var engine = new TweakEngine();
        var rows = MainWindow.TweakCategories().SelectMany(c => c.Tweaks).Select(t => (t, engine.Evaluate(t))).ToList();
        var (applied, total, todo, _) = TweakSelection.Count(rows);
        var playbooks = Safe(PlaybookLibrary.All, []);
        GpuScanResult? gpu = null;
        try { gpu = await GpuScanner.ScanAsync(); } catch (Exception ex) { Log.Warn("One-Click: GPU scan failed: " + ex.Message); }
        var scewin = Safe(Scewin.Locate, null);
        var biosRead = Safe(BiosStore.LoadCurrent, null);
        var biosInfo = Safe(() => BiosStore.CurrentInfo, null);
        var presets = Safe(BiosPresets.All, []);
        var hardware = BiosHardware.Current;
        var inputs = new OneClickInputs
        {
            Tweaks = rows,
            Playbooks = playbooks,
            PlaybookRuns = id => Safe(() => PlaybookExecutor.Runs(id), []),
            PlaybookActions = WillRun,
            Gpu = gpu,
            GpuBusy = Safe(GpuDebloater.IsBusy, false),
            Cleanup = OneClickPlanner.CleanupIds.Select(DefinitionCatalog.Default.Find).Where(t => t != null).Cast<Tweak>().ToList(),
            Hardware = hardware,
            Scewin = scewin,
            BiosRead = biosRead,
            BiosPresets = presets,
        };
        var plan = OneClickPlanner.Build(inputs);
        var info = new Detection(SystemInfoService.Collect(), hardware, gpu, scewin, biosInfo, playbooks, applied, total, todo,
            Safe(OneClickHistory.Runs, []), Safe(() => GpuDebloater.Runs().Count, 0));
        Log.Info($"One-Click: read this PC and planned {plan.Runnable.Count()} step(s) in {sw.ElapsedMilliseconds} ms");
        return (plan, info);
    }

    /// <summary>The actions a playbook would run with its saved options, as the Playbooks page counts them.</summary>
    private static IReadOnlyList<PlaybookAction>? WillRun(PlaybookEntry entry)
    {
        try
        {
            var parsed = PlaybookLibrary.Load(entry.Id, entry.ActiveVersion);
            var selected = new HashSet<string>(entry.SelectedOptions, StringComparer.OrdinalIgnoreCase);
            var disabled = new HashSet<string>(entry.DisabledActions);
            return parsed.Actions.Where(a => !disabled.Contains(a.Key) && PlaybookParser.Applies(a, selected, WindowsVersion.Build, out _)).ToList();
        }
        catch (Exception ex)
        {
            Log.Warn($"One-Click: can't read {entry.Title}: {ex.Message}");
            return null;
        }
    }

    private static T Safe<T>(Func<T> read, T fallback)
    {
        try { return read(); }
        catch (Exception ex) { Log.Warn("One-Click detection: " + ex.Message); return fallback; }
    }

    // ---------- Views ----------

    private void Render()
    {
        _body.Children.Clear();
        switch (_view)
        {
            case "progress": RenderProgress(); break;
            case "report" when _report != null: RenderReport(_report); break;
            default:
                if (_plan == null || _info == null) { _ = LoadAsync(); return; }
                RenderOverview(_plan, _info);
                break;
        }
    }

    private void RenderOverview(OneClickPlan plan, Detection info)
    {
        _body.Children.Add(Hero(plan));
        _body.Children.Add(Layout.Section("This PC"));
        _body.Children.Add(Readiness(plan, info));

        _body.Children.Add(Layout.Section("What Amethyst will do", Layout.Muted("Untick anything you'd rather leave. Nothing runs until you confirm.", 12)));
        var rows = new StackPanel();
        var steps = plan.Steps.OrderBy(s => s.Kind == OneClickStepKind.Verify ? 1 : 0).ToList();
        for (var i = 0; i < steps.Count; i++) rows.Children.Add(PlanRow(steps[i], i == steps.Count - 1));
        _body.Children.Add(Layout.Panel(rows));

        _body.Children.Add(Layout.Section("Left to their own pages", Layout.Muted("These change firmware or drivers, so each one is reviewed by hand.", 12)));
        var hand = new StackPanel();
        for (var i = 0; i < plan.HandOffs.Count; i++) hand.Children.Add(HandOffRow(plan.HandOffs[i], i == plan.HandOffs.Count - 1));
        _body.Children.Add(Layout.Panel(hand));

        _body.Children.Add(Layout.Section("Already applied on this PC"));
        _body.Children.Add(Applied(info));

        _body.Children.Add(Layout.Section("One-Click history"));
        _body.Children.Add(History(info.History));
        Motion.Reveal(_body, 120);
    }

    private Border Hero(OneClickPlan plan)
    {
        var runnable = plan.Runnable.Where(s => _chosen.Contains(s.Id)).ToList();
        var ready = plan.Runnable.ToList();
        var nothing = ready.Count == 0;
        var d = new DockPanel();
        var go = new Button
        {
            Style = (Style)FindResource("Primary"), Padding = new Thickness(28, 14, 28, 14), MinWidth = 240, VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = runnable.Count > 0,
            ToolTip = runnable.Count > 0 ? "You'll see the full list and confirm before anything changes." : "Nothing is selected to run.",
        };
        var label = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        label.Children.Add(new TextBlock { Text = "", Style = (Style)FindResource("Icon"), FontSize = 15, Margin = new Thickness(0, 1, 10, 0) });
        label.Children.Add(new TextBlock { Text = "OPTIMIZE EVERYTHING", FontSize = 15, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        go.Content = label;
        System.Windows.Automation.AutomationProperties.SetName(go, "Optimize everything");
        go.Click += async (_, _) => await StartAsync();
        DockPanel.SetDock(go, Dock.Right);
        d.Children.Add(go);

        var icon = new Border
        {
            Width = 48, Height = 48, CornerRadius = new CornerRadius(24), Margin = new Thickness(0, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center,
            Background = Layout.ToneBackground(nothing ? Tone.Ok : Tone.Accent),
            Child = new TextBlock { Text = nothing ? "" : "", Style = (Style)FindResource("Icon"), FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Layout.ToneBrush(nothing ? Tone.Ok : Tone.Accent) },
        };
        DockPanel.SetDock(icon, Dock.Left);
        d.Children.Add(icon);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 24, 0) };
        text.Children.Add(new TextBlock
        {
            Text = nothing ? "Everything One-Click covers is already in place." : $"{ready.Count} operation{(ready.Count == 1 ? "" : "s")} ready, {runnable.Count} selected.",
            FontFamily = (FontFamily)FindResource("Font.Display"), FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = Brushes2.Get("Text.Strong"), TextWrapping = TextWrapping.Wrap,
        });
        var admin = runnable.Any(s => s.NeedsAdmin);
        var notes = new List<string>();
        if (admin) notes.Add("Windows asks for administrator permission once");
        if (AppSettings.Current.CreateRestorePoints && runnable.Count > 0) notes.Add("a restore point is offered first");
        if (runnable.Count > 0) notes.Add("you can stop between steps");
        notes.Add("BIOS and driver installs are never touched");
        text.Children.Add(new TextBlock { Text = string.Join("  ·  ", notes), Foreground = Brushes2.Muted, FontSize = 12.5, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
        d.Children.Add(text);
        return new Border { Style = (Style)FindResource("Panel"), Padding = new Thickness(24, 22, 24, 22), Child = d, BorderBrush = Brushes2.Get(nothing ? "Border" : "Accent.Dim"), BorderThickness = new Thickness(1) };
    }

    private UIElement Readiness(OneClickPlan plan, Detection info)
    {
        var grid = new UniformGrid { Columns = 4, Margin = new Thickness(-6, 0, -6, 0) };
        grid.SizeChanged += (_, e) => grid.Columns = e.NewSize.Width < 760 ? 2 : 4;
        var sys = info.System;
        var hw = info.Hardware;
        grid.Children.Add(Tile("Hardware", sys.Cpu.Length > 0 ? sys.Cpu : "Unknown CPU", $"{sys.Cores} cores · {sys.Threads} threads · {sys.MemoryBytes / 1073741824.0:0} GB RAM", Tone.Ok, "sysinfo"));
        var winOk = WindowsVersion.Build >= 19041;
        grid.Children.Add(Tile("Windows", $"{(WindowsVersion.IsWindows11 ? "Windows 11" : "Windows 10")} {WindowsVersion.DisplayVersion}",
            winOk ? $"Build {WindowsVersion.Build} · supported" : $"Build {WindowsVersion.Build} · older than Amethyst is tested on", winOk ? Tone.Ok : Tone.Warn, "sysinfo"));
        var adapters = info.Gpu?.Adapters ?? [];
        var main = adapters.FirstOrDefault(a => a.Supported) ?? adapters.FirstOrDefault();
        grid.Children.Add(Tile("GPU driver", main == null ? "No GPU found" : main.Name,
            main == null ? (info.Gpu == null ? "couldn't be scanned" : "no display adapter reported") : $"Driver {main.DisplayVersion}{(main.Supported ? "" : " · not NVIDIA or AMD")}",
            main?.Supported == true ? Tone.Ok : Tone.Neutral, "gpudebloat"));
        grid.Children.Add(Tile("CPU platform", hw.CpuVendor.Length > 0 ? hw.CpuVendor : "Unknown", hw.CpuVendor is "AMD" or "Intel" ? "BIOS presets can match it" : "no platform presets", hw.CpuVendor is "AMD" or "Intel" ? Tone.Ok : Tone.Neutral, "sysinfo"));
        grid.Children.Add(Tile("Motherboard & BIOS", hw.Board.Length > 0 ? hw.Board : "Unknown board",
            $"{(hw.BiosVendor.Length > 0 ? hw.BiosVendor : "Unknown")} {hw.BiosVersion}{(hw.IsAmi ? " · AMI, SCEWIN-compatible" : " · not AMI")}".Trim(), hw.IsAmi ? Tone.Ok : Tone.Neutral, "bios"));
        var bios = plan.HandOffs.First(h => h.ManualPage == "bios");
        grid.Children.Add(Tile("SCEWIN profiles", bios.Status, info.BiosRead != null ? $"BIOS read {info.BiosRead.Created:d}" : "review on the BIOS page", info.Scewin?.Problem == null && hw.IsAmi ? Tone.Accent : Tone.Neutral, "bios"));
        var pb = plan.Steps.First(s => s.Kind == OneClickStepKind.Playbook);
        grid.Children.Add(Tile("Playbook", info.Playbooks.Count == 0 ? "None imported" : pb.State switch { PlanState.Ready => "Ready to apply", PlanState.AlreadyDone => "Applied", _ => "Choose on its page" },
            info.Playbooks.Count == 0 ? "import an .apbx to include it" : pb.Title.Replace("Apply ", ""), pb.State == PlanState.AlreadyDone ? Tone.Ok : pb.State == PlanState.Ready ? Tone.Accent : Tone.Neutral, "playbooks"));
        grid.Children.Add(Tile("Recommended tweaks", info.Todo == 0 ? "All applied" : $"{info.Todo} pending", $"{info.Applied} of {info.Total} tweaks in place", info.Todo == 0 ? Tone.Ok : Tone.Accent, "pending"));
        return grid;
    }

    private Button Tile(string label, string value, string caption, Tone tone, string page)
    {
        var sp = new StackPanel();
        var head = new DockPanel();
        var dot = new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Fill = Layout.ToneBrush(tone), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(dot, Dock.Right);
        head.Children.Add(dot);
        head.Children.Add(new TextBlock { Text = label, Foreground = Brushes2.Muted, FontSize = 12.5 });
        sp.Children.Add(head);
        sp.Children.Add(new TextBlock { Text = value, Margin = new Thickness(0, 6, 0, 0), FontFamily = (FontFamily)FindResource("Font.Display"), FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes2.Get("Text.Strong"), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = value });
        sp.Children.Add(new TextBlock { Text = caption, Foreground = Brushes2.Muted, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = caption });
        var b = new Button { Style = (Style)FindResource("TileButton"), Content = sp, Margin = new Thickness(6, 0, 6, 12) };
        System.Windows.Automation.AutomationProperties.SetName(b, $"{label}: {value}. {caption}");
        b.Click += (_, _) => _main.Navigate(page);
        return b;
    }

    private UIElement PlanRow(OneClickStep step, bool last)
    {
        var g = new Grid { Margin = new Thickness(16, 12, 12, 12) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var ready = step.State == PlanState.Ready;
        var cb = new CheckBox
        {
            IsChecked = ready && _chosen.Contains(step.Id), IsEnabled = ready,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 12, 0),
        };
        System.Windows.Automation.AutomationProperties.SetName(cb, "Include " + step.Title);
        cb.Click += (_, _) =>
        {
            if (cb.IsChecked == true) _chosen.Add(step.Id); else _chosen.Remove(step.Id);
            Render();
        };
        g.Children.Add(cb);

        var text = new StackPanel();
        var head = new WrapPanel();
        head.Children.Add(new TextBlock { Text = step.Title, Foreground = Brushes2.Get(ready ? "Text.Strong" : "Text.Muted"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        var (pill, tone) = step.State switch
        {
            PlanState.AlreadyDone => ("Already done", Tone.Ok),
            PlanState.Unavailable => ("Not available", Tone.Neutral),
            _ when !_chosen.Contains(step.Id) => ("Not selected", Tone.Neutral),
            _ => ("Will run", Tone.Accent),
        };
        head.Children.Add(Layout.Pill(pill, tone));
        if (ready && step.NeedsAdmin) head.Children.Add(Spaced(Layout.Pill("Admin", Tone.Neutral, "Runs with administrator rights")));
        if (ready && step.Kind != OneClickStepKind.Verify)
            head.Children.Add(Spaced(step.Reversible ? Layout.Pill("Can be undone", Tone.Ok, "Every change is backed up and can be undone on its page")
                : Layout.Pill("Partly irreversible", Tone.Warn, "Some of what this step does can't be undone")));
        text.Children.Add(head);
        text.Children.Add(new TextBlock { Text = step.Detail, Foreground = Brushes2.Muted, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        if (step.Reason != null) text.Children.Add(new TextBlock { Text = step.Reason, Foreground = Brushes2.Get("Text.Soft"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        foreach (var w in step.Warnings)
            text.Children.Add(new TextBlock { Text = w, Foreground = Brushes2.Warn, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        if (step.Items.Count > 0) text.Children.Add(ItemsToggle(step.Items));
        Grid.SetColumn(text, 1);
        g.Children.Add(text);

        if (step.Kind != OneClickStepKind.Verify)
        {
            var open = Layout.Button("Open page", "Ghost", (_, _) => _main.Navigate(step.ManualPage), "Do this by hand, or undo it, on its own page");
            open.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(open, 2);
            g.Children.Add(open);
        }
        return new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Child = g };
    }

    private static FrameworkElement Spaced(FrameworkElement e)
    {
        e.Margin = new Thickness(6, 0, 0, 0);
        return e;
    }

    /// <summary>"Show N items" that expands to the list, so long lists don't push the page down.</summary>
    private UIElement ItemsToggle(List<string> items)
    {
        var host = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        var list = new TextBlock { Text = string.Join("\n", items), FontSize = 12, Foreground = Brushes2.Get("Text.Soft"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 0) };
        var toggle = new Button { Style = (Style)FindResource("Link"), Content = $"Show {items.Count} item{(items.Count == 1 ? "" : "s")}", HorizontalAlignment = HorizontalAlignment.Left };
        toggle.Click += (_, _) =>
        {
            var show = list.Visibility != Visibility.Visible;
            list.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            toggle.Content = show ? "Hide items" : $"Show {items.Count} item{(items.Count == 1 ? "" : "s")}";
        };
        host.Children.Add(toggle);
        host.Children.Add(list);
        return host;
    }

    private UIElement HandOffRow(OneClickHandOff h, bool last)
    {
        var d = new DockPanel { Margin = new Thickness(16, 12, 12, 12) };
        var open = Layout.Button("Open page", "Secondary", (_, _) =>
        {
            _main.Navigate(h.ManualPage);
            if (h.ManualPage == "bios" && h.ItemId != null) (_main.PageHost.Content as ScewinPage)?.ShowPreset(h.ItemId);
        });
        open.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(open, Dock.Right);
        d.Children.Add(open);
        var text = new StackPanel();
        var head = new TextBlock { TextWrapping = TextWrapping.Wrap };
        head.Inlines.Add(new Run(h.Title) { Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold });
        head.Inlines.Add(new Run("   " + h.Status) { Foreground = Brushes2.Accent, FontSize = 12.5 });
        text.Children.Add(head);
        text.Children.Add(new TextBlock { Text = h.Reason, Foreground = Brushes2.Muted, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        d.Children.Add(text);
        return new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Child = d };
    }

    private UIElement Applied(Detection info)
    {
        var rows = new StackPanel();
        rows.Children.Add(Layout.Row("Tweaks", $"{info.Applied} of {info.Total} applied{(info.Todo > 0 ? $", {info.Todo} recommended still pending" : ", every recommended one included")}"));
        var runs = info.Playbooks.Select(p => (p, Run: Safe(() => PlaybookExecutor.Runs(p.Id).FirstOrDefault(r => !r.RolledBack), null))).Where(x => x.Run != null).ToList();
        rows.Children.Add(Layout.Row("Playbooks", runs.Count == 0 ? "None applied" : string.Join("; ", runs.Select(x => $"{x.p.Title} v{x.Run!.Version} on {x.Run.Finished:g}"))));
        rows.Children.Add(Layout.Row("GPU software changes", info.GpuRuns == 0 ? "None" : $"{info.GpuRuns} run{(info.GpuRuns == 1 ? "" : "s")}, restorable on the GPU Driver Debloat page"));
        var last = info.History.FirstOrDefault();
        rows.Children.Add(Layout.Row("Last One-Click run", last == null ? "Never" : $"{last.Started:g}: {last.Summary}", last: true));
        return Layout.Panel(rows);
    }

    private UIElement History(List<OneClickRun> runs)
    {
        if (runs.Count == 0) return Layout.Panel(Layout.Muted("No runs yet. Each run's full report is kept here.", 12.5), new Thickness(16, 14, 16, 14));
        var list = new StackPanel();
        var shown = runs.Take(10).ToList();
        for (var i = 0; i < shown.Count; i++)
        {
            var r = shown[i];
            var d = new DockPanel { Margin = new Thickness(16, 10, 12, 10) };
            var open = Layout.Button("View report", "Ghost", (_, _) => ShowReport(r));
            DockPanel.SetDock(open, Dock.Right);
            d.Children.Add(open);
            var pill = Layout.Pill(OutcomeText(r.Overall), OutcomeTone(r.Overall));
            pill.VerticalAlignment = VerticalAlignment.Center;
            pill.Margin = new Thickness(0, 0, 12, 0);
            DockPanel.SetDock(pill, Dock.Left);
            d.Children.Add(pill);
            d.Children.Add(new TextBlock { Text = $"{r.Started:g}  ·  {r.Summary}", Foreground = Brushes2.Get("Text.Strong"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            list.Children.Add(new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, i == shown.Count - 1 ? 0 : 1), Child = d });
        }
        return Layout.Panel(list);
    }

    // ---------- Running ----------

    private async Task StartAsync()
    {
        if (_plan == null || OneClickSession.Running) return;
        var plan = _plan;
        var chosen = plan.Runnable.Where(s => _chosen.Contains(s.Id)).ToList();
        if (chosen.Count == 0) { Dialog.Show(_main, "Nothing selected", "Tick at least one operation to run."); return; }
        if (chosen.Any(s => s.Kind == OneClickStepKind.GpuDebloat) && GpuDebloater.IsBusy())
        {
            Dialog.Show(_main, "Another GPU operation is running", "Wait for it to finish, then try again.", DialogKind.Info);
            return;
        }
        var lines = new List<string>();
        foreach (var s in chosen)
        {
            lines.Add($"{s.Title}{(s.Items.Count > 0 ? $" ({s.Items.Count})" : "")}");
            lines.AddRange(s.Warnings.Select(w => "   " + w));
        }
        if (_chosen.Contains("verify")) lines.Add("Then every change is read back and reported.");
        lines.Add("BIOS settings, driver installs and NVIDIA profiles are not changed.");
        var irreversible = chosen.Where(s => !s.Reversible).ToList();
        var message = (chosen.Any(s => s.NeedsAdmin) ? "Windows will ask for administrator permission once. " : "")
                      + "Steps run in this order. You can stop between steps; a step that has started always finishes.";
        if (!Dialog.Confirm(_main, $"Run {chosen.Count} operation{(chosen.Count == 1 ? "" : "s")}?", message, "Optimize everything",
                irreversible.Count > 0 ? DialogKind.Warning : DialogKind.Question, lines,
                acknowledge: irreversible.Count > 0 ? $"I understand that parts of {string.Join(" and ", irreversible.Select(s => s.Title))} can't be undone" : null)) return;

        _view = "progress";
        Render();
        var run = await OneClickSession.RunAsync(_main, plan, _chosen.ToHashSet());
        _main.RefreshNotifications();
        if (run == null) { await LoadAsync(); return; }
        _report = run;
        if (IsLoaded) ShowReport(run);
        await RefreshStatusAsync();
    }

    /// <summary>The top bar and Pending Changes badge read the PC again, so every view agrees with what just ran.</summary>
    private async Task RefreshStatusAsync()
    {
        try
        {
            var engine = new TweakEngine();
            var counts = await Task.Run(() => TweakSelection.Count(MainWindow.TweakCategories().SelectMany(c => c.Tweaks).Select(t => (t, engine.Evaluate(t)))));
            _main.SetStatus((counts.Applied, counts.Total, counts.Todo));
        }
        catch (Exception ex) { Log.Warn("One-Click: status refresh: " + ex.Message); }
    }

    private void RenderProgress()
    {
        var run = OneClickSession.Live;
        if (run == null) { _view = "overview"; Render(); return; }
        var running = OneClickSession.Running;
        var head = new DockPanel();
        if (running)
        {
            var cancel = Layout.Button(OneClickSession.CancelRequested ? "Stopping after this step…" : "Stop after this step", "Secondary", (_, _) => OneClickSession.Cancel(),
                "The step that's running finishes; the rest are skipped and reported.");
            cancel.IsEnabled = !OneClickSession.CancelRequested;
            DockPanel.SetDock(cancel, Dock.Right);
            head.Children.Add(cancel);
        }
        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var current = run.Steps.FirstOrDefault(s => s.Outcome == StepOutcome.Running);
        title.Children.Add(new TextBlock
        {
            Text = running ? "Optimizing…" : "Finished", FontFamily = (FontFamily)FindResource("Font.Display"), FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = Brushes2.Get("Text.Strong"),
        });
        title.Children.Add(new TextBlock
        {
            Text = current != null ? current.Message : running ? "Waiting for Windows (administrator permission, restore point)…" : run.Summary,
            Foreground = Brushes2.Muted, FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
        });
        head.Children.Add(title);
        var panel = new StackPanel();
        panel.Children.Add(head);
        var done = run.Steps.Count(s => s.Outcome is not (StepOutcome.Pending or StepOutcome.Running));
        var bar = new ProgressBar { Maximum = Math.Max(run.Steps.Count, 1), Height = 6, Margin = new Thickness(0, 14, 0, 0) };
        bar.Value = done;
        panel.Children.Add(bar);
        panel.Children.Add(new TextBlock
        {
            Text = $"{run.Count(StepOutcome.Completed) + run.Count(StepOutcome.Partial)} completed  ·  {run.Count(StepOutcome.Failed)} failed  ·  {run.Count(StepOutcome.Skipped)} skipped  ·  {run.Steps.Count(s => s.Outcome is StepOutcome.Pending or StepOutcome.Running)} pending"
                   + (run.Count(StepOutcome.Cancelled) > 0 ? $"  ·  {run.Count(StepOutcome.Cancelled)} cancelled" : ""),
            Foreground = Brushes2.Muted, FontSize = 12, Margin = new Thickness(0, 8, 0, 0),
        });
        _body.Children.Add(new Border { Style = (Style)FindResource("Panel"), Padding = new Thickness(22, 20, 22, 20), Child = panel });

        _body.Children.Add(Layout.Section("Steps"));
        var rows = new StackPanel();
        for (var i = 0; i < run.Steps.Count; i++) rows.Children.Add(StepRow(run.Steps[i], i == run.Steps.Count - 1, details: false));
        _body.Children.Add(Layout.Panel(rows));
        _body.Children.Add(Layout.Muted("You can use the rest of Amethyst while this runs. Come back here to see progress.", 12));
    }

    private UIElement StepRow(OneClickStepRecord s, bool last, bool details)
    {
        var g = new Grid { Margin = new Thickness(16, 11, 12, 11) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var (glyph, tone) = s.Outcome switch
        {
            StepOutcome.Completed => ("", Tone.Ok),
            StepOutcome.Partial => ("", Tone.Warn),
            StepOutcome.Failed => ("", Tone.Bad),
            StepOutcome.Running => ("", Tone.Accent),
            StepOutcome.Cancelled => ("", Tone.Neutral),
            StepOutcome.Skipped => ("", Tone.Neutral),
            _ => ("", Tone.Neutral),
        };
        var icon = new TextBlock { Text = glyph, Style = (Style)FindResource("Icon"), Foreground = Layout.ToneBrush(tone), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        if (s.Outcome == StepOutcome.Running) Motion.SetSpin(icon, true);
        g.Children.Add(icon);
        var text = new StackPanel();
        var head = new WrapPanel();
        head.Children.Add(new TextBlock { Text = s.Title, Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(Layout.Pill(StepText(s.Outcome), tone));
        text.Children.Add(head);
        if (s.Message.Length > 0) text.Children.Add(new TextBlock { Text = s.Message, Foreground = Brushes2.Muted, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        if (details && s.Items.Count > 0)
        {
            var failed = s.Items.Where(i => !i.Success).ToList();
            foreach (var f in failed.Take(20))
                text.Children.Add(new TextBlock { Text = $"{f.Name}{(f.Message.Length > 0 ? ": " + f.Message : "")}", Foreground = Brushes2.Warn, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            if (failed.Count > 20) text.Children.Add(Layout.Muted($"…and {failed.Count - 20} more in the exported report.", 12));
            var ok = s.Items.Where(i => i.Success).Select(i => i.Message.Length > 0 ? $"{i.Name}: {i.Message}" : i.Name).ToList();
            if (ok.Count > 0) text.Children.Add(ItemsToggle(ok));
        }
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        if (details && s.Kind != OneClickStepKind.Verify && s.Outcome is StepOutcome.Completed or StepOutcome.Partial or StepOutcome.Failed)
        {
            var open = Layout.Button(s.Kind is OneClickStepKind.Playbook or OneClickStepKind.GpuDebloat or OneClickStepKind.Tweaks ? "Review or undo" : "Open page", "Ghost",
                (_, _) => _main.Navigate(s.ManualPage), "Open the page this step belongs to");
            open.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(open, 2);
            g.Children.Add(open);
        }
        return new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Child = g };
    }

    // ---------- Report ----------

    private void ShowReport(OneClickRun run)
    {
        _report = run;
        _view = "report";
        Render();
    }

    private void RenderReport(OneClickRun run)
    {
        var d = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(Layout.Button("Export report", "Secondary", (_, _) => Export(run), "Save the full report as a text file", ""));
        buttons.Children.Add(Layout.Button("Back to overview", "Primary", async (_, _) => await LoadAsync()));
        DockPanel.SetDock(buttons, Dock.Right);
        d.Children.Add(buttons);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 24, 0) };
        var head = new WrapPanel();
        head.Children.Add(new TextBlock
        {
            Text = run.Overall switch
            {
                OperationOutcome.Success => "Optimization complete",
                OperationOutcome.Partial => "Optimization partly complete",
                OperationOutcome.Cancelled => "Optimization stopped",
                _ => "Optimization didn't complete",
            },
            FontFamily = (FontFamily)FindResource("Font.Display"), FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = Brushes2.Get("Text.Strong"), Margin = new Thickness(0, 0, 12, 0),
        });
        head.Children.Add(Layout.Pill(OutcomeText(run.Overall), OutcomeTone(run.Overall)));
        text.Children.Add(head);
        text.Children.Add(new TextBlock { Text = $"{run.Started:g}  ·  {run.Summary}", Foreground = Brushes2.Muted, FontSize = 12.5, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
        if (run.RestorePoint != null) text.Children.Add(new TextBlock { Text = run.RestorePoint, Foreground = Brushes2.Muted, FontSize = 12, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap });
        d.Children.Add(text);
        _body.Children.Add(new Border { Style = (Style)FindResource("Panel"), Padding = new Thickness(22, 20, 22, 20), Child = d });

        if (run.Error != null) _body.Children.Add(Spaced2(Layout.Notice(run.Error, Tone.Bad)));
        if (run.FollowUps.Count > 0)
            _body.Children.Add(Spaced2(Layout.Notice(string.Join("\n", run.FollowUps.Take(8)) + (run.FollowUps.Count > 8 ? $"\n…and {run.FollowUps.Count - 8} more in the exported report." : ""), Tone.Warn)));

        _body.Children.Add(Layout.Section("Steps"));
        var rows = new StackPanel();
        for (var i = 0; i < run.Steps.Count; i++) rows.Children.Add(StepRow(run.Steps[i], i == run.Steps.Count - 1, details: true));
        _body.Children.Add(Layout.Panel(rows));
        _body.Children.Add(Layout.Muted("Everything above was done through the same tweak engine, playbook executor and GPU debloater as the manual pages. Undo tweaks on their pages, roll back the playbook on the Playbooks page, and restore GPU components on the GPU Driver Debloat page.", 12));
        Motion.Reveal(_body, 120);
    }

    private static FrameworkElement Spaced2(FrameworkElement e)
    {
        e.Margin = new Thickness(0, 12, 0, 0);
        return e;
    }

    private void Export(OneClickRun run)
    {
        var dlg = new SaveFileDialog { Filter = "Text file (*.txt)|*.txt", FileName = $"Amethyst One-Click report {run.Started:yyyy-MM-dd HHmm}.txt" };
        if (dlg.ShowDialog(_main) != true) return;
        try { File.WriteAllText(dlg.FileName, OneClickHistory.Report(run)); }
        catch (Exception ex) { Dialog.Show(_main, "Couldn't save the report", ex.Message, DialogKind.Error); }
    }

    private static string StepText(StepOutcome o) => o switch
    {
        StepOutcome.Completed => "Completed",
        StepOutcome.Partial => "Partly completed",
        StepOutcome.Failed => "Failed",
        StepOutcome.Running => "Running",
        StepOutcome.Cancelled => "Cancelled",
        StepOutcome.Skipped => "Skipped",
        _ => "Pending",
    };

    private static string OutcomeText(OperationOutcome o) => o switch
    {
        OperationOutcome.Success => "Completed",
        OperationOutcome.Partial => "Partly completed",
        OperationOutcome.Cancelled => "Stopped",
        _ => "Failed",
    };

    private static Tone OutcomeTone(OperationOutcome o) => o switch
    {
        OperationOutcome.Success => Tone.Ok,
        OperationOutcome.Partial or OperationOutcome.Cancelled => Tone.Warn,
        _ => Tone.Bad,
    };
}
