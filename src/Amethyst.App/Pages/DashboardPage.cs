using System.Windows;
using System.Windows.Controls;
using Amethyst.Core;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Playbooks;
using Amethyst.Core.SystemInfo;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>A short overview. Deliberately not a monitoring dashboard: everything is read once.</summary>
public sealed class DashboardPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _body;

    public DashboardPage(MainWindow main)
    {
        _main = main;
        var (root, body, _) = Layout.Page("Dashboard", "Your system at a glance and what Amethyst has changed.");
        _body = body;
        Content = root;
        Loaded += (_, _) => Refresh();
    }

    public async void Refresh()
    {
        var (info, applied, total) = await Task.Run(() =>
        {
            var engine = new TweakEngine();
            var toggles = DefinitionCatalog.Default.Categories.SelectMany(c => c.Tweaks).Where(t => t.Kind == TweakKind.Toggle).ToList();
            var appliedCount = toggles.Count(t => engine.Evaluate(t).Status == TweakStatus.Applied);
            return (SystemInfoService.Collect(), appliedCount, toggles.Count);
        });
        _body.Children.Clear();

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        var system = new StackPanel();
        system.Children.Add(Layout.Section("System", 0));
        var gpu = info.Gpus.FirstOrDefault(g => g.NvidiaVersion != null) ?? info.Gpus.FirstOrDefault();
        var sys = new StackPanel();
        sys.Children.Add(Layout.Row("Windows", info.Windows));
        sys.Children.Add(Layout.Row("Processor", $"{info.Cpu} ({info.Cores} cores, {info.Threads} threads)"));
        sys.Children.Add(Layout.Row("Memory", Maintenance.FormatBytes(info.MemoryBytes)));
        sys.Children.Add(Layout.Row("Graphics", string.Join("\n", info.Gpus.Select(g => g.Name))));
        sys.Children.Add(Layout.Row("NVIDIA driver", info.NvidiaDriver ?? "Not installed", last: true));
        system.Children.Add(Layout.Panel(sys));
        grid.Children.Add(system);

        var status = new StackPanel();
        status.Children.Add(Layout.Section("Amethyst", 0));
        var st = new StackPanel();
        st.Children.Add(Layout.Row("Version", AppInfo.Version + (AppPaths.IsPortable ? " (portable)" : "")));
        var update = _main.AvailableUpdate;
        st.Children.Add(Layout.Row("App update", update != null ? $"{update.Version} available" : AppSettings.Current.LastUpdateError is { } err ? "Check failed: " + err : AppSettings.Current.LastUpdateCheck is { } t ? $"Up to date (checked {t:g})" : "Not checked yet",
            valueBrush: update != null ? Brushes2.Accent : null));
        st.Children.Add(Layout.Row("Tweaks applied", $"{applied} of {total}"));
        var playbooks = PlaybookLibrary.All();
        var pbUpdates = playbooks.Count(p => p.Update != null);
        st.Children.Add(Layout.Row("Playbooks", playbooks.Count == 0 ? "None imported" : $"{playbooks.Count} imported{(pbUpdates > 0 ? $", {pbUpdates} update{(pbUpdates == 1 ? "" : "s")} available" : "")}",
            valueBrush: pbUpdates > 0 ? Brushes2.Accent : null));
        st.Children.Add(Layout.Row("Administrator", Admin.IsElevated ? "Running elevated" : "Not elevated. Windows asks when a change needs it.", last: true));
        status.Children.Add(Layout.Panel(st));
        Grid.SetColumn(status, 2);
        grid.Children.Add(status);
        _body.Children.Add(grid);

        _body.Children.Add(Layout.Section("Recent operations", 22));
        var recent = OperationHistory.Recent(12);
        var list = new StackPanel();
        if (recent.Count == 0) list.Children.Add(new TextBlock { Text = "Nothing has been changed yet.", Style = (Style)FindResource("Muted"), Margin = new Thickness(16, 12, 16, 12) });
        for (var i = 0; i < recent.Count; i++)
        {
            var r = recent[i];
            var g = new Grid { Margin = new Thickness(16, 8, 16, 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = r.Time.ToString("g"), Foreground = Brushes2.Muted, FontSize = 12 });
            var area = new TextBlock { Text = r.Area, Foreground = Brushes2.Muted, FontSize = 12 };
            Grid.SetColumn(area, 1); g.Children.Add(area);
            var title = new TextBlock { Text = r.Title, Foreground = Brushes2.Get("Text"), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = r.Detail };
            Grid.SetColumn(title, 2); g.Children.Add(title);
            var outcome = new TextBlock
            {
                Text = r.Outcome.ToString(), FontSize = 12, Margin = new Thickness(12, 0, 0, 0),
                Foreground = r.Outcome switch { OperationOutcome.Success => Brushes2.Ok, OperationOutcome.Partial => Brushes2.Warn, OperationOutcome.Cancelled => Brushes2.Muted, _ => Brushes2.Bad },
            };
            Grid.SetColumn(outcome, 3); g.Children.Add(outcome);
            list.Children.Add(new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, i == recent.Count - 1 ? 0 : 1), Child = g });
        }
        _body.Children.Add(Layout.Panel(list));
    }
}
