using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Playbooks;

namespace Amethyst.App.Pages;

/// <summary>
/// Everything Amethyst changed, newest first, and rollback for playbook runs. Tweaks are undone on their own page
/// (switch off, Apply changes) from the backup taken when they were applied; that's said here rather than
/// duplicated, so there is one way to undo each kind of change.
/// </summary>
public sealed class HistoryPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _runs = new();
    private readonly StackPanel _changes = new();
    private readonly TextBox _search;
    private IReadOnlyList<OperationRecord> _all = [];

    public HistoryPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("History & Rollback",
            "What Amethyst has changed on this PC. Playbook runs can be rolled back here; tweaks and services are rolled back under Backups.");
        actions.Children.Add(Layout.Button("Open data folder", "Secondary", (_, _) => Native.OpenFolder(AppPaths.DataRoot), "History, backups and logs are kept here", "\uE838"));
        Content = root;

        body.Children.Add(Layout.Section("Playbook runs", 0));
        body.Children.Add(_runs);

        body.Children.Add(Layout.Section("All changes", Layout.SearchBox("Filter by area, title or result", out _search, 300)));
        body.Children.Add(_changes);
        _search.TextChanged += (_, _) => FillChanges();
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        var (runs, all) = await Task.Run(() =>
        {
            var list = new List<(PlaybookEntry Entry, PlaybookRun Run)>();
            foreach (var e in PlaybookLibrary.All())
                foreach (var r in PlaybookExecutor.Runs(e.Id).Take(20)) list.Add((e, r));
            return (list.OrderByDescending(x => x.Run.Started).ToList(), OperationHistory.Recent(500));
        });
        _all = all;
        FillRuns(runs);
        FillChanges();
    }

    private void FillRuns(List<(PlaybookEntry Entry, PlaybookRun Run)> runs)
    {
        _runs.Children.Clear();
        if (runs.Count == 0) { _runs.Children.Add(Layout.Empty("No playbook has been applied yet. Runs appear here with a Roll back button.", "\uE81C")); return; }
        var list = new StackPanel();
        for (var i = 0; i < runs.Count; i++)
        {
            var (entry, run) = runs[i];
            var g = new Grid { Margin = new Thickness(16, 12, 16, 12) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = run.Started.ToString("g"), Foreground = Brushes2.Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            var result = PlaybookExecutor.ResultOf(run);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = $"{run.Title} v{run.Version}" + (run.Repair ? "  ·  Fixes from PC Checker" : ""), Foreground = Brushes2.Get("Text.Strong"), TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock
            {
                Text = (run.RolledBack ? "Rolled back  ·  " : "") + PlaybookExecutor.Summarize(run), FontSize = 11.5, TextWrapping = TextWrapping.Wrap,
                Foreground = run.RolledBack ? Brushes2.Muted : result == OperationOutcome.Success ? Brushes2.Get("Text.Soft") : Brushes2.Warn,
            });
            Grid.SetColumn(text, 1); g.Children.Add(text);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var id = entry.Id;
            buttons.Children.Add(Layout.Button("Open", "Ghost", (_, _) => { _main.Navigate("playbooks"); (_main.PageHost.Content as PlaybooksPage)?.Select(id); }));
            if (!run.RolledBack && run.Rollback.Count > 0)
            {
                var r = run;
                buttons.Children.Add(Layout.Button("Roll back", "Danger", async (_, _) =>
                {
                    if (!Dialog.Confirm(_main, "Roll back this run?", $"{r.Rollback.Count} registry, service and task change(s) will be restored to their earlier values. Commands, deleted files and removed apps can't be restored.", "Roll back", DialogKind.Warning)) return;
                    var res = await Jobs.RunAsync(_main, new PlaybookRollbackJob { Title = $"Roll back {r.Title}", RunId = r.RunId }, needsAdmin: true, wantsRestorePoint: false);
                    if (res != null) Jobs.ShowResults(_main, "Playbook rollback", res);
                    await LoadAsync();
                }));
            }
            Grid.SetColumn(buttons, 2); g.Children.Add(buttons);
            list.Children.Add(new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, i == runs.Count - 1 ? 0 : 1), Child = g });
        }
        _runs.Children.Add(Layout.Panel(list));
    }

    private void FillChanges()
    {
        _changes.Children.Clear();
        var words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = _all.Where(r => words.All(w => $"{r.Area} {r.Title} {r.Outcome} {r.Detail}".Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        if (shown.Count == 0) { _changes.Children.Add(Layout.Empty(_all.Count == 0 ? "Nothing has been changed yet." : "Nothing matches the filter.", "\uE81C")); return; }
        _changes.Children.Add(Layout.Panel(Rows(shown)));
    }

    public static (string Word, Tone Tone) OutcomeLabel(OperationOutcome o) => o switch
    {
        OperationOutcome.Success => ("Done", Tone.Ok), OperationOutcome.Partial => ("Partly done", Tone.Warn),
        OperationOutcome.Cancelled => ("Cancelled", Tone.Neutral), _ => ("Failed", Tone.Bad),
    };

    public static StackPanel Rows(IReadOnlyList<OperationRecord> records)
    {
        var list = new StackPanel();
        for (var i = 0; i < records.Count; i++)
        {
            var r = records[i];
            var g = new Grid { Margin = new Thickness(16, 10, 16, 10) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = r.Time.ToString("g"), Foreground = Brushes2.Muted, FontSize = 12 });
            var area = new TextBlock { Text = r.Area, Foreground = Brushes2.Muted, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 10, 0) };
            Grid.SetColumn(area, 1); g.Children.Add(area);
            var title = new TextBlock { Text = r.Title, Foreground = Brushes2.Get("Text"), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = string.IsNullOrWhiteSpace(r.Detail) ? null : r.Detail };
            Grid.SetColumn(title, 2); g.Children.Add(title);
            var (word, tone) = OutcomeLabel(r.Outcome);
            var outcome = new TextBlock { Text = word, FontSize = 12, Foreground = tone == Tone.Ok ? Brushes2.Muted : Layout.ToneBrush(tone), Margin = new Thickness(12, 0, 0, 0), ToolTip = string.IsNullOrWhiteSpace(r.Detail) ? null : r.Detail };
            Grid.SetColumn(outcome, 3); g.Children.Add(outcome);
            list.Children.Add(new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, i == records.Count - 1 ? 0 : 1), Child = g });
        }
        return list;
    }
}
