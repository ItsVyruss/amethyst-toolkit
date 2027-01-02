using System.IO;
using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Benchmark;
using Microsoft.Win32;

namespace Amethyst.App.Pages.Benchmark;

/// <summary>Every saved session with its results, how a number changed over time, and files to take away.</summary>
public sealed class BenchHistoryPage : BenchPage
{
    private const int Page = 30;
    private static string? _metric;
    private int _shown = Page;

    public BenchHistoryPage(MainWindow main) : base(main, "Benchmark History", "Sessions saved on this PC. Nothing is uploaded; to share a result, export a file.")
    {
        Actions.Children.Add(Layout.Button("Import session", "Secondary", (_, _) => Import(), "A session exported as JSON, from this PC or another"));
        Actions.Children.Add(Layout.Button("Export all", "Secondary", (_, _) => BenchUi.SaveFile(Main, $"Amethyst benchmarks {DateTime.Now:yyyy-MM-dd}.csv", BenchUi.CsvFilter, () => BenchExport.Csv(BenchHost.Sessions())), "Every result of every session in one CSV table"));
    }

    protected override void Build(StackPanel body, List<BenchSession> sessions)
    {
        if (sessions.Count == 0) { body.Children.Add(Layout.Empty("No sessions yet. Everything you measure is saved here.", "\uE81C")); return; }
        Trend(body, sessions);
        body.Children.Add(Layout.Section($"Sessions ({sessions.Count})"));
        var rows = new StackPanel();
        var shown = sessions.Take(_shown).ToList();
        foreach (var s in shown) rows.Children.Add(Row(s, s == shown[^1], Main, Refresh));
        body.Children.Add(Layout.Panel(rows));
        if (sessions.Count <= _shown) return;
        var more = Layout.Button($"Show {Math.Min(Page, sessions.Count - _shown)} more", "Ghost", (_, _) => { _shown += Page; Refresh(); });
        more.HorizontalAlignment = HorizontalAlignment.Left;
        more.Margin = new Thickness(0, 8, 0, 0);
        body.Children.Add(more);
    }

    /// <summary>Only results with the same settings, test version and hardware share a line. Each such set is an entry of its own.</summary>
    private void Trend(StackPanel body, List<BenchSession> sessions)
    {
        var sets = (from s in sessions.AsEnumerable().Reverse() where s.Origin == "local" from r in s.Results where r.Status == ResultStatus.Completed from m in r.Metrics where m.Primary
                    group (s, r, m) by $"{s.Hardware.Cpu}|{string.Join("+", s.Hardware.Gpus)}|{r.ConfigKey}|{m.Key}" into g where g.Count() > 1 select (g.Key, List: g.ToList())).ToList();
        if (sets.Count == 0) return;
        if (sets.All(x => x.Key != _metric)) _metric = sets.MaxBy(x => x.List.Count).Key;
        var names = sets.Select(x => (Name: $"{x.List[^1].r.Title}: {x.List[^1].m.Label}", x.Key, Count: x.List.Count)).ToList();
        // The same number with different settings would otherwise be listed twice under one name.
        var pick = BenchUi.Pick("Result to show", names.Select((n, i) => (n.Name + (names.Count(o => o.Name == n.Name) > 1 ? $" (settings {names.Take(i + 1).Count(o => o.Name == n.Name)})" : "") + $", {n.Count} sessions", n.Key)), _metric!, v => { _metric = v; Refresh(); }, 380);
        body.Children.Add(Layout.Section("Over time", pick, 0));
        var set = sets.First(x => x.Key == _metric).List;
        var unit = set[0].m.Unit;
        var sp = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
        sp.Children.Add(new BenchPlot(Enumerable.Range(0, set.Count).Select(i => (double)i).ToList(), set.Select(x => x.m.Mean).ToList(), PlotKind.Points, v => BenchCompare.Format(v, unit), _ => "", set.Select(x => x.s.Started.ToString("g")).ToList()) { Height = 190 });
        var note = Layout.Muted($"{(set[0].m.Better == Amethyst.Core.Diagnostics.MetricBetter.Lower ? "Lower" : "Higher")} is better. Only sessions with the same hardware, settings and test version are on this line. Use Comparisons to tell a change from chance.", 12);
        note.Margin = new Thickness(0, 8, 0, 0);
        sp.Children.Add(note);
        body.Children.Add(Layout.Panel(sp));
    }

    /// <param name="main">Null for a row without actions, as on the overview.</param>
    internal static Border Row(BenchSession s, bool last, MainWindow? main, Action? changed)
    {
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = s.Name, Foreground = Brushes2.Get("Text.Strong"), TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(Layout.Muted($"{s.Started:g}, {s.Results.Count(r => r.Status == ResultStatus.Completed)} of {s.Results.Count} tests with a result" + (s.Origin == "imported" ? ", imported" : ""), 12.5));
        var pill = Layout.Pill(BenchExport.StatusText(s.Status), s.Status switch { SessionStatus.Completed => Tone.Ok, SessionStatus.Running => Tone.Accent, SessionStatus.Failed => Tone.Bad, SessionStatus.Cancelled => Tone.Neutral, _ => Tone.Warn });
        return Layout.Expandable(text, pill, () => Details(s, main, changed), s.Name, last);
    }

