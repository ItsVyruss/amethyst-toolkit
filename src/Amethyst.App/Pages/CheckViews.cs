using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Amethyst.Core.Checkup;
using Amethyst.Core.Elevation;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>Starts the scan, shows that it is running, and says when it is done.</summary>
public sealed class ScanButton : Button
{
    private readonly TextBlock _icon = new() { Style = (Style)Application.Current.Resources["Icon"], FontSize = 17, RenderTransformOrigin = new Point(0.5, 0.5), Margin = new Thickness(0, 0, 10, 0) };
    private readonly TextBlock _text = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly RotateTransform _turn = new();
    private bool _spinning;

    public ScanButton()
    {
        Style = (Style)Application.Current.Resources["PrimaryLarge"];
        ToolTip = "Reads Windows, the hardware, graphics, network, security and saved BIOS settings, and compares them with the playbook. It changes nothing.";
        _icon.RenderTransform = _turn;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_icon);
        row.Children.Add(_text);
        Content = row;
        Click += async (_, _) => await ScanRunner.StartAsync();
        Update();
    }

    public void Update()
    {
        var running = ScanRunner.Running;
        var done = !running && ScanRunner.JustFinished is { } t && DateTime.Now - t < TimeSpan.FromSeconds(4);
        IsEnabled = !running;
        _icon.Text = running ? "\uE895" : done ? "\uE73E" : "\uE721";
        var p = ScanRunner.Progress;
        _text.Text = running ? p is { Total: > 0 } ? $"Scanning, {100 * p.Done / p.Total}%" : "Scanning" : done ? "Scan complete" : "Scan & Optimize";
        System.Windows.Automation.AutomationProperties.SetName(this, _text.Text);
        if (running == _spinning) return;
        _spinning = running;
        // Turns only while a scan runs.
        _turn.BeginAnimation(RotateTransform.AngleProperty, running && Motion.Enabled ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.2)) { RepeatBehavior = RepeatBehavior.Forever } : null);
    }
}

