using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Benchmark;
using Amethyst.Core.Infrastructure;

namespace Amethyst.App.Pages.Benchmark;

/// <summary>The tests of one part of the PC: how each works, a button to run it, its newest result and how that has changed over time.</summary>
public sealed class BenchCategoryPage : BenchPage
{
    private readonly BenchCategory[] _categories;
    private readonly List<BenchTest> _tests;
    // Choices last while the app is open, so a repeated test runs the same way.
    private static readonly Dictionary<BenchCategory, int> Repeats = [];
    private static double _sustained = 60;
    private static string? _drive;
    private static int _size = 1024, _adapter = -1;
    private static List<BenchDrive>? _drives;
    private static List<GpuAdapter>? _adapters;
    private string? _problem;

    public BenchCategoryPage(MainWindow main, string title, params BenchCategory[] categories) : base(main, title, Amethyst.Core.Navigation.NavCatalog.AllPages.First(p => p.Title == title).Description)
    {
        _categories = categories;
        _tests = BenchCatalog.Tests.Where(t => categories.Contains(t.Category)).ToList();
        // Left out of "run all": a minute-long load, and the write test that wears the drive.
        Actions.Children.Add(Layout.Button("Run all tests", "Primary", async (_, _) => await RunAsync(new BenchProfile { Id = "page-" + categories[0], Name = title, Steps = _tests.Where(t => !t.Sustained && t.Id != "storage.sustained").Select(Step).ToList() }), "Runs every test on this page except sustained ones"));
        Loaded += async (_, _) =>
        {
            try
            {
                if (categories.Contains(BenchCategory.Storage) && _drives == null) { _drives = await Task.Run(StorageBench.Drives); Refresh(); }
                if (categories.Contains(BenchCategory.Gpu) && _adapters == null) { _adapters = await Task.Run(GpuBench.Adapters); Refresh(); }
            }
            catch (Exception ex) { Log.Error("Benchmark page", ex); _problem = ex.Message; Refresh(); }
        };
    }

    /// <summary>For renderings with a made-up PC.</summary>
    internal static void Describe(List<BenchDrive> drives, List<GpuAdapter> adapters) => (_drives, _adapters) = (drives, adapters);

    private BenchStep Step(BenchTest t) => new()
    {
        TestId = t.Id, Repeats = Repeats.TryGetValue(_categories[0], out var n) ? n : null, Seconds = t.Sustained ? _sustained : null,
        Drive = t.Category == BenchCategory.Storage ? _drive : null, SizeMb = t.Category != BenchCategory.Storage ? null : t.Id == "storage.sustained" ? Math.Max(_size, 8192) : _size, Adapter = t.Category == BenchCategory.Gpu && _adapter >= 0 ? _adapter : null,
    };

    protected override void Build(StackPanel body, List<BenchSession> sessions)
    {
        if (_problem != null) body.Children.Add(Layout.Notice("The hardware couldn't be read: " + _problem, Tone.Bad));
        var options = new WrapPanel();
        options.Children.Add(BenchUi.Labelled("Repeats", BenchUi.Pick("Repeats", [("As recommended", 0), ("Once", 1), ("3 repeats", 3), ("5 repeats", 5), ("10 repeats", 10), ("20 repeats", 20)], Repeats.GetValueOrDefault(_categories[0]), v => { if (v == 0) Repeats.Remove(_categories[0]); else Repeats[_categories[0]] = v; Refresh(); })));
        if (_tests.Any(t => t.Sustained)) options.Children.Add(BenchUi.Labelled("Length of sustained load", BenchUi.Pick("Length of sustained load", [("1 minute", 60.0), ("5 minutes", 300), ("10 minutes", 600), ("30 minutes", 1800), ("60 minutes", 3600)], _sustained, v => { _sustained = v; Refresh(); })));
        if (_categories.Contains(BenchCategory.Storage)) StorageOptions(options);
        if (_categories.Contains(BenchCategory.Gpu)) GpuOptions(options);
        body.Children.Add(options);
        if (_categories.Contains(BenchCategory.Storage) && Drive() is { } d && StorageSafety.Refuse((long)_size << 20, d.Free, d.Total, true, d.Health) is { } no) body.Children.Add(Spaced(Layout.Notice(no, Tone.Warn)));
        if (_adapters is { } a && _categories.Contains(BenchCategory.Gpu))
            foreach (var g in a.Where(g => !g.Software && !g.Compatible)) body.Children.Add(Spaced(Layout.Notice($"{g.Name} can't be tested. {g.Problem}", Tone.Warn)));

        var mine = sessions.Where(s => s.Origin == "local").ToList();
        var rows = new StackPanel();
        foreach (var t in _tests) rows.Children.Add(TestRow(t, mine, t == _tests[^1]));
        body.Children.Add(Layout.Panel(rows));
    }

    private static UIElement Spaced(Border b) { b.Margin = new Thickness(0, 0, 0, 12); return b; }

    private static BenchDrive? Drive() => _drives?.FirstOrDefault(d => _drive == null ? d.IsSystem : d.Letter == _drive);

