using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Playbooks;
using Microsoft.Win32;

namespace Amethyst.App.Pages;

/// <summary>
/// Imported AME playbooks (.apbx). Importing, checking for updates, downloading an update, switching versions
/// and applying are all separate actions. Applying runs Amethyst's native runner, not AME Wizard.
/// </summary>
public sealed class PlaybooksPage : UserControl
{
    private readonly MainWindow _main;
    private readonly ListBox _list = new();
    private FrameworkElement _listPanel = null!;
    private FrameworkElement _right = null!;
    private readonly StackPanel _detail = new();
    private readonly ProgressBar _busy = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8) };
    // Progress card for applying a playbook or downloading an update: title, percentage, bar and current step.
    private readonly TextBlock _progressTitle = new() { FontWeight = FontWeights.SemiBold, FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _progressPercent = new() { FontWeight = FontWeights.SemiBold, FontSize = 13.5, Margin = new Thickness(12, 0, 0, 0) };
    private readonly ProgressBar _progressBar = new() { Height = 6, Maximum = 1, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock _progressStep = new() { FontSize = 12, Margin = new Thickness(0, 8, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private Border _progressCard = null!;

    public PlaybooksPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Playbooks",
            "Import AME playbooks (.apbx), keep them up to date from their GitHub source, and reapply them whenever you like. Importing never changes your system. Drag .apbx files onto this window.");
        actions.Children.Add(Layout.Button("Check all for updates", "Secondary", async (_, _) => await CheckAllAsync()));
        actions.Children.Add(Layout.Button("Import .apbx", "Primary", (_, _) => PickAndImport()));
        Content = root;
        AllowDrop = true;
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] f) { ImportFiles(f); e.Handled = true; } };

        Motion.SetSpin(_busy, true);
        body.Children.Add(_busy);
        body.Children.Add(BuildProgressCard());
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        _list.Style = (Style)FindResource("SelectList");
        _list.SelectionChanged += (_, _) => ShowDetail();
        _listPanel = Layout.Panel(_list, new Thickness(4));
        grid.Children.Add(_listPanel);
        var right = Layout.Panel(_detail);
        Grid.SetColumn(right, 2);
        _right = right;
        grid.Children.Add(right);
        body.Children.Add(grid);
        body.Children.Add(new TextBlock
        {
            Text = "How applying works: Amethyst runs registry, service, scheduled task, process, file and app-removal actions itself with administrator rights. "
                   + "It cannot run as TrustedInstaller like AME Wizard, and actions it doesn't support are listed, never faked. Registry, service and task changes can be rolled back; commands, file deletions and app removals cannot.",
            Style = (Style)FindResource("Muted"), FontSize = 11.5, Margin = new Thickness(0, 12, 0, 0),
        });
        Loaded += async (_, _) =>
        {
            LoadList(_select);
            // First start of a fresh copy: the bundled playbook may still be importing. Show it when it lands.
            if (!BundledPlaybooks.Ready.IsCompleted)
            {
                await BundledPlaybooks.Ready;
                if (IsLoaded) LoadList(_select);
            }
        };
    }

    private string? _select;

    /// <summary>Opens a playbook (from search or the dashboard). Works before or after the page has loaded.</summary>
    public void Select(string id)
    {
        _select = id;
        if (IsLoaded) LoadList(id);
    }

    private void LoadList(string? select = null)
    {
        var entries = PlaybookLibrary.All();
        var items = entries.Select(e =>
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = e.Title, Foreground = Brushes2.Get("Text.Strong"), TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(new TextBlock
            {
                Text = $"v{e.ActiveVersion}" + (e.Update != null ? $"  ·  {e.Update.Version} available" : ""),
                Foreground = e.Update != null ? Brushes2.Accent : Brushes2.Muted, FontSize = 11.5,
            });
            var li = new ListBoxItem { Content = sp, Tag = e.Id };
            System.Windows.Automation.AutomationProperties.SetName(li, e.Title);
            return li;
        }).ToList();
        _list.ItemsSource = items;
        _list.SelectedItem = items.FirstOrDefault(i => (string)i.Tag == select) ?? items.FirstOrDefault();
        var empty = items.Count == 0;
        _listPanel.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(_right, empty ? 0 : 2);
        Grid.SetColumnSpan(_right, empty ? 3 : 1);
        if (empty) ShowDetail();
    }

    private PlaybookEntry? Current => _list.SelectedItem is ListBoxItem { Tag: string id } ? PlaybookLibrary.Get(id) : null;

    private void ShowDetail()
    {
        _detail.Children.Clear();
        var entry = Current;
        if (entry == null)
        {
            _detail.Children.Add(new TextBlock { Text = "No playbooks yet. Import an .apbx file to get started.", Style = (Style)FindResource("Muted"), Margin = new Thickness(16) });
            return;
        }
        ParsedPlaybook parsed;
        try { parsed = PlaybookLibrary.Load(entry.Id, entry.ActiveVersion); }
        catch (Exception ex)
        {
            _detail.Children.Add(new TextBlock { Text = "This version can't be read: " + ex.Message, Foreground = Brushes2.Bad, Margin = new Thickness(16), TextWrapping = TextWrapping.Wrap });
            return;
        }
        var conf = parsed.Config;

        // Header
        var head = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
        head.Children.Add(new TextBlock { Text = conf.DisplayName, Style = (Style)FindResource("SectionTitle") });
        head.Children.Add(Layout.Muted($"by {conf.Username}  ·  version {entry.ActiveVersion}{(conf.Version != entry.ActiveVersion ? $" (playbook.conf says {conf.Version})" : "")}{(entry.LastApplied is { } la ? $"  ·  last applied {la:g}" : "  ·  never applied")}", 12));
        if (!string.IsNullOrWhiteSpace(conf.Description)) head.Children.Add(new TextBlock { Text = conf.Description, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        _detail.Children.Add(head);

        // What the PC shows for every action, read now
        _detail.Children.Add(Block("STATUS ON THIS PC", StatusBlock(entry)));

        // Versions and updates
        _detail.Children.Add(Block("VERSIONS AND UPDATES", VersionsBlock(entry)));

        // Options
        var options = conf.Options.ToList();
        foreach (var name in parsed.ReferencedOptions.Where(n => options.All(o => !o.Name.Equals(n, StringComparison.OrdinalIgnoreCase))))
            options.Add(new PlaybookOption { Name = name, Text = name, Page = "Other" });
        if (options.Count > 0)
        {
            var wrap = new StackPanel();
            var extras = PlaybookLibrary.Extras(conf, entry.SelectedOptions);
            var top = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            top.Children.Add(new TextBlock { Text = extras.Count == 0 ? "Nothing beyond the playbook's defaults is on." : $"{extras.Count} on that the playbook leaves off by default. They can turn Windows features off; read each one.",
                Foreground = extras.Count == 0 ? Brushes2.Muted : Brushes2.Warn, FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
            if (entry.OptionsCustomized || extras.Count > 0)
                top.Children.Add(Layout.Button("Use defaults", "Secondary", (_, _) => { PlaybookLibrary.UseDefaultOptions(entry.Id); ShowDetail(); }, "Choose the options the playbook suggests. Nothing is applied."));
            wrap.Children.Add(top);
            foreach (var o in options)
            {
                var cb = new CheckBox { IsChecked = entry.SelectedOptions.Contains(o.Name, StringComparer.OrdinalIgnoreCase), Margin = new Thickness(0, 3, 0, 3),
                    Content = new TextBlock { Text = o.Text, TextWrapping = TextWrapping.Wrap }, ToolTip = o.Name };
                cb.Click += (_, _) =>
                {
                    var e = PlaybookLibrary.Get(entry.Id)!;
                    e.SelectedOptions.RemoveAll(x => x.Equals(o.Name, StringComparison.OrdinalIgnoreCase));
                    if (cb.IsChecked == true) e.SelectedOptions.Add(o.Name);
                    e.OptionsCustomized = true;
                    PlaybookLibrary.Save(e);
                    ShowDetail();
                };
                wrap.Children.Add(cb);
            }
            // A check box measures its text without a limit, so long ones (which say what stops working) need one to wrap.
            wrap.SizeChanged += (_, e) => { if (e.WidthChanged) foreach (var t in wrap.Children.OfType<CheckBox>().Select(c => c.Content).OfType<TextBlock>()) t.MaxWidth = Math.Max(120, e.NewSize.Width - 32); };
            _detail.Children.Add(Block("OPTIONS", wrap));
        }

        // Actions preview
        var selected = new HashSet<string>(entry.SelectedOptions, StringComparer.OrdinalIgnoreCase);
        var disabled = new HashSet<string>(entry.DisabledActions);
        var willRun = parsed.Actions.Where(a => !disabled.Contains(a.Key) && PlaybookParser.Applies(a, selected, WindowsVersion.Build, out _)).ToList();
        var unsupported = willRun.Count(a => !PlaybookExecutor.Supported.Contains(a.Type));
        var irreversible = willRun.Count(a => PlaybookExecutor.Irreversible.Contains(a.Type));
        var summary = new StackPanel();
        summary.Children.Add(new TextBlock
        {
            Text = $"{willRun.Count} of {parsed.Actions.Count} actions will run with your options on build {WindowsVersion.Build}." +
                   (unsupported > 0 ? $" {unsupported} {(unsupported == 1 ? "is" : "are")} not supported and will be reported." : "") +
                   (irreversible > 0 ? $" {irreversible} cannot be rolled back." : ""),
            TextWrapping = TextWrapping.Wrap,
        });
        foreach (var w in parsed.Warnings) summary.Children.Add(new TextBlock { Text = w, Foreground = Brushes2.Warn, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        var toggle = new ToggleButton { Style = (Style)FindResource("DetailsToggle"), Content = "Review and turn off individual actions", Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        var actionList = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        toggle.Click += (_, _) =>
        {
            actionList.Visibility = toggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            if (actionList.Children.Count == 0) FillActions(actionList, entry, parsed, selected, disabled);
        };
        summary.Children.Add(toggle);
        summary.Children.Add(actionList);
        _detail.Children.Add(Block("ACTIONS", summary));

        var buttons = new WrapPanel { Margin = new Thickness(8, 4, 16, 14) };
        buttons.Children.Add(Layout.Button($"Apply v{entry.ActiveVersion}", "Primary", async (_, _) => await ApplyAsync(entry, willRun.Count, unsupported, irreversible)));
        buttons.Children.Add(Layout.Button("Open folder", "Ghost", (_, _) => Native.OpenFolder(PlaybookLibrary.VersionDir(entry.Id, entry.ActiveVersion))));
        buttons.Children.Add(Layout.Button("Remove playbook", "Danger", (_, _) => Remove(entry)));
        _detail.Children.Add(buttons);

        _detail.Children.Add(Block("HISTORY", HistoryBlock(entry)));
    }

    // ---------- Status ----------

    private static string StatusName(ItemStatus s) => s switch
    {
        ItemStatus.Applied => "Applied",
        ItemStatus.RestartRequired => "Restart required",
        ItemStatus.NotApplied => "Not applied",
        ItemStatus.NeedsAttention => "Needs attention",
        ItemStatus.Unsupported => "Unsupported",
        _ => "Unknown",
    };

    private static System.Windows.Media.Brush StatusBrush(ItemStatus s) => s switch
    {
        ItemStatus.Applied => Brushes2.Ok,
        ItemStatus.RestartRequired => Brushes2.Accent,
        ItemStatus.NeedsAttention => Brushes2.Warn,
        _ => Brushes2.Muted,
    };

    /// <summary>
    /// Every action with what the PC shows for it. A quick check (registry and services) runs when the playbook is
    /// opened; Check status also reads scheduled tasks. Only actions read back and found in place count as applied.
    /// </summary>
    private UIElement StatusBlock(PlaybookEntry entry)
    {
        var sp = new StackPanel();
        var summary = new TextBlock { Text = "Reading this PC…", TextWrapping = TextWrapping.Wrap, Foreground = Brushes2.Muted };
        var chips = new WrapPanel { Margin = new Thickness(-1, 8, 0, 6) };
        var list = new ListBox { Style = (Style)FindResource("SelectList"), MaxHeight = 340, Visibility = Visibility.Collapsed };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var check = Layout.Button("Check status", "Secondary", (_, _) => { }, "Reads every registry value, service and scheduled task the playbook sets. Changes nothing.");
        check.Margin = new Thickness(0, 4, 0, 0);
        check.HorizontalAlignment = HorizontalAlignment.Left;
        sp.Children.Add(summary);
        sp.Children.Add(chips);
        sp.Children.Add(list);
        sp.Children.Add(check);

        PlaybookStatusReport? report = null;
        ItemStatus? filter = null;
        var group = "pbstatus_" + entry.Id;

        void Fill()
        {
            if (report == null) return;
            list.Items.Clear();
            foreach (var i in report.Items.Where(i => filter == null || i.Status == filter))
            {
                var g = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.Children.Add(new TextBlock { Text = StatusName(i.Status), Foreground = StatusBrush(i.Status), FontSize = 11.5 });
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = i.Summary, FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"), FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Brushes2.Get("Text") });
                text.Children.Add(new TextBlock { Text = i.Detail + (i.Reversible ? "" : "  ·  can't be rolled back"), FontSize = 11, Foreground = Brushes2.Muted, TextWrapping = TextWrapping.Wrap });
                Grid.SetColumn(text, 1); g.Children.Add(text);
                list.Items.Add(new ListBoxItem { Content = g, Cursor = System.Windows.Input.Cursors.Arrow });
            }
            list.Visibility = list.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void Show(PlaybookStatusReport r)
        {
            report = r;
            var unknown = r.Count(ItemStatus.Unknown);
            summary.Foreground = Brushes2.Get("Text");
            summary.Text = $"{r.InPlace} of {r.Applicable} actions that apply to this PC are in place" +
                           (r.Count(ItemStatus.RestartRequired) > 0 ? $", {r.Count(ItemStatus.RestartRequired)} waiting for a restart" : "") +
                           (unknown > 0 ? $". {unknown} can't be verified" + (r.Complete ? " (commands and removals leave nothing to read back)" : " yet: use Check status to read scheduled tasks too") : "") +
                           $". Checked {r.Checked:t}.";
            chips.Children.Clear();
            void Chip(string label, ItemStatus? s, int n)
            {
                if (s != null && n == 0) return;
                var rb = new RadioButton { Style = (Style)FindResource("FilterChip"), GroupName = group, Content = $"{label}  {n}", IsChecked = filter == s };
                rb.Checked += (_, _) => { filter = s; Fill(); };
                chips.Children.Add(rb);
            }
            Chip("All", null, r.Items.Count);
            foreach (var s in Enum.GetValues<ItemStatus>()) Chip(StatusName(s), s, r.Count(s));
            Fill();
            Motion.Reveal(sp, 120);
        }

        async Task Run(bool full)
        {
            check.IsEnabled = false;
            try { Show(await Task.Run(() => new PlaybookExecutor().StatusAsync(entry, includeTasks: full))); }
            catch (Exception ex) { summary.Text = "Couldn't read the status: " + ex.Message; summary.Foreground = Brushes2.Warn; }
            finally { check.IsEnabled = true; }
        }

        check.Click += async (_, _) => await Run(full: true);
        _ = Run(full: false);
        return sp;
    }

    private Border Block(string title, UIElement content)
    {
        var sp = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
        sp.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("Eyebrow"), Margin = new Thickness(0, 0, 0, 8) });
        sp.Children.Add(content);
        return new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 1, 0, 0), Child = sp };
    }

    private UIElement VersionsBlock(PlaybookEntry entry)
    {
        var sp = new StackPanel();
        var row = new WrapPanel();
        var combo = new ComboBox { Width = 220, Margin = new Thickness(0, 0, 8, 6) };
        foreach (var v in entry.Versions.OrderByDescending(v => v.Version, Comparer<string>.Create(VersionCompare.Compare)))
            combo.Items.Add(new ComboBoxItem { Content = $"v{v.Version}{(v.Version == entry.ActiveVersion ? "  (active)" : "")}  ·  {v.Imported:d}", Tag = v.Version });
        combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().First(i => (string)i.Tag == entry.ActiveVersion);
        row.Children.Add(combo);
        var switchBtn = new Button { Content = "Compare and switch", Style = (Style)FindResource("Secondary"), Margin = new Thickness(0, 0, 8, 6) };
        switchBtn.Click += (_, _) => SwitchVersion(entry, (string)((ComboBoxItem)combo.SelectedItem).Tag);
        row.Children.Add(switchBtn);
        var source = PlaybookSources.For(entry);
        var check = new Button { Content = "Check for updates", Style = (Style)FindResource("Secondary"), Margin = new Thickness(0, 0, 8, 6), IsEnabled = source != null };
        check.Click += async (_, _) =>
        {
            SetBusy(true);
            try { await PlaybookUpdates.CheckAsync(entry); }
            catch (Exception ex) { Dialog.Show(_main, "Couldn't check for updates", ex.Message, DialogKind.Error); }
            finally { SetBusy(false); }
            LoadList(entry.Id);
        };
        row.Children.Add(check);
        sp.Children.Add(row);

        var sourceText = source == null ? "" : PlaybookSources.IsOfficial(entry) ? $"{source} (official)" : source;
        string status = source == null ? "No update source: the playbook's playbook.conf has no <Git> repository."
            : entry.LastUpdateError != null ? $"Last check failed: {entry.LastUpdateError}"
            : entry.Update != null ? $"Update available: v{entry.ActiveVersion} is active here, v{entry.Update.Version} is the latest release{(entry.Update.Published is { } pub ? $" ({pub.ToLocalTime():d})" : "")}. Source: {sourceText}"
            : entry.LastUpdateCheck is { } t ? $"Up to date: v{entry.ActiveVersion} is active here and no newer release was found ({t:g}). Source: {sourceText}"
            : $"Not checked yet. Source: {sourceText}";
        sp.Children.Add(new TextBlock { Text = status, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = entry.LastUpdateError != null ? Brushes2.Warn : entry.Update != null ? Brushes2.Accent : Brushes2.Muted });
        if (entry.Update is { } update)
        {
            if (!string.IsNullOrWhiteSpace(update.Notes))
                sp.Children.Add(new Border
                {
                    BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 8, 0, 0),
                    Child = new ScrollViewer { MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = NotesView.Render(update.Notes) },
                });
            var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            var dl = new Button { Content = $"Download and install v{update.Version}", Style = (Style)FindResource("Primary"), Margin = new Thickness(0, 0, 8, 0) };
            dl.Click += async (_, _) => await DownloadUpdateAsync(entry);
            buttons.Children.Add(dl);
            if (update.ReleaseUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
                buttons.Children.Add(Layout.Button("Release page", "Ghost", (_, _) => Native.Open(update.ReleaseUrl)));
            sp.Children.Add(buttons);
            sp.Children.Add(Layout.Muted($"Downloads {update.AssetName}{(update.Size > 0 ? $" ({update.Size / 1048576.0:0.0} MB)" : "")}, checks it against GitHub's checksum and adds it beside your current version, which is kept. You then see what changed before switching; your option choices and turned-off actions carry over. Nothing is applied until you press Apply.", 11.5));
        }
        return sp;
    }

    private void FillActions(StackPanel into, PlaybookEntry entry, ParsedPlaybook parsed, HashSet<string> selected, HashSet<string> disabled)
    {
        foreach (var group in parsed.Actions.GroupBy(a => a.SourceFile))
        {
            into.Children.Add(new TextBlock { Text = group.Key, Style = (Style)FindResource("Eyebrow"), Margin = new Thickness(0, 8, 0, 4) });
            foreach (var a in group)
            {
                var applies = PlaybookParser.Applies(a, selected, WindowsVersion.Build, out var reason);
                var supported = PlaybookExecutor.Supported.Contains(a.Type);
                var note = !applies ? reason : !supported ? "Not supported" : PlaybookExecutor.Irreversible.Contains(a.Type) ? "Cannot be rolled back" : null;
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = a.Summary, FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"), FontSize = 11, TextWrapping = TextWrapping.Wrap,
                    Foreground = applies && supported ? Brushes2.Get("Text") : Brushes2.Muted });
                if (note != null) text.Children.Add(new TextBlock { Text = note, FontSize = 11, Foreground = !supported && applies ? Brushes2.Warn : Brushes2.Muted });
                var cb = new CheckBox { IsChecked = !disabled.Contains(a.Key), Content = text, Margin = new Thickness(0, 2, 0, 4), IsEnabled = applies };
                var key = a.Key;
                cb.Click += (_, _) =>
                {
                    var e = PlaybookLibrary.Get(entry.Id)!;
                    e.DisabledActions.Remove(key);
                    if (cb.IsChecked != true) e.DisabledActions.Add(key);
                    PlaybookLibrary.Save(e);
                };
                into.Children.Add(cb);
            }
        }
    }

    private UIElement HistoryBlock(PlaybookEntry entry)
    {
        var sp = new StackPanel();
        var runs = PlaybookExecutor.Runs(entry.Id).Take(10).ToList();
        if (runs.Count == 0) { sp.Children.Add(Layout.Muted("Not applied yet.", 12)); return sp; }
        var latestActive = runs.FirstOrDefault(r => !r.RolledBack && !r.Repair);
        foreach (var run in runs)
        {
            var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var result = PlaybookExecutor.ResultOf(run);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = $"{run.Started:g}  ·  v{run.Version}  ·  {(run.Repair ? "Fixes from PC Checker  ·  " : "")}{(result == OperationOutcome.Success ? "Applied" : result == OperationOutcome.Partial ? "Partly applied" : "Not applied")}: {PlaybookExecutor.Summarize(run)}" + (run.RolledBack ? "  ·  rolled back" : ""),
                Foreground = result != OperationOutcome.Success && !run.RolledBack ? Brushes2.Warn : Brushes2.Get("Text"), FontSize = 12, TextWrapping = TextWrapping.Wrap,
            });
            if (run.LastCheck is { } check && !run.RolledBack) text.Children.Add(CheckLine(check));
            g.Children.Add(text);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            btns.Children.Add(Layout.Button("Details", "Ghost", (_, _) => Dialog.Show(_main, $"Run on {run.Started:g}", run.Error ?? PlaybookExecutor.Summarize(run), DialogKind.Info,
                run.Actions.Where(a => a.Outcome != ActionOutcome.Skipped || a.SkippedOnThisPc).Select(a => $"{a.Outcome}: {a.Summary}{(string.IsNullOrEmpty(a.Message) ? "" : " (" + a.Message + ")")}"))));
            if (run == latestActive && run.Count(ActionOutcome.Applied) > 0)
                btns.Children.Add(Layout.Button("Check now", "Ghost", async (sender, _) =>
                {
                    var button = (Button)sender;
                    button.IsEnabled = false;
                    try
                    {
                        var report = await new PlaybookExecutor().CheckAsync(run.RunId);
                        ShowCheck(report);
                    }
                    catch (Exception ex) { Dialog.Show(_main, "Couldn't check", ex.Message, DialogKind.Error); }
                    ShowDetail();
                }));
            if (!run.RolledBack && run.Rollback.Count > 0)
                btns.Children.Add(Layout.Button("Roll back", "Danger", async (_, _) =>
                {
                    if (!Dialog.Confirm(_main, "Roll back this run?", $"{run.Rollback.Count} registry, service and task change(s) will be restored to their earlier values. Commands, deleted files and removed apps can't be restored.", "Roll back", DialogKind.Warning)) return;
                    var result = await Jobs.RunAsync(_main, new PlaybookRollbackJob { Title = $"Roll back {run.Title}", RunId = run.RunId }, needsAdmin: true, wantsRestorePoint: false);
                    if (result != null) Jobs.ShowResults(_main, "Playbook rollback", result);
                    ShowDetail();
                }));
            Grid.SetColumn(btns, 1);
            g.Children.Add(btns);
            sp.Children.Add(g);
        }
        return sp;
    }

    /// <summary>Says plainly whether the whole playbook went on, and lists everything that didn't.</summary>
    private void ShowApplyResult(PlaybookEntry entry, JobResult result)
    {
        var run = result.Error == null ? PlaybookExecutor.Runs(entry.Id).FirstOrDefault() : null;
        if (run == null) { Jobs.ShowResults(_main, "Playbook", result); return; }
        var outcome = PlaybookExecutor.ResultOf(run);
        var lines = new List<string>();
        if (result.RestorePointMessage != null) lines.Add(result.RestorePointMessage);
        if (run.Error != null) lines.Add(run.Error);
        lines.AddRange(run.Actions.Where(a => a.Outcome is ActionOutcome.Failed or ActionOutcome.Unsupported || a.SkippedOnThisPc)
            .Select(a => $"{(a.SkippedOnThisPc ? "Skipped" : a.Outcome.ToString())}: {a.Summary}{(string.IsNullOrEmpty(a.Message) ? "" : " (" + a.Message + ")")}"));
        lines.Add("Restart your PC to finish. Use Check now under History any time to see if the changes are still in place.");
        var (title, kind) = outcome switch
        {
            OperationOutcome.Success => ("Playbook applied", DialogKind.Success),
            OperationOutcome.Partial => ("Playbook partly applied", DialogKind.Warning),
            _ => ("Playbook not applied", DialogKind.Error),
        };
        Dialog.Show(_main, title, PlaybookExecutor.Summarize(run) + ".", kind, lines);
    }

    private static TextBlock CheckLine(StateReport check)
    {
        var all = check.Reverted.Count == 0 && check.Unknown.Count == 0;
        return new TextBlock
        {
            Text = $"Checked {check.Checked:g}: {check.InPlace} of {check.Total} change(s) still in place" + (check.Reverted.Count > 0 ? $", {check.Reverted.Count} undone" : "") + (check.Unknown.Count > 0 ? $", {check.Unknown.Count} couldn't be read" : ""),
            Foreground = all ? Brushes2.Muted : Brushes2.Warn, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0),
        };
    }

    private void ShowCheck(StateReport report)
    {
        var lines = report.Reverted.Select(r => "Undone: " + r).Concat(report.Unknown.Select(u => "Unknown: " + u)).ToList();
        if (report.NotCheckable > 0) lines.Add($"{report.NotCheckable} applied action(s) were commands, file or app removals, which leave nothing to re-check.");
        var heading = report.Total == 0 ? "This run has no registry, service or task changes to check."
            : report.Reverted.Count == 0 && report.Unknown.Count == 0 ? $"All {report.Total} change(s) are still in place."
            : $"{report.InPlace} of {report.Total} change(s) are still in place. Something (a Windows update, another tool or you) changed the rest back; applying the playbook again redoes them.";
        Dialog.Show(_main, "Is the playbook still applied?", heading, report.Reverted.Count == 0 && report.Unknown.Count == 0 ? DialogKind.Success : DialogKind.Warning, lines);
    }

    private bool _importing;

    /// <summary>Imports off the UI thread: extracting a large playbook takes a moment, and the window stays responsive.</summary>
    public async void ImportFiles(IEnumerable<string> files)
    {
        var list = files.ToList();
        var messages = list.Where(f => !f.EndsWith(".apbx", StringComparison.OrdinalIgnoreCase))
            .Select(f => $"Skipped: {Path.GetFileName(f)}. Only .apbx playbooks can be imported here.").ToList();
        if (_importing)
        {
            Dialog.Show(_main, "Import in progress", "Wait for the current import to finish, then try again.");
            return;
        }
        _importing = true;
        SetBusy(true);
        string? last = null;
        foreach (var f in list.Where(f => f.EndsWith(".apbx", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                var r = await Task.Run(() => PlaybookLibrary.Import(f));
                last = r.Entry.Id;
                messages.Add(r.AlreadyHad ? $"{r.Entry.Title} v{r.Version} was already imported."
                    : r.NewPlaybook ? $"Imported {r.Entry.Title} v{r.Version}."
                    : $"Added v{r.Version} of {r.Entry.Title} beside v{r.Entry.ActiveVersion}. Use Compare and switch to start using it.");
            }
            catch (Exception ex) { messages.Add($"Failed: {Path.GetFileName(f)}. {ex.Message}"); }
        }
        _importing = false;
        SetBusy(false);
        LoadList(last);
        if (messages.Count > 0)
            Dialog.Show(_main, "Import", "Nothing has been applied.", messages.Any(m => m.StartsWith("Failed", StringComparison.Ordinal) || m.StartsWith("Skipped", StringComparison.Ordinal)) ? DialogKind.Warning : DialogKind.Success, messages);
    }

    private void PickAndImport()
    {
        var dlg = new OpenFileDialog { Filter = "AME playbooks (*.apbx)|*.apbx", Multiselect = true, Title = "Import playbooks" };
        if (dlg.ShowDialog(_main) == true) ImportFiles(dlg.FileNames);
    }

    private async Task CheckAllAsync()
    {
        SetBusy(true);
        try
        {
            foreach (var e in PlaybookLibrary.All().Where(p => PlaybookSources.For(p) != null)) await PlaybookUpdates.CheckAsync(e);
        }
        catch (Exception ex) { Dialog.Show(_main, "Couldn't check for updates", ex.Message, DialogKind.Error); }
        finally { SetBusy(false); }
        LoadList((_list.SelectedItem as ListBoxItem)?.Tag as string);
    }

    private async Task DownloadUpdateAsync(PlaybookEntry entry)
    {
        try
        {
            ShowProgress($"Downloading {entry.Title} update", "Downloading from GitHub…");
            var r = await PlaybookUpdates.DownloadAsync(entry, new Progress<double>(f => UpdateProgress(f, "Downloading from GitHub…")));
            HideProgress();
            LoadList(entry.Id);
            var fresh = PlaybookLibrary.Get(entry.Id)!;
            // Install = switch to the new version, after showing what changed. Cancelling keeps it downloaded.
            if (fresh.ActiveVersion != r.Version) SwitchVersion(fresh, r.Version);
        }
        catch (Exception ex) { HideProgress(); Dialog.Show(_main, "Download failed", ex.Message, DialogKind.Error); }
        finally { HideProgress(); }
    }

    private void SwitchVersion(PlaybookEntry entry, string target)
    {
        if (target == entry.ActiveVersion) { Dialog.Show(_main, "Already active", $"v{target} is the active version."); return; }
        try
        {
            var (changes, conf) = PlaybookDiff.Compare(PlaybookLibrary.Load(entry.Id, entry.ActiveVersion), PlaybookLibrary.Load(entry.Id, target));
            var lines = conf.Concat(changes.Select(c => $"{(c.Kind == DiffKindText.Added ? "+" : "-")} {c.File}: {c.Summary}")).ToList();
            if (lines.Count == 0) lines.Add("No action changes.");
            var keep = entry.DisabledActions.Count > 0 || entry.OptionsCustomized ? " Your option choices and turned-off actions are kept." : "";
            if (!Dialog.Confirm(_main, $"Switch from v{entry.ActiveVersion} to v{target}?", $"{changes.Count} action change(s). Switching does not apply anything.{keep}", "Switch", DialogKind.Question, lines)) return;
            entry.ActiveVersion = target;
            PlaybookLibrary.Update(entry.Id, e => e.ActiveVersion = target);
            OperationHistory.Add("Playbooks", $"Switched {entry.Title} to v{target}", OperationOutcome.Success);
            LoadList(entry.Id);
        }
        catch (Exception ex) { Dialog.Show(_main, "Can't compare versions", ex.Message, DialogKind.Error); }
    }

    private async Task ApplyAsync(PlaybookEntry entry, int count, int unsupported, int irreversible)
    {
        var notes = new List<string> { $"{count} action(s) will run with administrator rights." };
        var extras = PlaybookLibrary.Extras(PlaybookLibrary.Load(entry.Id, entry.ActiveVersion).Config, entry.SelectedOptions);
        if (extras.Count > 0) notes.Add($"You turned on {extras.Count} option(s) that are off by default:\n" + string.Join("\n", extras.Select(o => "    " + o.Text)));
        if (irreversible > 0) notes.Add($"{irreversible} action(s) run commands, delete files or remove apps. These cannot be rolled back.");
        if (unsupported > 0) notes.Add($"{unsupported} action(s) are not supported by Amethyst and will be skipped and reported.");
        notes.Add("Registry, service and scheduled task changes are backed up for rollback.");
        if (!Dialog.Confirm(_main, $"Apply {entry.Title} v{entry.ActiveVersion}?", "Only apply playbooks you trust.", "Apply", irreversible > 0 ? DialogKind.Warning : DialogKind.Question, notes)) return;
        ShowProgress($"Applying {entry.Title} v{entry.ActiveVersion}", "Waiting for administrator permission…");
        try
        {
            var job = new PlaybookApplyJob { Title = $"{entry.Title} v{entry.ActiveVersion}", PlaybookId = entry.Id, Version = entry.ActiveVersion, Options = entry.SelectedOptions, DisabledActions = entry.DisabledActions };
            var result = await Jobs.RunAsync(_main, job, needsAdmin: true, wantsRestorePoint: true, new Progress<JobProgress>(UpdateProgress));
            HideProgress();
            if (result != null) ShowApplyResult(entry, result);
        }
        finally { HideProgress(); ShowDetail(); }
    }

    private void Remove(PlaybookEntry entry)
    {
        if (!Dialog.Confirm(_main, $"Remove {entry.Title}?", "All imported versions and the run history are deleted from Amethyst. Changes already applied to Windows stay, and you lose the ability to roll them back here.", "Remove", DialogKind.Warning)) return;
        PlaybookLibrary.Remove(entry.Id);
        OperationHistory.Add("Playbooks", $"Removed {entry.Title}", OperationOutcome.Success);
        LoadList();
    }

    private void SetBusy(bool b) => _busy.Visibility = b ? Visibility.Visible : Visibility.Collapsed;

    private Border BuildProgressCard()
    {
        _progressPercent.Foreground = Brushes2.Accent;
        _progressStep.Foreground = Brushes2.Muted;
        var head = new DockPanel();
        DockPanel.SetDock(_progressPercent, Dock.Right);
        head.Children.Add(_progressPercent);
        head.Children.Add(_progressTitle);
        var stack = new StackPanel();
        stack.Children.Add(head);
        stack.Children.Add(_progressBar);
        stack.Children.Add(_progressStep);
        _progressCard = Layout.Panel(stack, new Thickness(16, 14, 16, 14));
        _progressCard.Margin = new Thickness(0, 0, 0, 12);
        _progressCard.Visibility = Visibility.Collapsed;
        return _progressCard;
    }

    private void ShowProgress(string title, string step)
    {
        _progressTitle.Text = title;
        _progressStep.Text = step;
        _progressPercent.Text = "";
        Motion.SetSpin(_progressBar, true);
        _progressBar.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, null);
        _progressBar.Value = 0;
        _progressCard.Visibility = Visibility.Visible;
        Motion.Reveal(_progressCard);
        _listPanel.IsEnabled = _right.IsEnabled = false;
    }

    private void UpdateProgress(JobProgress p)
    {
        if (_progressCard.Visibility != Visibility.Visible) return;
        if (p.Total <= 0) { Motion.SetSpin(_progressBar, true); _progressPercent.Text = ""; _progressStep.Text = p.Step ?? ""; return; }
        var step = p.Done < p.Total ? $"Action {p.Done + 1} of {p.Total}" + (string.IsNullOrWhiteSpace(p.Step) ? "" : "  ·  " + p.Step) : p.Step ?? "Finishing…";
        UpdateProgress(p.Fraction, step);
    }

    private void UpdateProgress(double fraction, string step)
    {
        if (_progressCard.Visibility != Visibility.Visible) return; // a late report after the work finished
        fraction = Math.Clamp(fraction, 0, 1);
        Motion.SetSpin(_progressBar, false);
        Motion.SetProgress(_progressBar, fraction);
        _progressPercent.Text = $"{(int)Math.Round(fraction * 100)}%";
        _progressStep.Text = step;
    }

    private void HideProgress()
    {
        _progressCard.Visibility = Visibility.Collapsed;
        Motion.SetSpin(_progressBar, false);
        _listPanel.IsEnabled = _right.IsEnabled = true;
    }
}
