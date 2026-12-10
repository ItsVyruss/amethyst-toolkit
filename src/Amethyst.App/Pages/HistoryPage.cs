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
    private readonly TextBox _search = new() { Width = 260, ToolTip = "Filter by area, title or result" };
    private IReadOnlyList<OperationRecord> _all = [];

    public HistoryPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("History",
            "What Amethyst has changed on this PC. Playbook runs can be rolled back here. To undo a tweak, switch it off on its page and apply: its original values were backed up when it was applied.");
        actions.Children.Add(Layout.Button("Open data folder", "Secondary", (_, _) => Native.OpenFolder(AppPaths.DataRoot), "History, backups and logs are kept here"));
        Content = root;

        body.Children.Add(Layout.Section("Playbook runs", 0));
        body.Children.Add(_runs);

        var head = new DockPanel { Margin = new Thickness(0, 22, 0, 8) };
        var box = new Grid { Height = 28 };
        var hint = new TextBlock { Text = "Filter changes", Foreground = Brushes2.Muted, FontSize = 12.5, Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        box.Children.Add(_search);
        box.Children.Add(hint);
        _search.TextChanged += (_, _) => hint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        DockPanel.SetDock(box, Dock.Right);
        head.Children.Add(box);
        head.Children.Add(new TextBlock { Text = "All changes", Style = (Style)FindResource("SectionTitle"), VerticalAlignment = VerticalAlignment.Center });
        body.Children.Add(head);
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
        if (runs.Count == 0) { _runs.Children.Add(Layout.Muted("No playbook has been applied yet.")); return; }
        var list = new StackPanel();
        for (var i = 0; i < runs.Count; i++)
        {
            var (entry, run) = runs[i];
            var g = new Grid { Margin = new Thickness(14, 8, 12, 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = run.Started.ToString("g"), Foreground = Brushes2.Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            var result = PlaybookExecutor.ResultOf(run);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = $"{run.Title} v{run.Version}", Foreground = Brushes2.Get("Text.Strong"), TextTrimming = TextTrimming.CharacterEllipsis });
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
                buttons.Children.Add(Layout.Button("Roll back", "Secondary", async (_, _) =>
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
        if (shown.Count == 0) { _changes.Children.Add(Layout.Muted(_all.Count == 0 ? "Nothing has been changed yet." : "Nothing matches.")); return; }
        _changes.Children.Add(Layout.Panel(Rows(shown)));
    }

    /// <summary>Operation rows, also used by the dashboard's recent activity.</summary>
    public static StackPanel Rows(IReadOnlyList<OperationRecord> records)
    {
        var list = new StackPanel();
        for (var i = 0; i < records.Count; i++)
        {
            var r = records[i];
            var g = new Grid { Margin = new Thickness(14, 7, 14, 7) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = r.Time.ToString("g"), Foreground = Brushes2.Muted, FontSize = 12 });
            var area = new TextBlock { Text = r.Area, Foreground = Brushes2.Muted, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 10, 0) };
            Grid.SetColumn(area, 1); g.Children.Add(area);
            var title = new TextBlock { Text = r.Title, Foreground = Brushes2.Get("Text"), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = string.IsNullOrWhiteSpace(r.Detail) ? null : r.Detail };
            Grid.SetColumn(title, 2); g.Children.Add(title);
            var outcome = new TextBlock
            {
                Text = r.Outcome.ToString(), FontSize = 12, Margin = new Thickness(12, 0, 0, 0),
                Foreground = r.Outcome switch { OperationOutcome.Success => Brushes2.Ok, OperationOutcome.Partial => Brushes2.Warn, OperationOutcome.Cancelled => Brushes2.Muted, _ => Brushes2.Bad },
            };
            Grid.SetColumn(outcome, 3); g.Children.Add(outcome);
            list.Children.Add(new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, i == records.Count - 1 ? 0 : 1), Child = g });
        }
        return list;
    }
}
