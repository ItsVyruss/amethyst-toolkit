using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Amethyst.Core.Benchmark;

namespace Amethyst.App.Pages.Benchmark;

/// <summary>Test profiles to run, this PC, the newest result of each test and the last sessions.</summary>
public sealed class BenchOverviewPage : BenchPage
{
    private BenchProfile? _editing;
    private static (BenchHardware Hardware, BenchEnvironment Environment)? _pc;
    private readonly ContentControl _facts = new() { Focusable = false };

    public BenchOverviewPage(MainWindow main) : base(main, "Benchmark Lab", "Real workloads that measure this PC. Results are saved here only. Use them to compare this PC with itself, before and after a change.")
    {
        Actions.Children.Add(Layout.Button("Run Quick Test", "Primary", async (_, _) => await RunAsync(BenchCatalog.BuiltIn[0])));
        Loaded += async (_, _) =>
        {
            try { _pc ??= await Task.Run(() => (BenchConditions.Hardware(), BenchConditions.Environment())); }
            catch (Exception ex) { Amethyst.Core.Infrastructure.Log.Error("Benchmark hardware", ex); }
            ShowPc();
        };
    }

    /// <summary>For renderings with a made-up PC.</summary>
    internal static void Describe(BenchHardware h, BenchEnvironment e) => _pc = (h, e);

    private void ShowPc() => _facts.Content = _pc is not { } pc ? Layout.Empty("Reading the hardware…")
        : Layout.Facts(BenchExport.About(new BenchSession { Hardware = pc.Hardware, Environment = pc.Environment, BenchVersion = BenchCatalog.SuiteVersion, AppVersion = Amethyst.Core.AppInfo.Version }));

    protected override void Build(StackPanel body, List<BenchSession> sessions)
    {
        body.Children.Add(Layout.Section("Test profiles", BenchUi.Link("New profile", () => { _editing = new BenchProfile { Id = Guid.NewGuid().ToString("N"), Name = "My test" }; Refresh(); }), 0));
        if (_editing != null) body.Children.Add(Editor(_editing));
        var rows = new StackPanel();
        var all = BenchCatalog.BuiltIn.Concat(BenchStore.CustomProfiles()).ToList();
        for (var i = 0; i < all.Count; i++) rows.Children.Add(ProfileRow(all[i], i == all.Count - 1));
        body.Children.Add(Layout.Panel(rows));

        body.Children.Add(Layout.Section("This PC"));
        (_facts.Parent as Panel)?.Children.Remove(_facts);
        body.Children.Add(_facts);
        ShowPc();

        body.Children.Add(Layout.Section("Newest results"));
        var newest = BenchCatalog.Tests.Select(t => (Test: t, Found: sessions.Where(s => s.Origin == "local").SelectMany(s => s.Results.Select(r => (s, r))).FirstOrDefault(x => x.r.TestId == t.Id && x.r.Status == ResultStatus.Completed))).Where(x => x.Found.r != null).ToList();
        if (newest.Count == 0) body.Children.Add(Layout.Empty("Nothing has been measured yet. Quick Test takes about two minutes and covers the processor, graphics card, memory and system drive.", "\uEC4A"));
        else
        {
            var table = BenchUi.Table([130, 190, 0, 130], newest.Select(x => ((string[])[BenchCatalog.CategoryTitle(x.Test.Category), x.Found.r.Title, BenchUi.Brief(x.Found.r), x.Found.s.Started.ToString("g")], (System.Windows.Media.Brush?)Brushes2.Muted)).Prepend((["", "Test", "Main results", "Measured"], null)));
            foreach (var t in table.Children.OfType<TextBlock>().Where(t => Grid.GetColumn(t) is 1 or 2)) t.HorizontalAlignment = HorizontalAlignment.Left;
            body.Children.Add(Layout.Panel(table, new Thickness(16, 8, 16, 10)));
        }

        if (sessions.Count == 0) return;
        body.Children.Add(Layout.Section("Last sessions", BenchUi.Link("All sessions", () => Main.Navigate("benchhistory"))));
        var last = new StackPanel();
        var shown = sessions.Take(5).ToList();
        foreach (var s in shown) last.Children.Add(BenchHistoryPage.Row(s, s == shown[^1], null, null));
        body.Children.Add(Layout.Panel(last));
    }

