using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Amethyst.Core.Diagnostics;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Library;
using Amethyst.Core.Startup;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>
/// One measurement over time: a thin line over its last readings. Pointing at it shows the value at that moment.
/// Gaps (nothing measured) are left open instead of being drawn as zero.
/// </summary>
public sealed class HistoryChart : FrameworkElement
{
    private readonly List<(DateTime At, double? Value)> _points = [];
    private readonly int _capacity;
    private readonly double? _max;
    private readonly double _minimumMax;
    private readonly Func<double, string> _format;
    private double _pointer = -1;

    /// <param name="max">Fixed top of the scale, or null to follow the highest reading.</param>
    /// <param name="minimumMax">With a scale that follows the readings: its smallest top, so idle noise doesn't look like activity.</param>
    public HistoryChart(int capacity, double? max, double minimumMax, Func<double, string> format)
    {
        (_capacity, _max, _minimumMax, _format) = (capacity, max, minimumMax, format);
        Height = 64;
        MouseMove += (_, e) => { _pointer = e.GetPosition(this).X; InvalidateVisual(); };
        MouseLeave += (_, _) => { _pointer = -1; InvalidateVisual(); };
    }

    public double Top => _max ?? Math.Max(_minimumMax, _points.Max(p => p.Value) ?? 0);
    public double? Highest => _points.Max(p => p.Value);