/// <summary>The score with its working, the scan button and the scan's real progress. On the dashboard and in PC Checker.</summary>
public sealed class ScanPanel : UserControl
{
    private readonly ScanButton _button = new();
    private readonly TextBlock _score = new() { FontFamily = (FontFamily)Application.Current.Resources["Font.Display"], FontSize = 30, FontWeight = FontWeights.SemiBold, LineHeight = 36, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
    private readonly TextBlock _title = new() { Style = (Style)Application.Current.Resources["SectionTitle"] };
    private readonly TextBlock _working = new() { Foreground = Brushes2.Get("Text.Soft"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly WrapPanel _pills = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _when = new() { Foreground = Brushes2.Muted, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0), TextAlignment = TextAlignment.Center };
    private readonly ProgressBar _bar = new() { Maximum = 1, Height = 3, VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Hidden };
    private readonly Button _cancel;
    private readonly System.Windows.Threading.DispatcherTimer _settle = new() { Interval = TimeSpan.FromSeconds(4) };

    public ScanPanel()
    {
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_working, System.Windows.Automation.AutomationLiveSetting.Polite);
        _cancel = Layout.Button("Cancel", "Link", (_, _) => ScanRunner.Cancel(), "Stops the scan. The last results stay.");
        _cancel.Margin = new Thickness(0, 4, 0, 0);
        _cancel.HorizontalAlignment = HorizontalAlignment.Center;
        var g = new Grid { Margin = new Thickness(16, 12, 16, 12), MinHeight = 82 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var score = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MinWidth = 76, Margin = new Thickness(0, 0, 16, 0) };
        score.Children.Add(_score);
        g.Children.Add(score);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 24, 0) };
        text.Children.Add(_title); text.Children.Add(_working); text.Children.Add(_pills);
        Grid.SetColumn(text, 1); g.Children.Add(text);
        var side = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Width = 212 };
        side.Children.Add(_button); side.Children.Add(_when); side.Children.Add(_cancel);
        Grid.SetColumn(side, 2); g.Children.Add(side);
        var all = new Grid();
        all.Children.Add(g);
        all.Children.Add(_bar);
        Content = Layout.Panel(all);
        _settle.Tick += (_, _) => { _settle.Stop(); _button.Update(); };
        Loaded += (_, _) => { ScanRunner.Changed += Render; Render(); };
        Unloaded += (_, _) => { ScanRunner.Changed -= Render; _settle.Stop(); };
        Render();
    }

    private void Render()
    {
        _button.Update();
        var running = ScanRunner.Running;
        var p = ScanRunner.Progress;
        _bar.Visibility = running ? Visibility.Visible : Visibility.Hidden;
        _cancel.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        if (running) Motion.SetProgress(_bar, p is { Total: > 0 } ? (double)p.Done / p.Total : 0);
        else { _bar.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, null); _bar.Value = 0; _settle.Stop(); if (ScanRunner.JustFinished != null) _settle.Start(); }

        var r = ScanRunner.Last;
        _when.Text = running ? p?.Step ?? "Starting" : r == null ? "Not scanned yet" : $"Last scan {(r.Finished.Date == DateTime.Today ? "today at " + r.Finished.ToString("t") : r.Finished.ToString("g"))}";
        ((FrameworkElement)_score.Parent).Visibility = r == null ? Visibility.Collapsed : Visibility.Visible; // no empty slot before the first scan
        _score.Text = r?.Score.Percent is { } n ? n + "%" : "\u2013";
        _score.Foreground = Brushes2.Get(r == null ? "Text.Muted" : "Text.Strong");
        _title.Text = r == null ? "This PC hasn't been checked yet" : "Checked settings that are in place";
        _working.Text = ScanRunner.Error ?? (r == null
            ? "The scan reads this PC and compares it with the playbook, entry by entry. It only looks: you choose what to change afterwards."
            : r.Score.Working + " Comfort settings and privacy are scored apart.");
        _working.Foreground = ScanRunner.Error != null ? Brushes2.Bad : Brushes2.Get("Text.Soft");
        _pills.Children.Clear();
        if (r == null) return;
        void Pill(int count, string label, Tone tone, string tip) { if (count == 0) return; var b = Layout.Pill($"{count} {label}", tone, tip); b.Margin = new Thickness(0, 0, 6, 4); _pills.Children.Add(b); }
        var s = r.Score;
        Pill(s.Applied, "applied", Tone.Ok, "Read back from this PC and right");
        Pill(s.Missing, "not applied", Tone.Bad, "Recommended here and not set");
        Pill(s.Incorrect, "incorrect", Tone.Warn, "Set to something else");
        Pill(s.Conflicting, "conflicting", Tone.Warn, "Two features want different values");
        Pill(s.Unverified, "unable to verify", Tone.Neutral, "Couldn't be read. Neither passed nor failed, and not part of the score");
        Pill(s.Unsupported, "unsupported", Tone.Neutral, "For other hardware or another Windows version. Not part of the score");
    }
}

/// <summary>Rows and fixes for checks, the same on every page that lists them.</summary>
public static class CheckRows
{
    public static (string Text, Tone Tone) Status(CheckItem i) => i.OneTime ? ("Ran once", Tone.Neutral) : i.UserChoice ? ("Your choice", Tone.Accent)
        : (CheckText.Label(i.Status), i.Status switch { CheckStatus.Applied => Tone.Ok, CheckStatus.NotApplied => Tone.Bad, CheckStatus.Incorrect or CheckStatus.Conflicting => Tone.Warn, _ => Tone.Neutral });

    /// <param name="tick">For checks Amethyst can fix: whether it starts ticked, and what to do when that changes.</param>
    public static Border Row(MainWindow main, CheckItem i, bool last, Func<CheckItem, Task> fix, (bool On, Action<bool> Set)? tick = null, IEnumerable<(string, string)>? more = null)
    {
        var text = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        text.Children.Add(new TextBlock { Text = i.Title, Foreground = Brushes2.Get("Text"), FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = i.Title });
        var line = i.IsProblem && !i.UserChoice ? $"Now: {Short(i.Current)}. Should be: {Short(i.Expected)}" : i.UserChoice ? "Now: " + Short(i.Current) : i.Detail.Length > 0 ? i.Detail : Short(i.Current);
        if (line.Length > 0) text.Children.Add(new TextBlock { Text = line, Foreground = Brushes2.Muted, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) });