    private Border ProfileRow(BenchProfile p, bool last)
    {
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = p.Name, Foreground = Brushes2.Get("Text.Strong") });
        var written = p.Steps.Sum(StorageSafety.MostWritten);
        text.Children.Add(Layout.Muted($"{(p.Description.Length > 0 ? p.Description + " " : "")}{p.Steps.Count} test{(p.Steps.Count == 1 ? "" : "s")}, about {BenchUi.Duration(p.Steps.Sum(BenchCatalog.EstimateSeconds))}{(written > 0 ? $", writes up to {written / 1e9:0.0} GB" : "")}.", 12.5));
        var side = new StackPanel { Orientation = Orientation.Horizontal };
        if (!p.BuiltIn)
        {
            side.Children.Add(Layout.Button("Edit", "Ghost", (_, _) => { _editing = p; Refresh(); }));
            side.Children.Add(Layout.Button("Delete", "Ghost", (_, _) => { if (Dialog.Confirm(Main, "Delete this profile?", p.Name + "\n\nSessions made with it are kept.", "Delete", DialogKind.Warning)) { BenchStore.DeleteProfile(p.Id); Refresh(); } }));
        }
        var run = Layout.Button("Run", "Secondary", async (_, _) => await RunAsync(p));
        AutomationProperties.SetName(run, "Run " + p.Name);
        side.Children.Add(run);
        return Layout.Expandable(text, side, () => Layout.Detail(p.Steps.Select((s, i) =>
        {
            var c = BenchCatalog.Clamp(s);
            var t = BenchCatalog.Find(s.TestId)!;
            return ($"{i + 1}. {BenchCatalog.CategoryTitle(t.Category)}", $"{t.Title}, {(c.Repeats > 1 ? $"{c.Repeats} repeats" : "once")}{(t.Sustained ? $", {BenchUi.Duration(c.Seconds!.Value)}" : "")}");
        }), 170), p.Name, last);
    }

    /// <summary>Puts a sequence of tests together. Nothing is stored until Save.</summary>
    private Border Editor(BenchProfile p)
    {
        var steps = p.Steps.Select(s => s.Copy()).ToList();
        var sp = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
        var name = new TextBox { Text = p.Name, Width = 320, MaxLength = 60, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(name, "Profile name");
        sp.Children.Add(BenchUi.Labelled("Name", name));
        var list = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        void Show()
        {
            list.Children.Clear();
            if (steps.Count == 0) list.Children.Add(Layout.Muted("No tests yet. Add them below; they run in this order.", 12.5));
            for (var i = 0; i < steps.Count; i++)
            {
                var (n, s, t) = (i, steps[i], BenchCatalog.Find(steps[i].TestId)!);
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var side = new StackPanel { Orientation = Orientation.Horizontal };
                DockPanel.SetDock(side, Dock.Right);
                if (t.Sustained) side.Children.Add(BenchUi.Pick("Length of " + t.Title, [("1 minute", 60.0), ("5 minutes", 300), ("10 minutes", 600), ("30 minutes", 1800), ("60 minutes", 3600)], s.Seconds ?? t.Seconds, v => s.Seconds = v, 120));
                else if (t.Id != "storage.sustained") side.Children.Add(BenchUi.Pick("Repeats of " + t.Title, new[] { 1, 3, 5, 10, 20 }.Select(v => (v == 1 ? "Once" : v + " repeats", v)), s.Repeats ?? t.Repeats, v => s.Repeats = v, 120));
                var up = Layout.Button("Move up", "Ghost", (_, _) => { (steps[n - 1], steps[n]) = (steps[n], steps[n - 1]); Show(); });
                up.IsEnabled = i > 0;
                side.Children.Add(up);
                side.Children.Add(Layout.Button("Remove", "Ghost", (_, _) => { steps.RemoveAt(n); Show(); }));
                row.Children.Add(side);
                row.Children.Add(new TextBlock { Text = $"{i + 1}. {BenchCatalog.CategoryTitle(t.Category)}: {t.Title}", VerticalAlignment = VerticalAlignment.Center });
                list.Children.Add(row);
            }
        }
        Show();
        sp.Children.Add(list);
        var add = new WrapPanel { Margin = new Thickness(-8, 0, 0, 14) };
        foreach (var t in BenchCatalog.Tests.Where(t => t.Runnable))
        {
            var b = Layout.Button($"{BenchCatalog.CategoryTitle(t.Category)}: {t.Title}", "Ghost", (_, _) => { if (steps.Count < 40) { steps.Add(new BenchStep { TestId = t.Id, Repeats = t.Repeats, Seconds = t.Sustained ? t.Seconds : null }); Show(); } }, t.Description, "\uE710");
            b.Margin = new Thickness(8, 0, 0, 4);
            add.Children.Add(b);
        }
        sp.Children.Add(add);
        var end = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-8, 0, 0, 0) };
        end.Children.Add(Layout.Button("Save profile", "Secondary", (_, _) =>
        {
            if (steps.Count == 0 || name.Text.Trim().Length == 0) { Dialog.Show(Main, "Not complete yet", "A profile needs a name and at least one test."); return; }
            BenchStore.SaveProfile(new BenchProfile { Id = p.Id, Name = name.Text.Trim(), Steps = steps });
            _editing = null;
            Refresh();
        }));
        end.Children.Add(Layout.Button("Cancel", "Ghost", (_, _) => { _editing = null; Refresh(); }));
        sp.Children.Add(end);
        var panel = Layout.Panel(sp);
        panel.Margin = new Thickness(0, 0, 0, 12);
        return panel;
    }
}
