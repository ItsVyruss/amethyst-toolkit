using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Benchmark;

namespace Amethyst.App.Pages.Benchmark;

/// <summary>Before-and-after comparisons: guided ones that run the same tests on both sides, and any two saved sessions.</summary>
public sealed class BenchComparePage : BenchPage
{
    private static string? _open;
    private bool _creating;
    private string? _before, _after;

    public BenchComparePage(MainWindow main) : base(main, "Benchmark Comparisons", "Measure, change one thing, restart if it needs it, and measure again. A change is only called better or worse when the numbers rule out chance.")
    {
        Actions.Children.Add(Layout.Button("New comparison", "Primary", (_, _) => { _creating = true; Refresh(); }));
    }

    protected override void Build(StackPanel body, List<BenchSession> sessions)
    {
        if (_creating) body.Children.Add(Creator());
        var experiments = BenchStore.Experiments();
        if (experiments.Count == 0 && !_creating) body.Children.Add(Layout.Empty("No comparisons yet. Start one before you change a setting: it takes the first measurements, waits while you make the change, and then takes the rest.", "\uE9D9"));
        foreach (var e in experiments) body.Children.Add(Experiment(e, sessions, e.Id == (_open ?? experiments[0].Id)));

        body.Children.Add(Layout.Section("Compare two sessions"));
        var usable = sessions.Where(s => s.Results.Any(r => r.Status == ResultStatus.Completed)).ToList();
        if (usable.Count < 2) { body.Children.Add(Layout.Empty("This needs two saved sessions.", "\uE81C")); return; }
        if (usable.All(s => s.Id != _before) || usable.All(s => s.Id != _after))
        {
            // The newest two that have a test in common.
            static IEnumerable<string> Keys(BenchSession s) => s.Results.Where(r => r.Status == ResultStatus.Completed).Select(r => r.ConfigKey);
            var pair = usable.Select((s, i) => (After: s, Before: usable.Skip(i + 1).FirstOrDefault(o => Keys(o).Intersect(Keys(s)).Any()))).FirstOrDefault(p => p.Before != null);
            (_before, _after) = ((pair.Before ?? usable[1]).Id, (pair.After ?? usable[0]).Id);
        }
        var items = usable.Select(s => ($"{s.Name} ({s.Started:g})", s.Id)).ToList();
        var pick = new WrapPanel();
        pick.Children.Add(BenchUi.Labelled("Before", BenchUi.Pick("Before", items, _before!, v => { _before = v; Refresh(); }, 360)));
        pick.Children.Add(BenchUi.Labelled("After", BenchUi.Pick("After", items, _after!, v => { _after = v; Refresh(); }, 360)));
        body.Children.Add(pick);
        if (_before == _after) body.Children.Add(Layout.Notice("Pick two different sessions."));
        else body.Children.Add(Comparison(Main, BenchCompare.Compare([usable.First(s => s.Id == _before)], [usable.First(s => s.Id == _after)]), "Benchmark comparison"));
    }

