using System.IO;
using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Diagnostics;
using Microsoft.Win32;

namespace Amethyst.App.Pages;

/// <summary>Before-and-after measurements. A snapshot is taken only when asked, and differences within normal variation are called that.</summary>
public sealed class ComparePage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _result = new();
    private readonly StackPanel _list = new();
    private readonly TextBlock _progress = new() { Foreground = Brushes2.Muted, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _disk = new() { Content = "Also test the system drive (writes a 128 MB temporary file)", VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _before = new() { Width = 300 }, _after = new() { Width = 300 };
    private readonly Button _take;
    private List<SystemSnapshot> _all = [];
    private CancellationTokenSource? _cts;

    public ComparePage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Before and After",
            "Take a snapshot, make a change, restart if it needs one, then take another. Leave the PC alone while it measures (about 20 seconds). Snapshots stay on this PC.");
        _take = Layout.Button("Take snapshot", "Primary", async (_, _) => await TakeAsync());
        actions.Children.Add(_take);
        var options = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
        DockPanel.SetDock(_progress, Dock.Right);
        options.Children.Add(_progress);
        options.Children.Add(_disk);
        body.Children.Add(options);
        body.Children.Add(_result);
        body.Children.Add(_list);
        Content = root;
        _before.SelectionChanged += (_, _) => Compare();
        _after.SelectionChanged += (_, _) => Compare();
        System.Windows.Automation.AutomationProperties.SetName(_before, "Before");
        System.Windows.Automation.AutomationProperties.SetName(_after, "After");
        Loaded += (_, _) => Load();
        Unloaded += (_, _) => _cts?.Cancel();
    }

    private static string Label(SystemSnapshot s) => $"{s.Name}, {s.Taken:g}";

    private void Load()
    {
        _all = Snapshots.All();
        foreach (var c in new[] { _before, _after })
        {
            c.Items.Clear();
            foreach (var s in _all) c.Items.Add(new ComboBoxItem { Content = Label(s), Tag = s });
        }
        if (_all.Count >= 2) { _before.SelectedIndex = 1; _after.SelectedIndex = 0; }
        Compare();
        _list.Children.Clear();
        _list.Children.Add(Layout.Section("Snapshots"));
        if (_all.Count == 0) { _list.Children.Add(Layout.Empty("No snapshots yet. Take one before you change anything.", "\uE9D9")); return; }
        var rows = new StackPanel();
        for (var i = 0; i < _all.Count; i++)
        {
            var s = _all[i];
            var title = new TextBlock { Text = Label(s), Foreground = Brushes2.Get("Text.Strong"), TextTrimming = TextTrimming.CharacterEllipsis };
            var delete = Layout.Button("Delete", "Ghost", (_, _) =>
            {
                if (!Dialog.Confirm(_main, "Delete this snapshot?", Label(s), "Delete", DialogKind.Warning)) return;
                try { Snapshots.Delete(s.Id); } catch (IOException ex) { Dialog.Show(_main, "The snapshot couldn't be deleted", ex.Message, DialogKind.Error); }
                Load();
            });
            rows.Children.Add(Layout.Expandable(title, delete, () => Layout.Detail(
                [.. s.Metrics.Select(m => (m.Label, Snapshots.Format(m.Value, m.Unit))), ("Windows", s.Windows), ("Uptime", $"{s.UptimeMinutes / 60:0.0} hours"), ("Notes", string.Join("\n", s.Notes))], 230), title.Text, i == _all.Count - 1));
        }
        _list.Children.Add(Layout.Panel(rows));
    }

    private async Task TakeAsync()
    {
        if (_cts != null) { _cts.Cancel(); return; }
        if (QuietMode.FullScreenAppActive) { Dialog.Show(_main, "A full-screen app is running", "Close it first, or the measurements would mostly show what it is doing."); return; }
        var name = Dialog.Prompt(_main, "Take snapshot", "Name it after what is different, for example \"Before\" or \"SysMain off\".", _all.Count == 0 ? "Before" : "After", "Start");
        if (string.IsNullOrWhiteSpace(name)) return;
        using var cts = _cts = new CancellationTokenSource();
        _take.Content = "Stop";
        try
        {
            await Snapshots.TakeAsync(name.Trim(), _disk.IsChecked == true, new Progress<string>(t => _progress.Text = t), cts.Token);
            _progress.Text = "";
        }
        catch (OperationCanceledException) { _progress.Text = "Stopped. Nothing was saved."; }
        catch (Exception ex) { _progress.Text = ""; Dialog.Show(_main, "The snapshot couldn't be taken", ex.Message, DialogKind.Error); }
        finally { _cts = null; _take.Content = "Take snapshot"; }
        Load();
    }

    private void Compare()
    {
        (_before.Parent as Panel)?.Children.Remove(_before);
        (_after.Parent as Panel)?.Children.Remove(_after);
        _result.Children.Clear();
        if (_all.Count < 2) return;
        var pick = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        foreach (var (word, combo) in new[] { ("Before", _before), ("After", _after) })
        {
            var pair = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 24, 8) };
            pair.Children.Add(new TextBlock { Text = word, Width = 48, Foreground = Brushes2.Muted, VerticalAlignment = VerticalAlignment.Center });
            pair.Children.Add(combo);
            pick.Children.Add(pair);
        }
        _result.Children.Add(pick);
        if ((_before.SelectedItem as ComboBoxItem)?.Tag is not SystemSnapshot b || (_after.SelectedItem as ComboBoxItem)?.Tag is not SystemSnapshot a) return;
        if (a == b) { _result.Children.Add(Layout.Notice("Pick two different snapshots.")); return; }

        var c = Snapshots.Compare(b, a);
        var export = new Button { Style = (Style)FindResource("Link"), Content = "Export report" };
        export.Click += (_, _) =>
        {
            var d = new SaveFileDialog { Filter = "Text file (*.txt)|*.txt", FileName = $"Amethyst comparison {DateTime.Now:yyyy-MM-dd}.txt", Title = "Export report" };
            if (d.ShowDialog(_main) != true) return;
            try { File.WriteAllText(d.FileName, Snapshots.Report(b, a)); }
            catch (Exception ex) { Dialog.Show(_main, "The report couldn't be saved", ex.Message, DialogKind.Error); }
        };
        _result.Children.Add(Layout.Section("Measured", export, 0));
        var g = new Grid { Margin = new Thickness(16, 8, 16, 10) };
        foreach (var w in new[] { 2.4, 1, 1, 1, 1.4 }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        void Line(Tone tone, bool head, params string[] cells)
        {
            var r = g.RowDefinitions.Count;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var i = 0; i < cells.Length; i++)
            {
                var t = new TextBlock
                {
                    Text = cells[i], FontSize = head ? 12 : 12.5, Margin = new Thickness(0, 5, 12, 5), TextWrapping = TextWrapping.Wrap, HorizontalAlignment = i is > 0 and < 4 ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                    Foreground = head ? Brushes2.Muted : i == 4 && tone != Tone.Neutral ? Layout.ToneBrush(tone) : i is 0 or 4 ? Brushes2.Get("Text.Soft") : Brushes2.Get("Text"),
                };
                if (i == 4) t.Margin = new Thickness(20, 5, 0, 5);
                Grid.SetRow(t, r); Grid.SetColumn(t, i); g.Children.Add(t);
            }
        }
        Line(Tone.Neutral, true, "", "Before", "After", "Difference", "Result");
        foreach (var m in c.Metrics)
            Line(m.Verdict switch { MetricVerdict.Better => Tone.Ok, MetricVerdict.Worse => Tone.Warn, _ => Tone.Neutral }, false, m.Before.Label, Snapshots.Format(m.Before.Value, m.Before.Unit), Snapshots.Format(m.After.Value, m.After.Unit),
                (m.Delta > 0 ? "+" : m.Delta < 0 ? "−" : "") + Snapshots.Format(Math.Abs(m.Delta), m.Before.Unit), Snapshots.VerdictText(m.Verdict));
        _result.Children.Add(Layout.Panel(g));
        foreach (var n in c.Cautions) { var t = Layout.Muted(n, 12); t.Margin = new Thickness(0, 8, 0, 0); _result.Children.Add(t); }

        _result.Children.Add(Layout.Section("Settings that differ"));
        _result.Children.Add(c.Config.Count == 0 ? Layout.Empty("None. The two snapshots have the same tweaks, services, startup apps and power plan.", "\uE73E")
            : Layout.Facts(c.Config.Select(x => (x.Setting, $"{x.Before} → {x.After}")), 240));
    }
}