        var side = new StackPanel { Orientation = Orientation.Horizontal };
        var (label, tone) = Status(i);
        side.Children.Add(Layout.Pill(label, tone));
        if (tick is { } t && i.CanFix)
        {
            var box = new CheckBox { IsChecked = t.On, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Include this change in Apply ticked" };
            System.Windows.Automation.AutomationProperties.SetName(box, "Include " + i.Title);
            box.Click += (_, _) => t.Set(box.IsChecked == true);
            side.Children.Add(box);
        }
        return Layout.Expandable(text, side, () => Details(main, i, fix, more), i.Title, last);
    }

    private static string Short(string s) => s.Length == 0 ? "unknown" : s.Replace("\r", "").Replace("\n", ", ");

    private static StackPanel Details(MainWindow main, CheckItem i, Func<CheckItem, Task> fix, IEnumerable<(string, string)>? more)
    {
        var sp = new StackPanel();
        var restart = i.Restart switch { "Restart" => "After a restart", "Sign out" => "After you sign out and in again", "Restart Explorer" => "After Explorer restarts", _ => "" };
        sp.Children.Add(Layout.Detail(
        [
            (i.IsProblem ? "What's wrong" : "Note", i.Detail), ("Should be", i.Expected), ("Now", i.Current),
            ("Why it matters", i.Why.Length > 0 ? i.Why : i.IsProblem ? "The playbook sets this and gives no reason of its own." : ""), ("Trade-off", i.Drawback),
            ("Recommended fix", i.CanFix && i.Fix == FixKind.Playbook ? (i.Expected.Contains('\n') ? "Set the values above." : $"Set it to: {i.Expected}") : i.FixText), ("Can Amethyst fix it", !i.IsProblem ? "" : i.CanFix ? "Yes. The current value is backed up first and can be restored." : i.Fix == FixKind.Page ? "On its own page, where you see everything first." : "No, this one is up to you."),
            ("Takes effect", i.IsProblem ? restart : ""), ("Source", i.Source.StartsWith("http", StringComparison.Ordinal) ? "" : i.Source), .. more ?? [],
        ], 150));
        var buttons = new WrapPanel { Margin = new Thickness(-8, 8, 0, 0) };
        if (i.CanFix) buttons.Children.Add(Layout.Button("Fix this", "Secondary", async (s, _) => { ((Button)s).IsEnabled = false; try { await fix(i); } finally { ((Button)s).IsEnabled = true; } }, "Shows the change and asks first", "\uE90F"));
        if (i.Fix == FixKind.Page && Core.Navigation.NavCatalog.Find(i.FixTarget) is { } page) buttons.Children.Add(Layout.Button("Open " + page.Title, "Secondary", (_, _) => main.Navigate(page.Key), page.Description));
        if (i.Fix == FixKind.Tweak) buttons.Children.Add(Layout.Button("About this setting", "Ghost", (_, _) => main.OpenItem(i.FixTarget)));
        if (i.Source.StartsWith("https://", StringComparison.Ordinal)) buttons.Children.Add(Layout.Button("Read the source", "Ghost", (_, _) => Native.Open(i.Source), i.Source));
        if (buttons.Children.Count > 0) sp.Children.Add(buttons);
        return sp;
    }

    /// <summary>A panel of rows, built a page at a time: a playbook has hundreds of entries and most are never looked at.</summary>
    public static StackPanel List(IReadOnlyList<CheckItem> items, Func<CheckItem, bool, Border> row, int page = 40)
    {
        var sp = new StackPanel();
        void Add(int from)
        {
            var to = Math.Min(items.Count, from + page);
            for (var n = from; n < to; n++) sp.Children.Add(row(items[n], n == items.Count - 1));
            if (to == items.Count) return;
            var more = Layout.Button($"Show {Math.Min(page, items.Count - to)} more of {items.Count - to}", "Ghost", (_, _) => { sp.Children.RemoveAt(sp.Children.Count - 1); Add(to); });
            more.Margin = new Thickness(8);
            more.HorizontalAlignment = HorizontalAlignment.Left;
            sp.Children.Add(more);
        }
        Add(0);
        return sp;
    }