    private Border Creator()
    {
        var profiles = BenchCatalog.BuiltIn.Concat(BenchStore.CustomProfiles()).ToList();
        var (profile, runs) = (profiles[0], 3);
        var sp = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
        var name = new TextBox { Width = 360, MaxLength = 80, HorizontalAlignment = HorizontalAlignment.Left };
        System.Windows.Automation.AutomationProperties.SetName(name, "What you are going to change");
        sp.Children.Add(BenchUi.Labelled("What you are going to change, such as \"High performance power plan\"", name));
        var options = new WrapPanel();
        options.Children.Add(BenchUi.Labelled("Tests", BenchUi.Pick("Tests", profiles.Select(p => (p.Name, p)), profile, v => profile = v, 220)));
        options.Children.Add(BenchUi.Labelled("Sessions before and after", BenchUi.Pick("Sessions before and after", [("1 (gives a hint only)", 1), ("3 (recommended)", 3), ("5", 5), ("10", 10)], runs, v => runs = v, 190)));
        sp.Children.Add(options);
        var end = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-8, 0, 0, 0) };
        end.Children.Add(Layout.Button("Create", "Secondary", (_, _) =>
        {
            if (name.Text.Trim().Length == 0) { Dialog.Show(Main, "Not complete yet", "Write down what you are going to change, so you know later what was compared."); return; }
            var e = new BenchExperiment { Id = BenchStore.NewId(), Name = name.Text.Trim(), Created = DateTime.Now, ProfileName = profile.Name, Steps = profile.Steps.Select(s => s.Copy()).ToList(), RunsPerSide = runs };
            BenchStore.SaveExperiment(e);
            (_creating, _open) = (false, e.Id);
            Refresh();
        }));
        end.Children.Add(Layout.Button("Cancel", "Ghost", (_, _) => { _creating = false; Refresh(); }));
        sp.Children.Add(end);
        var panel = Layout.Panel(sp);
        panel.Margin = new Thickness(0, 0, 0, 12);
        return panel;
    }

    private Border Experiment(BenchExperiment e, List<BenchSession> sessions, bool open)
    {
        // Sessions can be deleted from the history.
        List<BenchSession> Side(List<string> ids) => ids.Select(id => sessions.FirstOrDefault(s => s.Id == id)).OfType<BenchSession>().ToList();
        List<BenchSession> before = Side(e.Before), after = Side(e.After);
        var comparison = before.Count > 0 && after.Count > 0 ? BenchCompare.Compare(before, after) : null;
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = e.Name, Foreground = Brushes2.Get("Text.Strong") });
        text.Children.Add(Layout.Muted($"{e.ProfileName}, {before.Count} of {e.RunsPerSide} before, {after.Count} of {e.RunsPerSide} after{(comparison != null ? ". " + comparison.Headline : "")}", 12.5));
        var delete = Layout.Button("Delete", "Ghost", (_, _) => { if (Dialog.Confirm(Main, "Delete this comparison?", e.Name + "\n\nIts sessions stay in the history.", "Delete", DialogKind.Warning)) { BenchStore.DeleteExperiment(e.Id); Refresh(); } });
        var row = Layout.Panel(Layout.Expandable(text, delete, () =>
        {
            var sp = new StackPanel();
            var (baseline, done) = (before.Count >= e.RunsPerSide, after.Count >= e.RunsPerSide);
            var steps = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            void Step(int n, string what, bool finished, UIElement? action)
            {
                var d = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                if (action != null) { DockPanel.SetDock(action, Dock.Right); d.Children.Add(action); }
                d.Children.Add(new TextBlock { Text = $"{n}.  {what}" + (finished ? "  Done." : ""), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes2.Get(finished ? "Text.Muted" : "Text") });
                steps.Children.Add(d);
            }
            Button Run(bool isAfter, int n) => Layout.Button(n == 0 ? "Measure" : "Measure again", "Secondary", async (_, _) =>
            {
                _open = e.Id;
                await BenchHost.RunAsync(Main, new BenchProfile { Id = "comparison", Name = e.ProfileName, Steps = e.Steps.Select(s => s.Copy()).ToList() }, $"{e.Name}, {(isAfter ? "after" : "before")} {n + 1}", (e, isAfter));
            });
            Step(1, $"Measure {e.RunsPerSide} time{(e.RunsPerSide == 1 ? "" : "s")} as the PC is now ({before.Count} so far).", baseline, after.Count == 0 ? Run(false, before.Count) : null);
            Step(2, "Make the change, and only that one. Restart if it needs it. This comparison is still here afterwards.", after.Count > 0, baseline && after.Count == 0 ? Layout.Button("Open Tweaks", "Ghost", (_, _) => Main.Navigate("optimization")) : null);
            Step(3, $"Measure {e.RunsPerSide} time{(e.RunsPerSide == 1 ? "" : "s")} again, with the same programs open ({after.Count} so far).", done, before.Count > 0 ? Run(true, after.Count) : null);
            sp.Children.Add(steps);
            if (comparison != null) sp.Children.Add(Comparison(Main, comparison, e.Name));
            return sp;
        }, e.Name, last: true, open: open));
        row.Margin = new Thickness(0, 0, 0, 12);
        return row;
    }

    /// <summary>The verdict, what to keep in mind, every number and the settings that differ.</summary>
    internal static StackPanel Comparison(MainWindow main, BenchComparison c, string name)
    {
        var sp = new StackPanel();
        var tone = c.Headline switch { "Improved" => Tone.Ok, "Got worse" => Tone.Bad, "Probably got worse" or "Not comparable" => Tone.Warn, _ => Tone.Neutral };
        var export = Layout.Button("Export report", "Secondary", (_, _) => BenchUi.SaveFile(main, $"{name}.html", BenchUi.HtmlFilter, () => BenchExport.Report(c, name)));
        sp.Children.Add(Layout.Notice($"{c.Headline}. {c.Explanation}", tone, export));
        foreach (var i in c.Issues)
        {
            var t = new TextBlock { Text = i.Text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Foreground = i.Blocks ? Brushes2.Warn : Brushes2.Muted };
            sp.Children.Add(t);
        }
        foreach (var test in c.Metrics.GroupBy(m => m.TestId))
        {
            sp.Children.Add(new TextBlock { Text = $"{BenchCatalog.CategoryTitle(test.First().Category)}: {test.First().Test}", FontWeight = FontWeights.SemiBold, Foreground = Brushes2.Get("Text.Strong"), Margin = new Thickness(0, 18, 0, 2) });
            var g = BenchUi.Table([0, 98, 98, 98, 64, 152], test.Select(m => ((string[])[m.Label, BenchCompare.Format(m.BeforeMean, m.Unit), BenchCompare.Format(m.AfterMean, m.Unit), BenchExport.Signed(m.Difference, m.Unit), m.Percent is { } p ? BenchExport.Signed(p, "%") : "–", BenchCompare.VerdictText(m.Verdict)],
                (System.Windows.Media.Brush?)Layout.ToneBrush(BenchUi.ToneOf(m.Verdict)))).Prepend((["", "Before", "After", "Difference", "Change", "Conclusion"], null)), lastIsText: true);
            // Pointing at a conclusion says what it rests on.
            var rows = test.ToList();
            foreach (var t in g.Children.OfType<TextBlock>().Where(t => Grid.GetColumn(t) == 5 && Grid.GetRow(t) > 0))
                if (rows[Grid.GetRow(t) - 1] is { Why.Length: > 0 } m) t.ToolTip = m.Why + (m is { Low: { } low, High: { } high } && double.IsFinite(low) ? $"\nThe true change lies between {BenchExport.Signed(low, "%")} and {BenchExport.Signed(high, "%")}, as far as these measurements can tell." : "");
            sp.Children.Add(g);
        }
        sp.Children.Add(new TextBlock { Text = "Settings that differ", FontWeight = FontWeights.SemiBold, Foreground = Brushes2.Get("Text.Strong"), Margin = new Thickness(0, 18, 0, 4) });
        sp.Children.Add(c.Changes.Count == 0 ? Layout.Muted("None of the tweaks, services, startup apps and power plans that Amethyst knows. If you changed something else, such as a BIOS or game setting, that can still be the cause.", 12.5)
            : Layout.Detail(c.Changes.Select(x => (x.Name, $"{x.Before} → {x.After}")), 300));
        return sp;
    }
}
