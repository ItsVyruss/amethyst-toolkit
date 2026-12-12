using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Amethyst.Core;
using Amethyst.Core.Elevation;
using Amethyst.Core.Gpu;
using Amethyst.Core.Infrastructure;

namespace Amethyst.App.Pages;

/// <summary>
/// GPU Driver Debloater: removes optional NVIDIA and AMD software from the installed driver, or downloads a
/// fresh driver from the vendor, leaves the unwanted parts out and installs it. Both sections share the scan,
/// the component catalog, the presets and the saved choices.
/// </summary>
public sealed class GpuDebloaterPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _gpuInfo = new();
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
    private readonly StackPanel _content = new() { Margin = new Thickness(0, 14, 0, 0) };
    private readonly StackPanel _status = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 18, 0, 0) };
    private readonly Button _scanButton;

    private GpuScanResult? _scan;
    private GpuVendor? _vendor;
    private string _tab = "installed";
    private bool _scanning;
    private static bool _busy;
    private readonly HashSet<string> _selected = [];
    private List<DriverRelease>? _releases;
    private DriverRelease? _release;
    private CancellationTokenSource? _cancel;

    private static GpuDebloatPreferences Prefs => AppSettings.Current.GpuDebloat;

    public GpuDebloaterPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("GPU Driver Debloater",
            "Remove optional NVIDIA and AMD software from your installed driver, or install a fresh driver without it. The driver itself is always kept, and every reversible change can be restored here.");
        _scanButton = Layout.Button("Scan system", "Primary", async (_, _) => await ScanAsync(), "Reads installed GPU software, services, scheduled tasks and startup entries. Changes nothing.");
        actions.Children.Add(_scanButton);
        Content = root;
        body.Children.Add(Layout.Section("GPU", 0));
        body.Children.Add(_gpuInfo);
        body.Children.Add(_tabs);
        body.Children.Add(_content);
        body.Children.Add(_status);
        RenderGpuInfo();
        RenderTabs();
        RenderTab();
        Loaded += async (_, _) => { if (_scan == null && !_scanning) await ScanAsync(); };
    }

    // ---------- Scan ----------

    private async Task ScanAsync()
    {
        if (_scanning) return;
        _scanning = true;
        _scanButton.IsEnabled = false;
        RenderGpuInfo();
        try
        {
            var sw = Stopwatch.StartNew();
            _scan = await Task.Run(() => GpuScanner.ScanAsync());
            Log.Info($"GPU scan: {_scan.Adapters.Count} adapter(s), {_scan.Installations.Sum(i => i.Components.Count)} component(s) in {sw.ElapsedMilliseconds} ms");
            if (_vendor == null || _scan.Installations.All(i => i.Vendor != _vendor))
                _vendor = _scan.Installations.FirstOrDefault(i => i.Adapters.Count > 0)?.Vendor ?? _scan.Installations.FirstOrDefault()?.Vendor;
            ApplyPreset(Prefs.Preset);
        }
        catch (Exception ex)
        {
            Log.Error("GPU scan", ex);
            Dialog.Show(_main, "The scan didn't finish", ex.Message, DialogKind.Error);
        }
        finally
        {
            _scanning = false;
            _scanButton.IsEnabled = !_busy;
            RenderGpuInfo();
            RenderTab();
        }
    }

    private GpuInstallation? Install => _scan?.Installations.FirstOrDefault(i => i.Vendor == _vendor);
    private GpuAdapter? Adapter => Install?.Adapters.FirstOrDefault();

    private void RenderGpuInfo()
    {
        _gpuInfo.Children.Clear();
        var rows = new StackPanel();
        if (_scan == null)
        {
            rows.Children.Add(Layout.Row("Scan status", _scanning ? "Scanning…" : "Not scanned yet", last: true));
            _gpuInfo.Children.Add(Layout.Panel(rows));
            return;
        }
        var supported = _scan.Installations;
        if (supported.Count > 1)
        {
            // Several vendors' software (e.g. a laptop with AMD graphics in the CPU and an NVIDIA GPU): pick one to manage.
            var g = new Grid { Margin = new Thickness(16, 7, 16, 7) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(new TextBlock { Text = "Installation to manage", Foreground = Brushes2.Muted, VerticalAlignment = VerticalAlignment.Center });
            var combo = new ComboBox { Width = 320, HorizontalAlignment = HorizontalAlignment.Left, ItemsSource = supported.Select(i => $"{i.Title}: {i.Adapters.FirstOrDefault()?.Name ?? "software only, no GPU present"}").ToList(), SelectedIndex = supported.FindIndex(i => i.Vendor == _vendor) };
            combo.SelectionChanged += (_, _) =>
            {
                _vendor = supported[combo.SelectedIndex].Vendor;
                _releases = null; _release = null;
                ApplyPreset(Prefs.Preset);
                RenderGpuInfo(); RenderTab();
            };
            Grid.SetColumn(combo, 1);
            g.Children.Add(combo);
            rows.Children.Add(new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, 1), Child = g });
        }
        var a = Adapter;
        if (Install == null)
        {
            var other = _scan.Adapters.FirstOrDefault();
            rows.Children.Add(Layout.Row("GPU", other == null ? "No display adapter found" : $"{other.Name} (not NVIDIA or AMD)"));
            rows.Children.Add(Layout.Row("Scan status", "No NVIDIA or AMD graphics or software found. Nothing to do here.", last: true, valueBrush: Brushes2.Muted));
        }
        else
        {
            rows.Children.Add(Layout.Row("Manufacturer", Install.Vendor == GpuVendor.Nvidia ? "NVIDIA" : "AMD"));
            rows.Children.Add(Layout.Row("Model", a?.Name ?? "No GPU present (software only)"));
            rows.Children.Add(Layout.Row("Driver version", a == null ? "None" : a.VendorDriverVersion != null ? $"{a.VendorDriverVersion}  (Windows reports {a.WindowsDriverVersion})" : a.WindowsDriverVersion));
            var count = Install.Components.Count;
            var problems = _scan.Problems.Count > 0 ? $"  ·  {_scan.Problems.Count} source(s) couldn't be read" : "";
            rows.Children.Add(Layout.Row("Scan status", $"Scanned {_scan.Scanned:t}: {count} component(s) found{problems}", last: true, valueBrush: _scan.Problems.Count > 0 ? Brushes2.Warn : null));
            if (_scan.Problems.Count > 0) rows.ToolTip = string.Join("\n", _scan.Problems);
        }
        _gpuInfo.Children.Add(Layout.Panel(rows));
    }

    // ---------- Tabs ----------

    private void RenderTabs()
    {
        _tabs.Children.Clear();
        foreach (var (key, label) in new[] { ("installed", "Installed driver"), ("fresh", "Fresh driver installation"), ("restore", "Restore") })
        {
            var rb = new RadioButton { Content = label, Style = (Style)FindResource("PageTab"), GroupName = "gpuTabs", IsChecked = key == _tab };
            rb.Checked += (_, _) => { _tab = key; RenderTab(); };
            _tabs.Children.Add(rb);
        }
    }

    private void RenderTab()
    {
        _content.Children.Clear();
        try
        {
            switch (_tab)
            {
                case "installed": RenderInstalled(); break;
                case "fresh": RenderFresh(); break;
                default: RenderRestore(); break;
            }
            Motion.Reveal(_content, 120);
        }
        catch (Exception ex)
        {
            Log.Error("GPU page", ex);
            _content.Children.Add(new TextBlock { Text = "This section couldn't be shown: " + ex.Message, Foreground = Brushes2.Bad, TextWrapping = TextWrapping.Wrap });
        }
    }

    // ---------- Presets and selection ----------

    private void ApplyPreset(string preset)
    {
        Prefs.Preset = preset;
        AppSettings.Current.Save();
        _selected.Clear();
        if (Install == null) return;
        foreach (var c in Install.Components.Where(c => c.Selectable))
            if (preset == "custom" ? Prefs.Custom.Contains(c.Id) : GpuCatalog.InPreset(c.Preset, preset)) _selected.Add(c.Id);
    }

    private void Toggle(GpuComponent c, bool on)
    {
        if (on) _selected.Add(c.Id); else _selected.Remove(c.Id);
        if (Prefs.Preset != "custom")
        {
            Prefs.Preset = "custom";
            // Custom starts from what the preset had selected.
        }
        Prefs.Custom = _selected.ToList();
        AppSettings.Current.Save();
        RenderTab();
    }

    private static readonly (string Key, string Label, string Help)[] Presets =
    [
        ("recommended", "Recommended", "Turns off telemetry, crash reporting, update checks and leftover installer files. Keeps the companion app, overlay and recording."),
        ("minimal", "Minimal", "Everything in Recommended, plus the companion app, overlay, recording and their background parts. Leaves the driver and its control panel."),
        ("custom", "Custom", "Choose each component yourself."),
    ];

    private UIElement PresetBar()
    {
        var sp = new StackPanel();
        var chips = new WrapPanel();
        foreach (var (key, label, _) in Presets)
        {
            var rb = new RadioButton { Style = (Style)FindResource("FilterChip"), GroupName = "gpuPreset", Content = label, IsChecked = Prefs.Preset == key };
            rb.Checked += (_, _) => { ApplyPreset(key); RenderTab(); };
            chips.Children.Add(rb);
        }
        sp.Children.Add(chips);
        sp.Children.Add(Layout.Muted(Presets.First(p => p.Key == Prefs.Preset).Help, 12));
        return sp;
    }

    // ---------- Installed driver ----------

    private void RenderInstalled()
    {
        if (_scan == null) { _content.Children.Add(Layout.Muted(_scanning ? "Scanning…" : "Scan your system to see what's installed.")); return; }
        var install = Install;
        if (install == null) { _content.Children.Add(Layout.Muted("No NVIDIA or AMD graphics software was found on this PC.")); return; }

        _content.Children.Add(Layout.Section("Preset", 0));
        _content.Children.Add(PresetBar());

        var bar = new DockPanel { Margin = new Thickness(0, 16, 0, 8) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Layout.Button("Select all optional", "Ghost", (_, _) =>
        {
            foreach (var c in install.Components.Where(c => c.Selectable)) _selected.Add(c.Id);
            Prefs.Preset = "custom"; Prefs.Custom = _selected.ToList(); AppSettings.Current.Save(); RenderTab();
        }, "Selects every component that can be removed or disabled. Essential components are never selected."));
        buttons.Children.Add(Layout.Button("Deselect all", "Ghost", (_, _) =>
        {
            _selected.Clear(); Prefs.Preset = "custom"; Prefs.Custom = []; AppSettings.Current.Save(); RenderTab();
        }));
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        bar.Children.Add(new TextBlock { Text = "Components", Style = (Style)FindResource("SectionTitle"), VerticalAlignment = VerticalAlignment.Center });
        _content.Children.Add(bar);

        foreach (var (cat, title, help) in new[]
                 {
                     (ComponentCategory.Optional, "Optional software", "Extra GPU software and features. Removed with the vendor's own uninstaller; that can't be undone here (reinstall the driver or app to get it back)."),
                     (ComponentCategory.Background, "Background components", "Services, scheduled tasks, startup entries, telemetry settings and leftover files. Disabling is reversible; deleted files are not."),
                     (ComponentCategory.Essential, "Essential", "Needed for the GPU to work. Protected: they can't be selected."),
                 })
        {
            var items = install.Components.Where(c => c.Category == cat).OrderBy(c => !c.Selectable).ThenBy(c => c.Name).ToList();
            if (items.Count == 0) continue;
            var head = new TextBlock { Style = (Style)FindResource("Eyebrow"), Margin = new Thickness(0, 14, 0, 2) };
            head.Inlines.Add(new System.Windows.Documents.Run(title.ToUpperInvariant()));
            head.Inlines.Add(new System.Windows.Documents.Run($"   {items.Count}") { Foreground = Brushes2.Muted });
            _content.Children.Add(head);
            _content.Children.Add(Layout.Muted(help, 11.5));
            var list = new StackPanel();
            for (var i = 0; i < items.Count; i++) list.Children.Add(ComponentRow(items[i], i == items.Count - 1));
            var panel = Layout.Panel(list);
            panel.Margin = new Thickness(0, 6, 0, 0);
            if (cat == ComponentCategory.Essential)
            {
                var toggle = new ToggleButton { Style = (Style)FindResource("DetailsToggle"), Content = "Show essential components", Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
                panel.Visibility = Visibility.Collapsed;
                toggle.Click += (_, _) => panel.Visibility = toggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                _content.Children.Add(toggle);
            }
            _content.Children.Add(panel);
        }

        // Apply
        var chosen = install.Components.Where(c => _selected.Contains(c.Id) && c.Selectable).ToList();
        var apply = new DockPanel { Margin = new Thickness(0, 18, 0, 0) };
        var applyButton = Layout.Button("Apply changes", "Primary", async (_, _) => await ApplyAsync(chosen), "Shows exactly what will change before anything is done.");
        applyButton.IsEnabled = chosen.Count > 0 && !_busy;
        DockPanel.SetDock(applyButton, Dock.Right);
        apply.Children.Add(applyButton);
        var reversible = chosen.Count(c => c.Reversible);
        apply.Children.Add(new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
            Text = chosen.Count == 0 ? "Nothing selected." : $"{chosen.Count} selected: {reversible} reversible, {chosen.Count - reversible} can't be undone.",
            Foreground = chosen.Count - reversible > 0 ? Brushes2.Warn : Brushes2.Get("Text"),
        });
        _content.Children.Add(apply);
    }

    private Border ComponentRow(GpuComponent c, bool last)
    {
        var g = new Grid { Margin = new Thickness(12, 9, 14, 9) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (c.Selectable)
        {
            var cb = new CheckBox { IsChecked = _selected.Contains(c.Id), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0), IsEnabled = !_busy };
            System.Windows.Automation.AutomationProperties.SetName(cb, c.Name);
            cb.Click += (_, _) => Toggle(c, cb.IsChecked == true);
            g.Children.Add(cb);
        }
        else
        {
            g.Children.Add(new TextBlock { Text = c.Category == ComponentCategory.Essential ? "" : c.AlreadyDone ? "" : "", Style = (Style)FindResource("Icon"), FontSize = 12,
                Foreground = c.AlreadyDone ? Brushes2.Ok : Brushes2.Muted, Margin = new Thickness(2, 3, 0, 0),
                ToolTip = c.AlreadyDone ? "Already off" : c.KeptReason ?? "Kept" });
        }

        var text = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
        var name = new TextBlock { TextWrapping = TextWrapping.Wrap };
        name.Inlines.Add(new System.Windows.Documents.Run(c.Name) { Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold });
        if (c.Method != RemovalMethod.None && c.Category != ComponentCategory.Essential)
            name.Inlines.Add(new System.Windows.Documents.Run(c.Reversible ? "   reversible" : "   can't be undone") { Foreground = c.Reversible ? Brushes2.Muted : Brushes2.Warn, FontSize = 11.5 });
        if (c.Restart != RestartNeed.None)
            name.Inlines.Add(new System.Windows.Documents.Run(c.Restart == RestartNeed.Restart ? "   restart required" : "   may need a restart") { Foreground = Brushes2.Muted, FontSize = 11.5 });
        if (c.Preset != PresetLevel.CustomOnly && c.Selectable)
            name.Inlines.Add(new System.Windows.Documents.Run(c.Preset == PresetLevel.Recommended ? "   Recommended" : "   Minimal") { Foreground = Brushes2.Accent, FontSize = 11.5 });
        text.Children.Add(name);
        text.Children.Add(new TextBlock { Text = c.Description, Foreground = Brushes2.Get("Text.Soft"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });

        var toggle = new ToggleButton { Style = (Style)FindResource("DetailsToggle"), Content = "Details", Margin = new Thickness(0, 5, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        var details = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(14, 4, 0, 0) };
        toggle.Click += (_, _) =>
        {
            if (details.Children.Count == 0)
            {
                if (c.Consequence.Length > 0) details.Children.Add(Detail("If removed", c.Consequence));
                if (c.KeptReason != null) details.Children.Add(Detail(c.Category == ComponentCategory.Essential ? "Why it's kept" : "Kept", c.KeptReason));
                details.Children.Add(Detail("How", c.MethodText + (c.Method == RemovalMethod.None ? "" : c.Reversible ? ". Reversible from the Restore tab." : ". Can't be undone here.")));
                details.Children.Add(Detail("Restart", c.Restart switch { RestartNeed.Restart => "Required", RestartNeed.MayNeedRestart => "Possibly; you'll be told if it is", _ => "Not needed" }));
                details.Children.Add(Detail(c.Kind switch { ComponentKind.Service => "Service", ComponentKind.Task => "Task", ComponentKind.Startup => "Startup entry", ComponentKind.Setting => "Registry", ComponentKind.Files => "Folder", _ => "Uninstall entry" },
                    c.Target.Replace("::", "  ")));
            }
            details.Visibility = toggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        };
        text.Children.Add(toggle);
        text.Children.Add(details);
        Grid.SetColumn(text, 1);
        g.Children.Add(text);

        var status = new TextBlock { Text = c.Status, FontSize = 12, TextAlignment = TextAlignment.Right, MaxWidth = 230, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Top,
            Foreground = c.Running ? Brushes2.Accent : c.AlreadyDone ? Brushes2.Ok : Brushes2.Muted };
        Grid.SetColumn(status, 2);
        g.Children.Add(status);
        return new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Child = g };
    }

    private static TextBlock Detail(string label, string value)
    {
        var t = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        t.Inlines.Add(new System.Windows.Documents.Run(label + "  ") { Foreground = Brushes2.Muted });
        t.Inlines.Add(new System.Windows.Documents.Run(value) { Foreground = Brushes2.Get("Text") });
        return t;
    }

    private async Task ApplyAsync(List<GpuComponent> chosen)
    {
        if (chosen.Count == 0 || _busy || Install == null) return;
        if (GpuDebloater.IsBusy()) { Dialog.Show(_main, "Another GPU operation is running", "Wait for it to finish, then try again.", DialogKind.Info); return; }
        var lines = chosen.OrderBy(c => c.Reversible ? 0 : 1).Select(c => $"{(c.Reversible ? "Reversible" : "Can't be undone")}: {c.Name}. {c.MethodText}.").ToList();
        if (chosen.Any(c => c.Restart == RestartNeed.Restart)) lines.Add("A restart is required for some of these to take effect.");
        var irreversible = chosen.Where(c => !c.Reversible).ToList();
        if (irreversible.Count > 0 && AppSettings.Current.CreateRestorePoints) lines.Add("You'll be asked whether to create a System Restore point first.");
        if (!Dialog.Confirm(_main, $"Change {chosen.Count} component{(chosen.Count == 1 ? "" : "s")}?",
                "Windows will ask for administrator permission. Amethyst checks again what's installed before changing anything, and reports each change.",
                "Apply", irreversible.Count > 0 ? DialogKind.Warning : DialogKind.Question, lines,
                acknowledge: irreversible.Count > 0 ? $"I understand {irreversible.Count} of these can't be undone here" : null)) return;

        var vendor = Install.Vendor;
        var job = new GpuDebloatJob { Title = $"GPU debloat ({(vendor == GpuVendor.Nvidia ? "NVIDIA" : "AMD")}): {chosen.Count} component(s)", Vendor = vendor, ComponentIds = chosen.Select(c => c.Id).ToList() };
        await RunAsync(job.Title, async progress => await Jobs.RunAsync(_main, job, needsAdmin: true, wantsRestorePoint: irreversible.Count > 0, progress));
        await ScanAsync();
    }

    // ---------- Operation status ----------

    private ProgressBar? _progress;
    private TextBlock? _current;
    private StackPanel? _results;

    private void ShowStatus(string title)
    {
        _status.Children.Clear();
        _status.Visibility = Visibility.Visible;
        _status.Children.Add(Layout.Section("Operation status", 0));
        var sp = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
        sp.Children.Add(new TextBlock { Text = title, Foreground = Brushes2.Get("Text.Strong") });
        _progress = new ProgressBar { Height = 3, Margin = new Thickness(0, 8, 0, 6), IsIndeterminate = true };
        sp.Children.Add(_progress);
        _current = new TextBlock { Foreground = Brushes2.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        sp.Children.Add(_current);
        _results = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        sp.Children.Add(_results);
        var log = new Button { Style = (Style)FindResource("Link"), Content = "Open the log", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        log.Click += (_, _) => Native.OpenFolder(AppPaths.Logs);
        sp.Children.Add(log);
        _status.Children.Add(Layout.Panel(sp));
        _status.BringIntoView();
    }

    private void Report(string text, double? fraction = null)
    {
        if (_current != null) _current.Text = text;
        if (_progress == null) return;
        _progress.IsIndeterminate = fraction == null;
        if (fraction is { } f) { _progress.Maximum = 1; _progress.Value = f; }
    }

    private void AddResult(bool ok, string name, string message)
    {
        if (_results == null) return;
        var t = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
        t.Inlines.Add(new System.Windows.Documents.Run(ok ? "Done  " : "Failed  ") { Foreground = ok ? Brushes2.Ok : Brushes2.Bad, FontWeight = FontWeights.SemiBold });
        t.Inlines.Add(new System.Windows.Documents.Run(name) { Foreground = Brushes2.Get("Text.Strong") });
        t.Inlines.Add(new System.Windows.Documents.Run("  " + message) { Foreground = Brushes2.Get("Text.Soft") });
        _results.Children.Add(t);
    }

    /// <summary>Runs an elevated job with the status panel, history entry and one-at-a-time guard.</summary>
    private async Task<JobResult?> RunAsync(string title, Func<IProgress<JobProgress>, Task<JobResult?>> run)
    {
        _busy = true;
        _scanButton.IsEnabled = false;
        ShowStatus(title);
        RenderTab();
        JobResult? result = null;
        try
        {
            var progress = new Progress<JobProgress>(p => Report(p.Step ?? "", p.Total > 0 ? (double)p.Done / p.Total : null));
            result = await run(progress);
            if (result == null) { Report("Cancelled. Nothing was changed.", 0); return null; }
            foreach (var r in result.Results) AddResult(r.Success, r.Name, r.Message);
            if (result.Error != null) AddResult(false, "Error", result.Error);
            if (result.RestorePointFailed) AddResult(false, "Restore point", (result.RestorePointMessage ?? "") + " Nothing was changed.");
            var failed = result.Results.Count(r => !r.Success);
            var restart = result.Results.Any(r => r.Message.Contains("restart", StringComparison.OrdinalIgnoreCase));
            Report((failed == 0 && result.Error == null && !result.RestorePointFailed ? "Finished." : $"Finished with {failed} problem(s).") + (restart ? " Restart Windows to finish." : ""), 1);
            var outcome = result.AllSucceeded ? OperationOutcome.Success : result.Results.Any(r => r.Success) ? OperationOutcome.Partial : OperationOutcome.Failed;
            OperationHistory.Add("GPU Driver Debloater", title, outcome, string.Join("; ", result.Results.Where(r => !r.Success).Select(r => $"{r.Name}: {r.Message}")));
        }
        catch (ElevationCancelledException ex) { Report(ex.Message, 0); }
        catch (Exception ex)
        {
            Log.Error(title, ex);
            Report("Failed: " + ex.Message, 0);
            AddResult(false, title, ex.Message);
        }
        finally
        {
            _busy = false;
            _scanButton.IsEnabled = true;
        }
        return result;
    }

    // ---------- Restore ----------

    private void RenderRestore()
    {
        var runs = GpuDebloater.Runs();
        if (runs.Count == 0) { _content.Children.Add(Layout.Muted("No changes have been made with the GPU Driver Debloater yet.")); return; }
        _content.Children.Add(Layout.Muted("Disabled services, tasks, startup entries and settings can be put back. Uninstalled software and deleted files can't; reinstall the driver or app to get them back.", 12));
        foreach (var run in runs)
        {
            var sp = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
            var head = new DockPanel();
            var restorable = run.Changes.Count(c => c.CanRestore);
            if (restorable > 0)
            {
                var r = run;
                var b = Layout.Button($"Restore {restorable}", "Secondary", async (_, _) => await RestoreAsync(r), "Puts back the reversible changes of this run");
                b.IsEnabled = !_busy;
                DockPanel.SetDock(b, Dock.Right);
                head.Children.Add(b);
            }
            head.Children.Add(new TextBlock { Text = $"{run.Started:g}  ·  {run.Title}", Foreground = Brushes2.Get("Text.Strong"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(head);
            foreach (var c in run.Changes)
            {
                var state = !c.Success ? ("Failed", Brushes2.Bad) : c.Restored ? ("Restored", Brushes2.Muted) : c.CanRestore ? ("Can be restored", Brushes2.Ok)
                    : c.Method is RemovalMethod.Uninstall or RemovalMethod.DeleteFiles ? ("Can't be undone", Brushes2.Warn) : ("No change needed", Brushes2.Muted);
                var t = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
                t.Inlines.Add(new System.Windows.Documents.Run(state.Item1 + "  ") { Foreground = state.Item2 });
                t.Inlines.Add(new System.Windows.Documents.Run(c.Name) { Foreground = Brushes2.Get("Text") });
                t.Inlines.Add(new System.Windows.Documents.Run("  " + c.Message) { Foreground = Brushes2.Muted });
                sp.Children.Add(t);
            }
            var panel = Layout.Panel(sp);
            panel.Margin = new Thickness(0, 10, 0, 0);
            _content.Children.Add(panel);
        }
    }

    private async Task RestoreAsync(GpuDebloatRun run)
    {
        if (_busy) return;
        var items = run.Changes.Where(c => c.CanRestore).Select(c => c.Name).ToList();
        if (!Dialog.Confirm(_main, $"Restore {items.Count} change(s)?", "Each service, task, startup entry and setting goes back to how it was before this run.", "Restore", DialogKind.Question, items)) return;
        var job = new GpuRestoreJob { Title = $"Restore GPU changes from {run.Started:g}", RunId = run.RunId };
        await RunAsync(job.Title, async progress => await Jobs.RunAsync(_main, job, needsAdmin: true, wantsRestorePoint: false, progress));
        await ScanAsync();
    }

    // ---------- Fresh driver installation ----------

    private readonly CheckBox _clean = new() { Content = "Clean installation (resets driver settings and removes the previous driver's profiles)" };
    private readonly CheckBox _driverOnly = new();
    private readonly CheckBox _disableAfter = new() { Content = "Turn off the background components selected above after installing" };
    private readonly CheckBox _offerRestart = new() { Content = "Offer to restart when finished (you're always asked first)" };
    private readonly StackPanel _steps = new();

    private void RenderFresh()
    {
        if (_scan == null) { _content.Children.Add(Layout.Muted(_scanning ? "Scanning…" : "Scan your system first, so Amethyst knows which GPU to find a driver for.")); return; }
        var a = Adapter;
        if (a == null || !a.Supported) { _content.Children.Add(Layout.Muted("No NVIDIA or AMD GPU is present, so there's no driver to install.")); return; }
        var vendorName = a.Vendor == GpuVendor.Nvidia ? "NVIDIA" : "AMD";
        _content.Children.Add(Layout.Muted($"Downloads the driver for your {a.Name} from {vendorName}'s own site, checks {vendorName}'s signature, leaves out the parts your preset removes, and runs {vendorName}'s installer. Nothing comes from third-party mirrors.", 12));

        // Driver choice
        _content.Children.Add(Layout.Section("Driver", 14));
        if (_releases == null)
        {
            var find = Layout.Button("Find drivers", "Secondary", async (_, _) => await FindDriversAsync(a), $"Asks {vendorName} which drivers support this GPU and Windows version");
            find.Margin = new Thickness(0);
            find.HorizontalAlignment = HorizontalAlignment.Left;
            find.IsEnabled = !_busy;
            _content.Children.Add(find);
        }
        else
        {
            var list = new ListBox { Style = (Style)FindResource("SelectList"), MaxHeight = 220 };
            foreach (var r in _releases)
            {
                var kind = InstallKind(a, r);
                var t = new TextBlock { TextWrapping = TextWrapping.Wrap };
                t.Inlines.Add(new System.Windows.Documents.Run(r.Version) { Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold });
                t.Inlines.Add(new System.Windows.Documents.Run($"   {r.Name}") { Foreground = Brushes2.Get("Text") });
                var meta = string.Join("  ·  ", new[] { r.Released?.ToString("d"), r.SizeText, r.Whql ? "WHQL" : "not WHQL", kind.Label }.Where(s => !string.IsNullOrEmpty(s)));
                t.Inlines.Add(new System.Windows.Documents.Run($"\n{meta}") { Foreground = kind.Downgrade ? Brushes2.Warn : Brushes2.Muted, FontSize = 11.5 });
                list.Items.Add(new ListBoxItem { Content = t, Tag = r, Padding = new Thickness(10, 6, 10, 6) });
            }
            list.SelectedIndex = Math.Max(0, _release == null ? 0 : _releases.IndexOf(_release));
            _release = (list.SelectedItem as ListBoxItem)?.Tag as DriverRelease;
            list.SelectionChanged += (_, _) => { _release = (list.SelectedItem as ListBoxItem)?.Tag as DriverRelease; };
            _content.Children.Add(Layout.Panel(list));
            if (a.Vendor == GpuVendor.Amd)
                _content.Children.Add(Layout.Muted("AMD has no driver API; these come from your GPU's page on amd.com. AMD doesn't publish release dates or sizes there.", 11.5));
        }

        // Options
        _content.Children.Add(Layout.Section("Options", 16));
        _clean.IsChecked = Prefs.CleanInstall;
        _driverOnly.Content = a.Vendor == GpuVendor.Nvidia
            ? "Driver only: install just the display driver, PhysX and HD Audio (the NVIDIA Control Panel comes with the driver and is kept)"
            : "Driver only: leave out AMD Software (Radeon Software). Without it there's no control panel for graphics settings";
        _driverOnly.IsChecked = Prefs.DriverOnly;
        _disableAfter.IsChecked = Prefs.DisableBackgroundAfterInstall;
        _offerRestart.IsChecked = Prefs.OfferRestart;
        var opts = new StackPanel();
        foreach (var cb in new[] { _clean, _driverOnly, _disableAfter, _offerRestart })
        {
            if (cb.Parent is Panel old) old.Children.Remove(cb);
            cb.Margin = new Thickness(0, 3, 0, 3);
            cb.Click -= SaveOptions;
            cb.Click += SaveOptions;
            opts.Children.Add(cb);
        }
        if (a.Vendor == GpuVendor.Amd) opts.Children.Add(Layout.Muted("AMD's installer opens its own window to finish. For a clean install, choose Factory Reset there.", 11.5));
        _content.Children.Add(opts);

        // What will be left out
        _content.Children.Add(Layout.Section("Left out of the package", 16));
        _content.Children.Add(PresetBar());
        var rules = GpuCatalog.For(a.Vendor).Where(r => r.AppliesToPackage && r.Category != ComponentCategory.Essential && Excluded(r.Id, r.Preset)).Select(r => r.Name).ToList();
        _content.Children.Add(Layout.Muted(rules.Count == 0 ? "Nothing is left out with this preset." : "If the package contains them: " + string.Join(", ", rules) + "." +
            " The exact list is shown after the package is unpacked, before installing.", 12));

        var go = Layout.Button("Download & Install Debloated Driver", "Primary", async (_, _) => await FreshInstallAsync(a), "Every step is shown below; you confirm before the installer runs.");
        go.Margin = new Thickness(0, 16, 0, 0);
        go.HorizontalAlignment = HorizontalAlignment.Left;
        go.IsEnabled = !_busy;
        _content.Children.Add(go);
        _content.Children.Add(_steps);
    }

    private void SaveOptions(object sender, RoutedEventArgs e)
    {
        Prefs.CleanInstall = _clean.IsChecked == true;
        Prefs.DriverOnly = _driverOnly.IsChecked == true;
        Prefs.DisableBackgroundAfterInstall = _disableAfter.IsChecked == true;
        Prefs.OfferRestart = _offerRestart.IsChecked == true;
        AppSettings.Current.Save();
    }

    /// <summary>Whether the current preset or Custom choice leaves a package component out.</summary>
    private static bool Excluded(string id, PresetLevel level) => Prefs.Preset == "custom" ? Prefs.Custom.Contains(id) : GpuCatalog.InPreset(level, Prefs.Preset);

    private static (string Label, bool Downgrade) InstallKind(GpuAdapter a, DriverRelease r)
    {
        if (a.VendorDriverVersion == null) return ("fresh installation", false);
        var cmp = GpuDetection.CompareVersions(r.Version, a.VendorDriverVersion);
        return cmp > 0 ? ($"update from {a.VendorDriverVersion}", false) : cmp == 0 ? ("same as installed (reinstall)", false) : ($"older than installed {a.VendorDriverVersion} (downgrade)", true);
    }

    private async Task FindDriversAsync(GpuAdapter a)
    {
        _busy = true;
        RenderTab();
        try
        {
            _releases = await DriverSources.FindAsync(a);
            _release = _releases.FirstOrDefault();
        }
        catch (DriverSourceException ex)
        {
            if (Dialog.Confirm(_main, "No driver list", ex.Message, "Open vendor's site", DialogKind.Warning)) Native.Open(DriverSources.VendorPage(a.Vendor));
        }
        catch (Exception ex)
        {
            Log.Error("Driver lookup", ex);
            Dialog.Show(_main, "The driver list couldn't be read", ex.Message, DialogKind.Error);
        }
        finally { _busy = false; RenderTab(); }
    }

    // Steps of the one-click flow, shown as a checklist.
    private static readonly string[] StepNames =
    [
        "Detecting GPU", "Finding compatible driver", "Downloading driver", "Verifying package", "Extracting files",
        "Removing unnecessary components", "Installing driver", "Verifying installation", "Completion",
    ];
    private readonly TextBlock[] _stepText = new TextBlock[StepNames.Length];

    private void ResetSteps()
    {
        _steps.Children.Clear();
        _steps.Margin = new Thickness(0, 14, 0, 0);
        var sp = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
        for (var i = 0; i < StepNames.Length; i++)
        {
            _stepText[i] = new TextBlock { FontSize = 12.5, Margin = new Thickness(0, 2, 0, 2), TextWrapping = TextWrapping.Wrap };
            SetStep(i, "pending");
            sp.Children.Add(_stepText[i]);
        }
        var cancel = new Button { Style = (Style)FindResource("Link"), Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        cancel.Click += (_, _) => _cancel?.Cancel();
        sp.Children.Add(cancel);
        _steps.Children.Add(Layout.Panel(sp));
    }

    private void SetStep(int i, string state, string? detail = null)
    {
        var t = _stepText[i];
        if (t == null) return;
        t.Inlines.Clear();
        var (mark, brush) = state switch
        {
            "running" => ("●  ", Brushes2.Accent),
            "done" => ("✓  ", Brushes2.Ok),
            "failed" => ("✕  ", Brushes2.Bad),
            "skipped" => ("–  ", Brushes2.Muted),
            _ => ("○  ", Brushes2.Muted),
        };
        t.Inlines.Add(new System.Windows.Documents.Run(mark) { Foreground = brush });
        t.Inlines.Add(new System.Windows.Documents.Run(StepNames[i]) { Foreground = state == "pending" ? Brushes2.Muted : Brushes2.Get("Text.Strong") });
        if (detail != null) t.Inlines.Add(new System.Windows.Documents.Run("   " + detail) { Foreground = state == "failed" ? Brushes2.Bad : Brushes2.Get("Text.Soft") });
    }

    private async Task FreshInstallAsync(GpuAdapter adapter)
    {
        if (_busy) return;
        if (GpuDebloater.IsBusy()) { Dialog.Show(_main, "Another GPU operation is running", "Wait for it to finish, then try again.", DialogKind.Info); return; }
        _busy = true;
        _scanButton.IsEnabled = false;
        _cancel = new CancellationTokenSource();
        var ct = _cancel.Token;
        var step = 0;
        RenderTab();
        ResetSteps();
        var vendorName = adapter.Vendor == GpuVendor.Nvidia ? "NVIDIA" : "AMD";
        try
        {
            // 1. GPU
            SetStep(step, "running");
            var current = GpuDetection.Adapters().FirstOrDefault(x => x.Vendor == adapter.Vendor) ?? adapter;
            SetStep(step++, "done", $"{current.Name}, driver {current.DisplayVersion}");

            // 2. Driver
            SetStep(step, "running");
            if (_releases == null) { _releases = await DriverSources.FindAsync(current, ct); _release = _releases.FirstOrDefault(); }
            var release = _release ?? throw new DriverSourceException("No driver was selected.");
            var kind = InstallKind(current, release);
            SetStep(step++, "done", $"{release.Version} ({kind.Label})");
            if (kind.Downgrade && !Dialog.Confirm(_main, $"Install an older driver?", $"{release.Version} is older than the installed {current.VendorDriverVersion}. Amethyst never downgrades without asking.", "Downgrade", DialogKind.Warning))
                throw new OperationCanceledException();

            // 3. Download
            SetStep(step, "running", "starting…");
            var file = await DriverPackages.DownloadAsync(release, new Progress<(long Done, long? Total)>(p =>
                SetStep(2, "running", p.Total is { } t && t > 0 ? $"{p.Done / 1048576.0:0} of {t / 1048576.0:0} MB ({100.0 * p.Done / t:0}%)" : $"{p.Done / 1048576.0:0} MB")), ct);
            SetStep(step++, "done", $"{Path.GetFileName(file)}, {new FileInfo(file).Length / 1048576.0:0} MB");

            // 4. Verify
            SetStep(step, "running");
            var sig = await Task.Run(() => Authenticode.Verify(file, Authenticode.ExpectedSigner(release.Vendor)), ct);
            if (!sig.Valid) { File.Delete(file); throw new InvalidOperationException(sig.Message + " The download was deleted."); }
            SetStep(step++, "done", sig.Message);

            // 5. Extract
            SetStep(step, "running", "0%");
            string folder;
            try
            {
                folder = await Task.Run(() => DriverPackages.Extract(file, release.Vendor, release.Version, new Progress<double>(f => SetStep(4, "running", $"{f * 100:0}%")), ct), ct);
            }
            catch (NotSupportedException ex)
            {
                SetStep(step, "failed", ex.Message);
                Dialog.Show(_main, "This package can't be debloated before installing", ex.Message +
                    $"\n\nThe safest option is {vendorName}'s own installer, unmodified: it's been downloaded and checked, and its folder opens now. After installing, scan again here and use the Installed driver section.", DialogKind.Warning);
                Native.OpenFolder(Path.GetDirectoryName(file)!);
                return;
            }
            SetStep(step++, "done", folder);

            // 6. Strip
            SetStep(step, "running");
            var package = await Task.Run(() => DriverPackages.Analyse(folder, release.Vendor), ct);
            var driverOnly = Prefs.DriverOnly;
            var exclude = package.Components.Where(c => !c.Essential && c.Known && Excluded(c.Id, c.Preset)).Select(c => c.Id).ToHashSet();
            var willDrop = DriverPackages.WillDrop(package, exclude, driverOnly);
            var keep = package.Components.Except(willDrop).ToList();
            var preview = willDrop.Select(c => "Left out: " + c.Name).Concat(keep.Select(c => "Installed: " + c.Name + (c.Known ? "" : " (not classified)"))).ToList();
            if (!Dialog.Confirm(_main, "Leave these parts out?", $"The {vendorName} package contains {package.Components.Count} part(s). Essential parts are always installed.", "Continue", DialogKind.Question, preview))
                throw new OperationCanceledException();
            var strip = await Task.Run(() => DriverPackages.Strip(package, exclude, driverOnly), ct);
            SetStep(step++, "done", strip.Removed.Count == 0 ? "nothing left out" : "left out " + string.Join(", ", strip.Removed));

            // 7-8. Install (elevated) and check
            SetStep(step, "running", "waiting for your confirmation");
            var disableAfter = Prefs.DisableBackgroundAfterInstall && Install != null
                ? Install.Components.Where(c => c.Category == ComponentCategory.Background && c.Reversible && _selected.Contains(c.Id)).Select(c => c.Id).ToList()
                : GpuCatalog.For(release.Vendor).Where(r => Prefs.DisableBackgroundAfterInstall && r.Category == ComponentCategory.Background && r.Method is RemovalMethod.DisableService or RemovalMethod.DisableTask or RemovalMethod.DisableStartup or RemovalMethod.RegistrySetting && Excluded(r.Id, r.Preset)).Select(r => r.Id).ToList();
            var notes = new List<string>
            {
                $"{(kind.Downgrade ? "Downgrade" : current.VendorDriverVersion == null ? "Fresh installation" : "Update")}: {current.DisplayVersion} → {release.Version}",
                Prefs.CleanInstall ? "Clean installation: driver settings and profiles are reset." : "Your driver settings are kept.",
                strip.Removed.Count == 0 ? "Nothing is left out." : "Left out: " + string.Join(", ", strip.Removed),
                release.Vendor == GpuVendor.Nvidia ? "NVIDIA's installer runs silently; the screen may go black or flicker for a moment." : "AMD's installer opens its own window; finish the installation there.",
                "Amethyst never restarts Windows by itself.",
            };
            if (disableAfter.Count > 0) notes.Add($"Afterwards {disableAfter.Count} background component(s) are turned off (reversible).");
            if (!Dialog.Confirm(_main, $"Install {vendorName} {release.Version}?", "Windows will ask for administrator permission.", "Install", DialogKind.Question, notes))
                throw new OperationCanceledException();
            var job = new GpuDriverInstallJob
            {
                Title = $"Install {vendorName} driver {release.Version}", Vendor = release.Vendor, PackageFolder = folder, Version = release.Version,
                Clean = Prefs.CleanInstall, AllowDowngrade = kind.Downgrade, DisableAfter = disableAfter,
            };
            SetStep(step, "running");
            var result = await RunAsync(job.Title, async progress => await Jobs.RunAsync(_main, job, needsAdmin: true, wantsRestorePoint: true, progress));
            var install = result?.Results.FirstOrDefault(r => r.TweakId == "gpu.install");
            if (install == null) { SetStep(step, "failed", result == null ? "cancelled" : result.Error ?? "no result"); return; }
            SetStep(step++, install.Success ? "done" : "failed");
            SetStep(step++, install.Success ? "done" : "failed", install.Message);
            SetStep(step, install.Success ? "done" : "failed", install.Success ? "the driver is installed" : "see the operation status below");
            if (install.Success && Prefs.OfferRestart &&
                Dialog.Confirm(_main, "Restart now?", "Restarting finishes the driver installation. Save your work in other apps first.", "Restart in 30 seconds", DialogKind.Question))
                Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 30 /c \"Amethyst Toolkit: finishing the graphics driver installation\"") { UseShellExecute = false, CreateNoWindow = true });
            await ScanAsync();
        }
        catch (OperationCanceledException)
        {
            if (step < StepNames.Length) SetStep(step, "skipped", "cancelled; nothing was installed");
        }
        catch (Exception ex)
        {
            Log.Error("Fresh driver install", ex);
            if (step < StepNames.Length) SetStep(step, "failed", ex.Message);
        }
        finally
        {
            _busy = false;
            _scanButton.IsEnabled = true;
            _cancel?.Dispose();
            _cancel = null;
        }
    }
}