    /// <summary>Lists the changes, asks, applies them with a backup, then scans again so the result shown is what the PC says.</summary>
    /// <returns>False when nothing was run.</returns>
    public static async Task<bool> FixAsync(MainWindow main, IReadOnlyList<CheckItem> items, PlaybookVerification? playbook)
    {
        var todo = items.Where(i => i.CanFix && (i.Fix != FixKind.Playbook || playbook != null)).ToList();
        if (todo.Count == 0) return false;
        var lines = todo.SelectMany(i => new[] { $"{i.Title}: {Short(i.Current)} → {Short(i.Expected)}", i.Drawback.Length > 0 ? "      Trade-off: " + i.Drawback : "", i.Status == CheckStatus.Conflicting ? "      Conflict: " + i.Detail : "" }).Where(l => l.Length > 0).ToList();
        var restart = todo.Select(i => i.Restart).Where(r => r.Length > 0).Distinct().ToList();
        var tweaks = todo.Where(i => i.Fix == FixKind.Tweak).Select(i => DefinitionCatalog.Default.Find(i.FixTarget)).OfType<Tweak>().DistinctBy(t => t.Id).ToList();
        var entries = todo.Where(i => i.Fix == FixKind.Playbook).ToList();
        lines.AddRange(tweaks.Where(t => t.Risk != Risk.Safe).Select(t => $"{t.Risk} risk: {t.Name}. {t.Impact}"));
        var message = "Current values are backed up first, so each change can be undone on the Backups page."
                      + (restart.Contains("Restart") ? " Restart Windows afterwards to finish." : restart.Contains("Sign out") ? " Sign out and in again to finish." : restart.Count > 0 ? " Explorer has to restart to show it." : "")
                      + (entries.Count > 0 || tweaks.Any(t => t.RequiresAdmin) ? " Windows will ask for administrator permission." : "");
        if (!Dialog.Confirm(main, todo.Count == 1 ? "Make this change?" : $"Make these {todo.Count} changes?", message, todo.Count == 1 ? "Apply" : $"Apply {todo.Count}", DialogKind.Question, lines)) return false;

        var results = new JobResult();
        var ran = false;
        var askRestore = true;
        async Task<JobResult?> Run(OperationJob job, bool admin)
        {
            var r = await Jobs.RunAsync(main, job, admin, wantsRestorePoint: askRestore);
            askRestore = false;
            if (r == null) return null;
            ran = true;
            results.Results.AddRange(r.Results);
            if (r.Error != null) results.Error = results.Error == null ? r.Error : results.Error + "\n" + r.Error;
            return r;
        }
        if (entries.Count > 0)
            await Run(new PlaybookRepairJob { Title = "PC Checker fixes", PlaybookId = playbook!.PlaybookId, Version = playbook.Version, Options = playbook.Options, Items = entries.Select(i => i.Id).ToList() }, admin: true);
        if (tweaks.Count > 0 && (ran || entries.Count == 0))
        {
            var done = await Run(new TweakJob { Title = "PC Checker: tweaks", Apply = tweaks.Select(t => t.Id).ToList() }, tweaks.Any(t => t.RequiresAdmin));
            // Cancelled at the administrator prompt: nothing was applied, so nothing is recorded.
            if (done != null) Core.Infrastructure.OperationHistory.Add("PC Checker", $"Applied {tweaks.Count} tweak{(tweaks.Count == 1 ? "" : "s")}", done.AllSucceeded ? Core.Infrastructure.OperationOutcome.Success : Core.Infrastructure.OperationOutcome.Partial, string.Join("; ", results.Results.Where(r => !r.Success).Select(r => $"{r.Name}: {r.Message}")));
        }
        if (!ran) return false;
        Jobs.ShowResults(main, "PC Checker", results);
        await ScanRunner.StartAsync();
        return true;
    }

    public static void Save(MainWindow main, string name, string text)
    {
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "Markdown (*.md)|*.md|Text (*.txt)|*.txt", FileName = $"{name} {DateTime.Now:yyyy-MM-dd}.md" };
        if (d.ShowDialog(main) != true) return;
        try { System.IO.File.WriteAllText(d.FileName, text); main.Toast("Report saved"); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { Dialog.Show(main, "The report couldn't be saved", ex.Message, DialogKind.Error); }
    }
}