    private void StorageOptions(WrapPanel options)
    {
        if (_drives is not { Count: > 0 } drives) { options.Children.Add(BenchUi.Labelled("Drive", Layout.Muted(_drives == null ? "Reading the drives…" : "No drive that can be tested"))); return; }
        options.Children.Add(BenchUi.Labelled("Drive", BenchUi.Pick("Drive", drives.Select(d => (d.Title, d.Letter)), Drive()?.Letter ?? "", v => { _drive = v; Refresh(); }, 330)));
        options.Children.Add(BenchUi.Labelled("Test file", BenchUi.Pick("Test file", [("256 MB", 256), ("512 MB", 512), ("1 GB", 1024), ("4 GB", 4096), ("8 GB", 8192), ("16 GB", 16384), ("32 GB", 32768), ("64 GB", 65536)], _size, v => { _size = v; Refresh(); })));
    }

    private void GpuOptions(WrapPanel options)
    {
        if (_adapters == null) { options.Children.Add(BenchUi.Labelled("Graphics card", Layout.Muted("Checking what it supports…"))); return; }
        var usable = _adapters.Where(a => a.Compatible).ToList();
        if (usable.Count == 0) { options.Children.Add(BenchUi.Labelled("Graphics card", Layout.Muted("None that supports Direct3D 11"))); return; }
        var chosen = _adapter >= 0 && _adapter < usable.Count ? _adapter : usable.IndexOf(usable.MaxBy(u => u.DedicatedBytes)!);
        options.Children.Add(BenchUi.Labelled("Graphics card", BenchUi.Pick("Graphics card", usable.Select((u, i) => ($"{u.Name}, feature level {u.FeatureLevelText}", i)), chosen, v => { _adapter = v; Refresh(); }, 400)));
    }

    private Border TestRow(BenchTest t, List<BenchSession> sessions, bool last)
    {
        var step = Step(t);
        var results = sessions.SelectMany(s => s.Results.Where(r => r.TestId == t.Id).Select(r => (Session: s, Result: r))).ToList();
        var newest = results.FirstOrDefault(x => x.Result.Status != ResultStatus.Cancelled);
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = t.Title, Foreground = Brushes2.Get("Text.Strong") });
        text.Children.Add(Layout.Muted($"{t.Description} About {BenchUi.Duration(BenchCatalog.EstimateSeconds(step))}{(StorageSafety.MostWritten(step) is > 0 and var w ? $", writes up to {w / 1e9:0.0} GB" : "")}.", 12.5));
        if (newest.Result != null) text.Children.Add(new TextBlock { Text = BenchUi.Brief(newest.Result), Foreground = newest.Result.Status == ResultStatus.Completed ? Brushes2.Accent : Brushes2.Warn, FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap });
        var run = Layout.Button("Run", "Secondary", async (_, _) => await BenchHost.RunAsync(Main, new BenchProfile { Id = "single-" + t.Id, Name = t.Title, Steps = [step] }, $"{BenchCatalog.CategoryTitle(t.Category)}: {t.Title}, {DateTime.Now:g}"));
        System.Windows.Automation.AutomationProperties.SetName(run, "Run " + t.Title);
        return Layout.Expandable(text, run, () =>
        {
            var sp = new StackPanel();
            var method = Layout.Muted("How it works: " + t.Method, 12.5);
            method.Margin = new Thickness(0, 0, 0, 12);
            sp.Children.Add(method);
            if (newest.Result == null) { sp.Children.Add(Layout.Muted("Not measured yet.", 12.5)); return sp; }
            sp.Children.Add(new TextBlock { Text = $"{newest.Session.Name}, {newest.Session.Started:g}", Foreground = Brushes2.Get("Text.Soft"), Margin = new Thickness(0, 0, 0, 4) });
            sp.Children.Add(BenchUi.Result(newest.Result));
            if (Trend(results, newest.Result) is { } trend) sp.Children.Add(trend);
            return sp;
        }, t.Title, last, open: newest.Result?.Status == ResultStatus.Completed && t == _tests[0]);
    }

    /// <summary>The main number over all sessions made with the same settings. Others would only look like a change.</summary>
    private static StackPanel? Trend(List<(BenchSession Session, BenchResult Result)> all, BenchResult newest)
    {
        if (newest.Metrics.FirstOrDefault(m => m.Primary) is not { } main) return null;
        var same = all.Where(x => x.Result.Status == ResultStatus.Completed && x.Result.ConfigKey == newest.ConfigKey).Select(x => (x.Session.Started, Metric: x.Result.Metrics.FirstOrDefault(m => m.Key == main.Key))).Where(x => x.Metric != null).Reverse().ToList();
        if (same.Count < 2) return null;
        var sp = new StackPanel();
        var title = Layout.Muted($"{main.Label} over {same.Count} sessions with the same settings", 12);
        title.Margin = new Thickness(0, 16, 0, 6);
        sp.Children.Add(title);
        sp.Children.Add(new BenchPlot(Enumerable.Range(0, same.Count).Select(i => (double)i).ToList(), same.Select(x => x.Metric!.Mean).ToList(), PlotKind.Points, v => BenchCompare.Format(v, main.Unit), _ => "", same.Select(x => x.Started.ToString("g")).ToList()));
        return sp;
    }
}
