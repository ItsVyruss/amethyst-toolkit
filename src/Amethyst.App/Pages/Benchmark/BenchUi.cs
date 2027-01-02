using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Amethyst.Core.Benchmark;
using Amethyst.Core.Diagnostics;
using Microsoft.Win32;

namespace Amethyst.App.Pages.Benchmark;

/// <summary>A Benchmark Lab page: shows the run that is going on above its own content, and builds that again when sessions change.</summary>
public abstract class BenchPage : UserControl
{
    protected MainWindow Main { get; }
    protected StackPanel Actions { get; }
    private readonly StackPanel _content = new();
    private readonly LivePanel _live = new();

    protected BenchPage(MainWindow main, string title, string description)
    {
        Main = main;
        var (root, body, actions) = Layout.Page(title, description);
        Actions = actions;
        body.Children.Add(_live);
        body.Children.Add(_content);
        Content = root;
        Loaded += (_, _) => { BenchHost.Changed += _live.Update; BenchHost.Saved += Refresh; _live.Update(); Refresh(); };
        Unloaded += (_, _) => { BenchHost.Changed -= _live.Update; BenchHost.Saved -= Refresh; };
    }

    public void Refresh()
    {
        _content.Children.Clear();
        Build(_content, BenchHost.Sessions());
    }

    /// <param name="sessions">Newest first.</param>
    protected abstract void Build(StackPanel body, List<BenchSession> sessions);

    protected Task RunAsync(BenchProfile p) => BenchHost.RunAsync(Main, p, $"{p.Name}, {DateTime.Now:g}");
}

/// <summary>What is being measured at the moment, with the sensors. Empty while nothing runs.</summary>
public sealed class LivePanel : UserControl
{
    private readonly TextBlock _title = new() { Style = (Style)Application.Current.Resources["SectionTitle"] }, _status = Layout.Muted("", 12.5), _measured = new() { FontSize = 12.5, Foreground = Brushes2.Get("Text"), HorizontalAlignment = HorizontalAlignment.Right };
    private readonly ProgressBar _bar = new() { Maximum = 1, Margin = new Thickness(0, 10, 0, 0) };
    private readonly WrapPanel _meters = new() { Margin = new Thickness(0, 10, -8, 0) };
    private readonly Button _stop;
    private readonly List<(SensorName[] Sensors, TextBlock Value, HistoryChart Chart)> _list = [];
    private readonly Border _panel;
    private SensorReading? _shown;
    private bool _running;

    public LivePanel()
    {
        Focusable = false;
        _stop = Layout.Button("Stop", "Secondary", (_, _) => BenchHost.Stop());
        var head = new DockPanel();
        DockPanel.SetDock(_stop, Dock.Right);
        head.Children.Add(_stop);
        var text = new StackPanel();
        text.Children.Add(_title);
        text.Children.Add(_status);
        head.Children.Add(text);
        var sp = new StackPanel { Margin = new Thickness(16, 12, 16, 14) };
        sp.Children.Add(head);
        sp.Children.Add(_bar);
        sp.Children.Add(_measured);
        sp.Children.Add(_meters);
        _panel = Layout.Panel(sp);
        _panel.Margin = new Thickness(0, 0, 0, 16);
        AutomationProperties.SetName(_bar, "Benchmark progress");
        Meter("Processor temperature", 110, "cpuTemp"); Meter("Graphics temperature", 110, "gpuTemp"); Meter("Processor use", 100, "cpuLoad"); Meter("Graphics use", 100, "gpuLoad");
        Meter("Processor clock", null, "cpuClock"); Meter("Graphics clock", null, "gpuClock"); Meter("Processor power", null, "cpuPower"); Meter("Graphics power", null, "gpuPower");
        Meter("Memory in use", 100, "ram"); Meter("Video memory in use", null, "vram"); Meter("Graphics fan", null, "gpuFan", "gpuFanPercent");
    }