    public void Add(DateTime at, double? value)
    {
        _points.Add((at, value));
        if (_points.Count > _capacity) _points.RemoveAt(0);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // so the pointer is seen everywhere
        var grid = new Pen(Brushes2.Get("Border"), 1);
        dc.DrawLine(grid, new(0, h - 0.5), new(w, h - 0.5));
        dc.DrawLine(grid, new(0, Math.Round(h / 2) + 0.5), new(w, Math.Round(h / 2) + 0.5));
        if (_points.Count == 0 || w <= 0) return;
        var top = Top;
        var step = w / (_capacity - 1);
        // The newest reading is at the right edge.
        Point At(int i) => new(w - (_points.Count - 1 - i) * step, h - 2 - Math.Clamp(_points[i].Value!.Value / top, 0, 1) * (h - 4));
        var line = new StreamGeometry();
        using (var c = line.Open())
        {
            var drawing = false;
            for (var i = 0; i < _points.Count; i++)
            {
                if (_points[i].Value == null) { drawing = false; continue; }
                if (drawing) c.LineTo(At(i), true, true); else c.BeginFigure(At(i), false, false);
                drawing = true;
            }
        }
        line.Freeze();
        dc.DrawGeometry(null, new Pen(Brushes2.Accent, 2) { LineJoin = PenLineJoin.Round }, line);
        if (_pointer < 0) return;
        var hit = Math.Clamp((int)Math.Round(_points.Count - 1 - (w - _pointer) / step), 0, _points.Count - 1);
        if (_points[hit].Value is not { } v) return;
        var p = At(hit);
        dc.DrawLine(new Pen(Brushes2.Get("Border.Strong"), 1), new(p.X, 0), new(p.X, h));
        dc.DrawEllipse(Brushes2.Accent, new Pen(Brushes2.Get("Bg.Surface"), 2), p, 5, 5);
        var text = new FormattedText($"{_format(v)}  {_points[hit].At:T}", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface((FontFamily)Application.Current.Resources["Font.Ui"], FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 12, Brushes2.Get("Text.Strong"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var x = Math.Clamp(p.X + 8 + text.Width + 12 > w ? p.X - text.Width - 20 : p.X + 8, 0, Math.Max(0, w - text.Width - 12));
        dc.DrawRoundedRectangle(Brushes2.Get("Bg.Raised"), new Pen(Brushes2.Get("Border.Strong"), 1), new Rect(x, 2, text.Width + 12, text.Height + 6), 4, 4);
        dc.DrawText(text, new(x + 6, 5));
    }
}

/// <summary>Runs something every few seconds while a page is on screen, and by default only while Amethyst is the active window.</summary>
internal sealed class PageTimer
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private Window? _window;
    /// <summary>Set by the user on the page; never remembered.</summary>
    public bool InBackground { get; set; }
    public bool Running { get; private set; }

    public PageTimer(FrameworkElement page, TimeSpan every, Func<Task> tick, Action opened, Action closed)
    {
        _timer.Interval = every;
        var busy = false;
        _timer.Tick += async (_, _) =>
        {
            Running = page.IsVisible && _window is { WindowState: not WindowState.Minimized } && (_window.IsActive || InBackground || !_window.ShowActivated);
            if (busy || !Running) return;
            busy = true;
            try { await tick(); }
            catch (Exception ex) { Log.Error("Monitoring stopped", ex); _timer.Stop(); }
            finally { busy = false; }
        };
        page.Loaded += (_, _) => { _window = Window.GetWindow(page); opened(); _timer.Start(); };
        page.Unloaded += (_, _) => { _timer.Stop(); closed(); };
    }
}

/// <summary>Live use of the PC. Readings are taken every two seconds while this page is open and dropped when it closes.</summary>
public sealed class MonitorPage : UserControl
{
    private const int Seconds = 2, Capacity = 150; // five minutes

    private sealed record Meter(TextBlock Value, TextBlock Note, HistoryChart Chart, Func<ResourceSample, double?> Read, Func<ResourceSample, string> Text, Func<HistoryChart, ResourceSample, string> Caption);

    private readonly List<Meter> _meters = [];
    private ResourceSampler? _sampler;

    public MonitorPage(MainWindow main)
    {
        var (root, body, actions) = Layout.Page("Resource Monitor", $"Read every {Seconds} seconds while this page is open; the charts cover the last {Capacity * Seconds / 60} minutes. Nothing is measured or kept once you leave.");
        actions.Children.Add(Layout.Button("Open Task Manager", "Secondary", (_, _) => Native.Open(ToolCatalog.Find("tool:task-manager")!)));
        Content = root;

        static string Percent(double v) => $"{v:0}%";
        static string Bytes(double v) => Maintenance.FormatBytes((long)v);
        static string Rate(double v) => Maintenance.FormatBytes((long)v) + "/s";
        static string Peak(HistoryChart c, Func<double, string> f) => c.Highest is { } h ? $"Highest {f(h)}" : "";
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(-8, -8, -8, 0) };
        void Add(string title, double? max, double minimumMax, Func<double, string> format, Func<ResourceSample, double?> read, Func<ResourceSample, string>? text = null, Func<HistoryChart, ResourceSample, string>? caption = null)
        {
            var chart = new HistoryChart(Capacity, max, minimumMax, format);
            System.Windows.Automation.AutomationProperties.SetName(chart, title + " over time");
            var value = new TextBlock { Text = "…", FontSize = 18, FontWeight = FontWeights.SemiBold, FontFamily = (FontFamily)FindResource("Font.Display"), Foreground = Brushes2.Get("Text.Strong") };
            var note = new TextBlock { FontSize = 12, Foreground = Brushes2.Muted, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(value, Dock.Right);
            head.Children.Add(value);
            head.Children.Add(new TextBlock { Text = title, Foreground = Brushes2.Get("Text.Soft"), VerticalAlignment = VerticalAlignment.Center });
            var sp = new StackPanel { Margin = new Thickness(16, 10, 16, 12) };
            sp.Children.Add(head);
            sp.Children.Add(chart);
            sp.Children.Add(note);
            var panel = Layout.Panel(sp);
            panel.Margin = new Thickness(8);
            grid.Children.Add(panel);
            _meters.Add(new(value, note, chart, read, text ?? (s => read(s) is { } v ? format(v) : "Not reported"), caption ?? ((c, _) => Peak(c, format))));
        }
        Add("Processor", 100, 0, Percent, s => s.Cpu);
        Add("Memory", 100, 0, Percent, s => s.MemoryUsed is { } u && s.MemoryTotal > 0 ? 100 * u / s.MemoryTotal : null, null, (_, s) => s.MemoryUsed is { } u ? $"{Bytes(u)} in use of {Bytes(s.MemoryTotal)}" : "");
        Add("GPU (busiest engine)", 100, 0, Percent, s => s.Gpu, null, (c, s) => string.Join(", ", new[] { s.GpuSensors?.TemperatureC is { } t ? $"{t:0} °C" : "", s.GpuSensors?.FanRpm is { } f ? $"fan {f} rpm" : "", Peak(c, Percent) }.Where(x => x.Length > 0)));
        Add("Video memory", null, 1L << 30, Bytes, s => s.VideoMemoryUsed);
        Add("Disk active time (all drives)", 100, 0, Percent, s => s.DiskActive);
        Add("Disk reads and writes", null, 10 << 20, Rate, s => s.DiskRead + s.DiskWrite, null, (_, s) => s is { DiskRead: { } r, DiskWrite: { } w } ? $"Read {Rate(r)}, write {Rate(w)}" : "");
        Add("Network received", null, 1 << 20, Rate, s => s.NetworkDown);
        Add("Network sent", null, 1 << 20, Rate, s => s.NetworkUp);
        grid.SizeChanged += (_, e) => { if (e.WidthChanged) grid.Columns = e.NewSize.Width < 620 ? 1 : e.NewSize.Width < 1240 ? 2 : 4; };
        body.Children.Add(grid);

        var timer = new PageTimer(this, TimeSpan.FromSeconds(Seconds), ReadAsync, () => { }, () => { _sampler?.Dispose(); _sampler = null; });
        var background = new CheckBox { Content = "Keep reading while another window is in front", Margin = new Thickness(0, 12, 0, 0), ToolTip = "To see what a game or program uses. Stops when you leave this page." };
        background.Click += (_, _) => timer.InBackground = background.IsChecked == true;
        body.Children.Add(background);

        var facts = new ContentControl { Focusable = false };
        body.Children.Add(Layout.Section("Storage and startup", Links(main)));
        body.Children.Add(facts);
        Loaded += async (_, _) =>
        {
            _sampler ??= new ResourceSampler();
            _ = FirstAsync();
            facts.Content = await Task.Run(ReadFacts) is var rows ? Layout.Facts(rows, 150) : null;
        };
    }

    private static Button Links(MainWindow main)
    {
        var b = new Button { Style = (Style)Application.Current.Resources["Link"], Content = "Startup apps" };
        b.Click += (_, _) => main.Navigate("startup");
        return b;
    }

    private static List<(string, string)> ReadFacts()
    {
        var rows = new List<(string, string)>();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
        {
            try { if (d.IsReady) rows.Add(($"Drive {d.Name.TrimEnd('\\')}", $"{Maintenance.FormatBytes(d.AvailableFreeSpace)} free of {Maintenance.FormatBytes(d.TotalSize)}")); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        rows.Add(("Windows started", (DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64)).ToString("g")));
        try { var apps = StartupManager.List(); rows.Add(("Startup apps", $"{apps.Count(a => a.Enabled)} on, {apps.Count(a => !a.Enabled)} off")); }
        catch (Exception ex) { Log.Warn("Startup apps: " + ex.Message); }
        return rows;
    }

    /// <summary>Shows something after half a second instead of an empty page until the first tick.</summary>
    private async Task FirstAsync()
    {
        await Task.Delay(500);
        try { await ReadAsync(); } catch (Exception ex) { Log.Error("Monitoring", ex); }
    }

    private async Task ReadAsync()
    {
        if (_sampler is not { } sampler || await Task.Run(sampler.Read) is not { } s) return;
        var now = DateTime.Now;
        foreach (var m in _meters)
        {
            m.Chart.Add(now, m.Read(s));
            m.Value.Text = m.Text(s);
            m.Note.Text = m.Caption(m.Chart, s);
        }
    }
}

/// <summary>What is running, grouped by program. Read-only: ending a process is left to Task Manager.</summary>
public sealed class ProcessesPage : UserControl
{
    private const int Shown = 40;

    private readonly StackPanel _rows = new();
    private readonly TextBlock _summary;
    private readonly Button _more;
    private readonly ProcessSampler _sampler = new();
    private readonly TextBox _search;
    private List<ProcessGroup> _groups = [];
    private string _sort = "memory";
    private bool _all;

    public ProcessesPage()
    {
        var (root, body, actions) = Layout.Page("Processes", "Programs and Windows components that are running, each with all of its processes. Updated every 4 seconds while this page is open.");
        actions.Children.Add(Layout.Button("Open Task Manager", "Secondary", (_, _) => Native.Open(ToolCatalog.Find("tool:task-manager")!), "To end a process"));
        Content = root;
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var box = Layout.SearchBox("Filter by name", out _search, 240);
        _search.TextChanged += (_, _) => Render();
        DockPanel.SetDock(box, Dock.Right);
        bar.Children.Add(box);
        bar.Children.Add(Layout.Filters([("memory", "Most memory", "Sort by memory in use"), ("cpu", "Most processor", "Sort by processor use"), ("name", "Name", "Sort by name")], k => { _sort = k; Render(); }));
        body.Children.Add(bar);
        _summary = Layout.Muted("Reading…", 12.5);
        _summary.Margin = new Thickness(0, 0, 0, 8);
        body.Children.Add(_summary);
        body.Children.Add(Layout.Panel(_rows));
        _more = Layout.Button("", "Ghost", (_, _) => { _all = !_all; Render(); });
        _more.HorizontalAlignment = HorizontalAlignment.Left;
        _more.Margin = new Thickness(0, 8, 0, 0);
        body.Children.Add(_more);
        _ = new PageTimer(this, TimeSpan.FromSeconds(4), ReadAsync, async () =>
        {
            // Processor use needs two readings, so the first pair comes quickly.
            try { await ReadAsync(); await Task.Delay(1000); if (IsLoaded) await ReadAsync(); }
            catch (Exception ex) { Log.Error("Processes", ex); _summary.Text = "The list couldn't be read. " + ex.Message; }
        }, () => { });
    }

    private async Task ReadAsync()
    {
        _groups = await Task.Run(() => { lock (_sampler) return _sampler.Read(); });
        Render();
    }

    private void Render()
    {
        if (_groups.Count == 0) return;
        var words = _search.Text.Trim();
        var match = _groups.Where(g => words.Length == 0 || g.Name.Contains(words, StringComparison.CurrentCultureIgnoreCase)).ToList();
        var sorted = (_sort switch
        {
            "cpu" => match.OrderByDescending(g => g.Cpu ?? -1).ThenByDescending(g => g.Memory),
            "name" => match.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => match.OrderByDescending(g => g.Memory),
        }).Take(_all ? int.MaxValue : Shown).ToList();
        _summary.Text = $"{_groups.Sum(g => g.Count)} processes from {_groups.Count} programs. Memory counts parts shared between processes more than once, and Windows doesn't report processor use for its protected processes without administrator rights.";
        // Rows are reused: only their text changes between readings.
        while (_rows.Children.Count > sorted.Count) _rows.Children.RemoveAt(_rows.Children.Count - 1);
        while (_rows.Children.Count < sorted.Count) _rows.Children.Add(NewRow());
        for (var i = 0; i < sorted.Count; i++)
        {
            var (row, g) = ((Grid)((Border)_rows.Children[i]).Child, sorted[i]);
            ((TextBlock)row.Children[0]).Text = g.Count > 1 ? $"{g.Name} ({g.Count})" : g.Name;
            ((TextBlock)row.Children[1]).Text = g.Cpu is { } c ? $"{c:0.0}%" : "–";
            ((TextBlock)row.Children[2]).Text = Maintenance.FormatBytes(g.Memory);
        }
        _more.Visibility = match.Count > Shown ? Visibility.Visible : Visibility.Collapsed;
        _more.Content = _all ? $"Show the first {Shown}" : $"Show all {match.Count}";
    }

    private static Border NewRow()
    {
        var g = new Grid { Margin = new Thickness(16, 7, 16, 7) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        for (var i = 0; i < 3; i++)
        {
            var t = new TextBlock { FontSize = 12.5, Foreground = Brushes2.Get(i == 0 ? "Text" : "Text.Soft"), HorizontalAlignment = i == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = i == 1 ? "Processor use" : i == 2 ? "Memory in use" : null };
            Grid.SetColumn(t, i);
            g.Children.Add(t);
        }
        return Layout.Line(g);
    }
}