    private static StackPanel Details(BenchSession s, MainWindow? main, Action? changed)
    {
        var sp = new StackPanel();
        if (changed != null && s.Status != SessionStatus.Running)
        {
            var bar = new WrapPanel { Margin = new Thickness(-8, 0, 0, 12) };
            bar.Children.Add(Layout.Button("Report", "Secondary", (_, _) => BenchUi.SaveFile(main, s.Name + ".html", BenchUi.HtmlFilter, () => BenchExport.Report(s))));
            bar.Children.Add(Layout.Button("CSV", "Secondary", (_, _) => BenchUi.SaveFile(main, s.Name + ".csv", BenchUi.CsvFilter, () => BenchExport.Csv([s]))));
            bar.Children.Add(Layout.Button("JSON", "Secondary", (_, _) => BenchUi.SaveFile(main, s.Name + ".json", BenchUi.JsonFilter, () => BenchExport.ToJson(s))));
            var missing = BenchExport.MissingForSharing(s);
            var share = Layout.Button("Shareable file", "Secondary", (_, _) => BenchUi.SaveFile(main, "Amethyst shared result.json", BenchUi.JsonFilter, () => BenchExport.ToJson(BenchExport.ForSharing(s))),
                missing.Count > 0 ? "It lacks " + string.Join(", ", missing) + "." : "JSON with the hardware, versions and settings others need to compare, without your notes, tweaks or games");
            share.IsEnabled = missing.Count == 0;
            ToolTipService.SetShowOnDisabled(share, true);
            bar.Children.Add(share);
            bar.Children.Add(Layout.Button("Rename", "Ghost", (_, _) => { if (Dialog.Prompt(main, "Rename session", "", s.Name) is { } n) { BenchStore.SetNotes(s.Id, n, s.Notes); changed(); } }));
            bar.Children.Add(Layout.Button(s.Notes.Length > 0 ? "Edit note" : "Add note", "Ghost", (_, _) => { if (Dialog.Prompt(main, "Note", "Anything worth remembering about this session.", s.Notes) is { } n) { BenchStore.SetNotes(s.Id, s.Name, n); changed(); } }));
            bar.Children.Add(Layout.Button("Delete", "Ghost", (_, _) =>
            {
                if (!Dialog.Confirm(main, "Delete this session?", s.Name + "\n\nIts results can't be brought back.", "Delete", DialogKind.Warning)) return;
                try { BenchStore.Delete(s.Id); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Dialog.Show(main, "The session couldn't be deleted", ex.Message, DialogKind.Error); }
                BenchHost.NotifySaved();
            }));
            sp.Children.Add(bar);
        }
        if (s.Notes.Length > 0) { var n = Layout.Notice(s.Notes); n.Margin = new Thickness(0, 0, 0, 12); sp.Children.Add(n); }
        foreach (var p in s.Preflight.Where(p => p.Level == PreflightLevel.Warning)) { var n = Layout.Notice(p.Detail, Tone.Warn); n.Margin = new Thickness(0, 0, 0, 8); sp.Children.Add(n); }
        foreach (var r in s.Results)
        {
            var head = new StackPanel();
            head.Children.Add(new TextBlock { Text = $"{BenchCatalog.CategoryTitle(r.Category)}: {r.Title}", Foreground = Brushes2.Get("Text") });
            head.Children.Add(new TextBlock { Text = BenchUi.Brief(r), FontSize = 12.5, Foreground = r.Status == ResultStatus.Completed ? Brushes2.Accent : Brushes2.Warn, TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(Layout.Expandable(head, null, () => BenchUi.Result(r), r.Title));
        }
        sp.Children.Add(new TextBlock { Text = "The PC at the time", FontWeight = FontWeights.SemiBold, Foreground = Brushes2.Get("Text.Strong"), FontSize = 12.5, Margin = new Thickness(0, 16, 0, 4) });
        sp.Children.Add(Layout.Detail(BenchExport.About(s).Append(("Tweaks applied", string.Join(", ", s.Optimizations.Where(o => o.Key.StartsWith("Tweak: ", StringComparison.Ordinal) && o.Value == "Applied").Select(o => o.Key[7..])))), 150));
        return sp;
    }

    private void Import()
    {
        var d = new OpenFileDialog { Filter = BenchUi.JsonFilter, Title = "Import session" };
        if (d.ShowDialog(Main) != true) return;
        try { BenchStore.Import(d.FileName); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { Dialog.Show(Main, "It couldn't be imported", ex.Message, DialogKind.Warning); }
        BenchHost.NotifySaved();
    }
}