    /// <param name="keys">The first of these sensors that gives a value is shown.</param>
    private void Meter(string title, double? max, params string[] keys)
    {
        var sensors = keys.Select(k => SensorNames.Find(k)!).ToArray();
        var value = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes2.Get("Text.Strong") };
        var chart = new HistoryChart(120, max, 1, v => BenchCompare.Format(v, sensors[0].Unit)) { Height = 36, Margin = new Thickness(0, 4, 0, 0) };
        AutomationProperties.SetName(chart, title + " over time");
        var sp = new StackPanel { Width = 156, Margin = new Thickness(0, 6, 16, 6) };
        sp.Children.Add(Layout.Muted(title, 11.5));
        sp.Children.Add(value);
        sp.Children.Add(chart);
        _meters.Children.Add(sp);
        _list.Add((sensors, value, chart));
    }

    public void Update()
    {
        if (!BenchHost.Running)
        {
            _running = false;
            // The end of a run stays readable until the next one starts.
            if (BenchHost.Outcome is not { } o) { Content = null; return; }
            var n = Layout.Notice(o.Text, o.Tone);
            n.Margin = new Thickness(0, 0, 0, 16);
            Content = n;
            return;
        }
        Content = _panel;
        if (!_running)
        {
            _running = true;
            foreach (var r in BenchHost.Readings) Add(r); // opened in the middle of a run
        }
        _title.Text = BenchHost.Title;
        _status.Text = BenchHost.Stopping ? "Stopping…" : BenchHost.Status;
        _stop.IsEnabled = !BenchHost.Stopping;
        _bar.Value = BenchHost.Fraction;
        _measured.Text = BenchHost.Measured is { } m ? "Last measured: " + m : "";
        if (BenchHost.Readings.LastOrDefault() is { } last && !ReferenceEquals(last, _shown)) Add(last);
        foreach (var (sensors, value, _) in _list)
        {
            var now = BenchHost.Readings.LastOrDefault();
            var s = sensors.FirstOrDefault(x => now != null && x.Read(now) != null);
            value.Text = now == null ? "…" : s == null ? "Unavailable" : BenchCompare.Format(s.Read(now)!.Value, s.Unit);
            value.Foreground = Brushes2.Get(s == null ? "Text.Muted" : "Text.Strong");
            value.ToolTip = now != null && s == null ? sensors[0].Key == "cpuTemp" ? "Windows has no source for it. Reading it takes a kernel driver, which Amethyst doesn't install." : "This PC or its driver doesn't report it." : null;
        }
    }

    private void Add(SensorReading r)
    {
        _shown = r;
        foreach (var (sensors, _, chart) in _list) chart.Add(DateTime.Now, sensors.Select(s => s.Read(r)).FirstOrDefault(v => v != null));
    }
}

/// <summary>Pieces that several Benchmark Lab pages share.</summary>
public static class BenchUi
{
    public static Style Style(string key) => (Style)Application.Current.Resources[key];

    public static Button Link(string text, Action click)
    {
        var b = new Button { Style = Style("Link"), Content = text };
        b.Click += (_, _) => click();
        return b;
    }

    public static ComboBox Pick<T>(string name, IEnumerable<(string Text, T Value)> items, T selected, Action<T> pick, double width = 150)
    {
        var c = new ComboBox { Width = width };
        AutomationProperties.SetName(c, name);
        foreach (var (text, value) in items)
        {
            c.Items.Add(new ComboBoxItem { Content = text, Tag = value });
            if (Equals(value, selected)) c.SelectedIndex = c.Items.Count - 1;
        }
        c.SelectionChanged += (_, _) => { if (c.SelectedItem is ComboBoxItem { Tag: T v }) pick(v); };
        return c;
    }

    public static StackPanel Labelled(string label, UIElement control)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 0, 16, 12) };
        var t = Layout.Muted(label, 12);
        t.Margin = new Thickness(0, 0, 0, 4);
        sp.Children.Add(t);
        sp.Children.Add(control);
        return sp;
    }

    public static string Duration(double seconds) => seconds < 90 ? $"{Math.Max(5, Math.Ceiling(seconds / 5) * 5):0} seconds" : $"{Math.Ceiling(seconds / 60):0} minutes";

    public static Tone ToneOf(BenchVerdict v) => v switch { BenchVerdict.Improved => Tone.Ok, BenchVerdict.Degraded => Tone.Bad, BenchVerdict.LikelyDegraded => Tone.Warn, BenchVerdict.LikelyImproved => Tone.Accent, _ => Tone.Neutral };

    /// <summary>A table whose first column takes the room that is left. Numbers are on the right of their column.</summary>
    public static Grid Table(double[] widths, IEnumerable<(string[] Cells, System.Windows.Media.Brush? Last)> rows, bool lastIsText = false)
    {
        var g = new Grid();
        foreach (var w in widths) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
        foreach (var (cells, last) in rows)
        {
            var r = g.RowDefinitions.Count;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var i = 0; i < cells.Length; i++)
            {
                var left = i == 0 || lastIsText && i == cells.Length - 1;
                var t = new TextBlock
                {
                    Text = cells[i], FontSize = r == 0 ? 12 : 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(i > 0 && left ? 20 : 0, 5, i == cells.Length - 1 ? 0 : 12, 5),
                    HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                    Foreground = r == 0 ? Brushes2.Muted : i == cells.Length - 1 && last != null ? last : Brushes2.Get(i == 0 ? "Text.Soft" : "Text"),
                };
                Grid.SetRow(t, r); Grid.SetColumn(t, i); g.Children.Add(t);
            }
        }
        return g;
    }

    public static string Average(BenchMetric m) => BenchCompare.Format(m.Mean, m.Unit);

    /// <summary>A finished result in full: numbers, sensors, graphs and the settings it was made with.</summary>
    public static StackPanel Result(BenchResult r)
    {
        var sp = new StackPanel();
        if (r.Status != ResultStatus.Completed)
        {
            sp.Children.Add(Layout.Notice($"{r.Status switch { ResultStatus.Unsupported => "Not possible on this PC", ResultStatus.Cancelled => "Stopped", ResultStatus.Skipped => "Skipped", _ => "Failed" }}. {r.Message}", r.Status == ResultStatus.Failed ? Tone.Bad : Tone.Neutral));
            return sp;
        }
        sp.Children.Add(Table([0, 130, 100, 150, 80], r.Metrics.Select(m => ((string[])[m.Label + (m.Source == MetricSource.Estimated ? " (estimated)" : ""), Average(m), m.Variation is { } v ? $"±{v:0.0}%" : "–", m.Samples.Count > 1 ? $"{BenchCompare.Format(m.Samples.Min(), "")} to {BenchCompare.Format(m.Samples.Max(), "")}" : "–", m.Samples.Count.ToString()], (System.Windows.Media.Brush?)null))
            .Prepend((["", "Average", "Variation", "Range", "Repeats"], null))));
        foreach (var s in r.Series)
        {
            var title = Layout.Muted($"{s.Name} ({s.YUnit})", 12);
            title.Margin = new Thickness(0, 14, 0, 6);
            sp.Children.Add(title);
            var bars = s.Labels != null;
            sp.Children.Add(new BenchPlot(s.X, s.Y, bars ? PlotKind.Bars : PlotKind.Line, v => BenchCompare.Format(v, s.YUnit), x => s.XUnit == "frame" ? $"frame {x:0}" : BenchCompare.Format(x, s.XUnit), s.Labels));
        }
        if (r.FramesFile != null && BenchStore.LoadFrames(r.FramesFile) is { Length: > 1 } frames) sp.Children.Add(Frames(frames));
        var sensors = Section("While it ran");
        sp.Children.Add(sensors);
        sp.Children.Add(r.Sensors.Count == 0 ? Layout.Muted("No sensor gave a reading.", 12.5)
            : Table([0, 130, 130, 130], SensorNames.All.Where(n => r.Sensors.ContainsKey(n.Key)).Select(n => (n, v: r.Sensors[n.Key])).Select(x => ((string[])[x.n.Title, BenchCompare.Format(x.v.Average, x.n.Unit), BenchCompare.Format(x.v.Min, x.n.Unit), BenchCompare.Format(x.v.Max, x.n.Unit)], (System.Windows.Media.Brush?)null)).Prepend((["", "Average", "Lowest", "Highest"], null))));
        var missing = new[] { "cpuTemp", "gpuTemp", "cpuPower", "gpuPower", "cpuClock", "gpuClock" }.Where(k => !r.Sensors.ContainsKey(k)).Select(k => SensorNames.Find(k)!.Title.ToLowerInvariant()).ToList();
        if (missing.Count > 0 && r.Sensors.Count > 0) sp.Children.Add(new TextBlock { Text = "Unavailable: " + string.Join(", ", missing) + ".", Style = Style("Muted"), FontSize = 12, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap });
        sp.Children.Add(Section("Conditions"));
        sp.Children.Add(Layout.Detail(r.Config.Concat(r.Details).Select(c => (c.Key, c.Value)).Append(("Test version", r.EngineVersion.ToString())), 250));
        return sp;
    }

    private static TextBlock Section(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, Foreground = Brushes2.Get("Text.Strong"), FontSize = 12.5, Margin = new Thickness(0, 16, 0, 4) };

    public static StackPanel Frames(double[] ms)
    {
        var sp = new StackPanel();
        var at = new double[ms.Length];
        double sum = 0;
        for (var i = 0; i < ms.Length; i++) at[i] = (sum += ms[i]) / 1000;
        sp.Children.Add(Section("Frame times (ms)"));
        sp.Children.Add(new BenchPlot(at, ms, PlotKind.Line, v => BenchCompare.Format(v, "ms"), x => $"{x:0.0} s") { Height = 200 });
        var s = FrameStats.From(ms);
        sp.Children.Add(Section($"Stutters: {s.Stutters.Count}"));
        sp.Children.Add(Layout.Muted("Frames that took at least twice as long as those around them, and at least 8 ms more." + (s.Stutters.Count == 0 ? "" : " The worst: " + string.Join(", ", s.Stutters.OrderByDescending(x => x.Milliseconds).Take(6).Select(x => $"{x.Milliseconds:0} ms at {x.AtSeconds:0.0} s")) + "."), 12.5));
        return sp;
    }

    /// <summary>The main numbers of a result in one line.</summary>
    public static string Brief(BenchResult r) => r.Status != ResultStatus.Completed ? r.Message : string.Join("   ", r.Metrics.Where(m => m.Primary).Take(3).Select(m => $"{m.Label} {Average(m)}"));

    public static void SaveFile(Window? owner, string name, string filter, Func<string> text)
    {
        var d = new SaveFileDialog { Filter = filter, FileName = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c)), Title = "Export" };
        if (d.ShowDialog(owner) != true) return;
        try { File.WriteAllText(d.FileName, text(), new System.Text.UTF8Encoding(d.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))); } // Excel needs the mark to read a CSV as UTF-8
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { Dialog.Show(owner, "The file couldn't be saved", ex.Message, DialogKind.Error); }
    }

    public const string CsvFilter = "CSV table (*.csv)|*.csv", JsonFilter = "JSON (*.json)|*.json", HtmlFilter = "Report (*.html)|*.html";
}
