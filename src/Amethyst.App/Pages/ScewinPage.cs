using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using Amethyst.Core;
using Amethyst.Core.Bios;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Microsoft.Win32;

namespace Amethyst.App.Pages;

/// <summary>A row in the settings list (bound by a data template so 1,000+ rows stay fast).</summary>
public sealed class BiosSettingRow
{
    public required NvramSetting Setting { get; init; }
    public string Name => Setting.Name;
    public string Current => Setting.CurrentLabel;
    public string Pending { get; init; } = "";
    public string Kind => Setting.Kind switch { NvramKind.Options => $"{Setting.Options.Count} options", NvramKind.Number => "number", _ => "read-only" };
}

/// <summary>
/// Everything SCEWIN in one page: the optimizer, individual settings, the user's own presets (Amethyst ships none), the change preview, backups and the
/// activity log. Nothing reaches the BIOS without a fresh read, a backup, an explicit
/// confirmation and a read-back of what SCEWIN actually wrote.
/// </summary>
public sealed class ScewinPage : UserControl
{
    private readonly MainWindow _main;
    private ScewinTool? _tool;
    private readonly BiosHardware _hw = BiosHardware.Current;
    private NvramScript? _current;
    private BiosSnapshotInfo? _currentInfo;
    private readonly List<BiosChange> _pending = [];
    private string _tab = "check";
    /// <summary>Recommendations that are ticked. Filled with the safe ones after each read.</summary>
    private readonly HashSet<string> _ticked = [];
    private NvramScript? _checked;
    private BoardIdentity? _board;
    private List<BiosProfile> _profiles = [];
    private BiosContext? _context;

    private readonly StackPanel _status = new();
    private readonly ContentControl _banner = new();
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal };
    private readonly ContentControl _host = new();
    private readonly StackPanel _busy = new() { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 10) };
    private readonly TextBlock _busyText = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    private Button _read = null!;

    private string _presetCategory = "All categories";
    private string? _presetId;
    private string _search = "";
    private string _filter = "All settings";
    private string? _settingKey;

    public ScewinPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("BIOS Optimizer",
            "Recognises your board, compares its BIOS settings with documented values, and changes only what you pick. Every change is shown first, backed up, written through AMI's SCEWIN and read back.");
        _read = Layout.Button("Scan and optimize", "Primary", async (_, _) => await ScanAsync(), "Reads the BIOS settings, recognises the board and shows what could be better. Changes nothing.");
        actions.Children.Add(_read);
        Content = root;
        AllowDrop = true;
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] f) { ImportFiles(f); e.Handled = true; } };

        var spinner = new ProgressBar { Width = 140, Height = 4, VerticalAlignment = VerticalAlignment.Center };
        Motion.SetSpin(spinner, true);
        _busy.Children.Add(spinner);
        _busy.Children.Add(_busyText);
        body.Children.Add(_busy);
        body.Children.Add(Layout.Panel(_status));
        body.Children.Add(_banner);
        body.Children.Add(new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, 1), Margin = new Thickness(0, 16, 0, 14), Child = _tabs });
        body.Children.Add(_host);
        Loaded += async (_, _) => await RefreshAllAsync();
    }

    /// <summary>
    /// First load: finding SCEWIN (a folder scan and an Authenticode check) and parsing the saved read happen off
    /// the UI thread, so opening the page never freezes the window.
    /// </summary>
    private async Task RefreshAllAsync()
    {
        _busyText.Text = "Checking SCEWIN…";
        _busy.Visibility = Visibility.Visible;
        try
        {
            var (tool, current, info) = await Task.Run(() =>
            {
                var t = Scewin.Locate();
                try { return (t, BiosStore.LoadCurrent(), BiosStore.CurrentInfo); }
                catch (Exception ex)
                {
                    Log.Warn("Saved BIOS read is unreadable: " + ex.Message);
                    return (t, (NvramScript?)null, (BiosSnapshotInfo?)null);
                }
            });
            _tool = tool;
            _current = current;
            _currentInfo = info;
            (_board, _profiles, _context) = await Task.Run(() => (BoardDetection.Current(), BiosProfiles.Load(), BiosContext.Current()));
        }
        finally { _busy.Visibility = Visibility.Collapsed; }
        _read.IsEnabled = CanRun;
        RenderStatus();
        RenderBanner();
        RenderTabs();
        RenderTab();
        await AutoUpdateProfilesAsync();
    }

    private bool CanRun => _tool?.Usable == true && _hw.IsAmi;

    /// <summary>Opens a preset (from search). Works before or after the page has loaded.</summary>
    public void ShowPreset(string id)
    {
        _presetCategory = "All categories";
        _presetId = id;
        _tab = "presets";
        if (IsLoaded) Go("presets");
    }

    /// <summary>Opens a setting from the saved read (from search), filtered to its name.</summary>
    public void ShowSetting(string key, string name)
    {
        _filter = "All settings";
        _search = name;
        _settingKey = key;
        _tab = "settings";
        if (IsLoaded) Go("settings");
    }

    private void RefreshAll()
    {
        _tool = Scewin.Locate();
        try
        {
            _current = BiosStore.LoadCurrent();
            _currentInfo = BiosStore.CurrentInfo;
        }
        catch (Exception ex)
        {
            Log.Warn("Saved BIOS read is unreadable: " + ex.Message);
            _current = null;
        }
        _read.IsEnabled = CanRun;
        RenderStatus();
        RenderBanner();
        RenderTabs();
        RenderTab();
    }

    // ---------- Status ----------

    private void RenderStatus()
    {
        _status.Children.Clear();
        if (_tool == null)
        {
            _status.Children.Add(StatusRow("SCEWIN", Text("Not found. Amethyst doesn't include SCEWIN: it's AMI's software and its license doesn't allow passing it on. "
                + "Use the copy from your board vendor's tools (MSI Center includes it) or one you already have, with amifldrv64.sys and amigendrv64.sys beside it.", Brushes2.Warn),
                Layout.Button("Locate SCEWIN__64.exe…", "Secondary", (_, _) => Locate())));
        }
        else
        {
            var lines = new StackPanel();
            lines.Children.Add(Text(_tool.ExePath, Brushes2.Get("Text.Strong")));
            var version = _currentInfo?.ScewinVersion ?? _current?.UtilityVersion;
            lines.Children.Add(Text((_tool.SignatureValid ? $"Signed by {_tool.Signer}" : "Signature not valid") + "  ·  " + (version != null ? $"version {version}" : "version shown after the first read"),
                _tool.SignatureValid ? Brushes2.Muted : Brushes2.Bad, 12));
            if (_tool.Problem != null) lines.Children.Add(Text(_tool.Problem, Brushes2.Bad, 12));
            _status.Children.Add(StatusRow("SCEWIN", lines, Layout.Button("Change…", "Ghost", (_, _) => Locate())));
        }

        var hw = new StackPanel();
        hw.Children.Add(Text($"{_hw.Board}  ·  BIOS {_hw.BiosVersion}{(_hw.BiosDate.Length > 0 ? $" ({_hw.BiosDate})" : "")}  ·  {_hw.BiosVendor}", Brushes2.Get("Text.Strong")));
        hw.Children.Add(Text(_hw.CpuName, Brushes2.Muted, 12));
        if (!_hw.IsAmi) hw.Children.Add(Text("This firmware isn't AMI Aptio, so SCEWIN can't read or change it. Nothing on this page will run.", Brushes2.Bad, 12));
        _status.Children.Add(StatusRow("This PC", hw));

        var read = _current == null
            ? Text("Not read yet. Read BIOS settings asks for administrator rights (SCEWIN loads a driver); reading changes nothing.", Brushes2.Muted)
            : Text($"{_current.Settings.Count:N0} settings read {(_currentInfo?.Created is { } t ? t.ToString("g") : "")}  ·  layout {_current.HiiCrc32}"
                   + (_currentInfo != null && _currentInfo.BiosVersion.Length > 0 && _currentInfo.BiosVersion != _hw.BiosVersion ? $"  ·  read on BIOS {_currentInfo.BiosVersion}: read again" : ""),
                Brushes2.Get("Text.Strong"));
        _status.Children.Add(StatusRow("Settings", read, null, last: true));
    }

    private static Border StatusRow(string label, UIElement value, UIElement? action = null, bool last = false)
    {
        var g = new Grid { Margin = new Thickness(16, 9, 12, 9) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new TextBlock { Text = label, Foreground = Brushes2.Muted });
        Grid.SetColumn(value, 1);
        g.Children.Add(value);
        if (action is FrameworkElement fe)
        {
            fe.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(fe, 2);
            g.Children.Add(fe);
        }
        return new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Child = g };
    }

    private void RenderBanner()
    {
        var pending = BiosStore.Runs().FirstOrDefault(r => r.AwaitingRestart);
        if (pending == null) { _banner.Content = null; return; }
        var g = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var text = pending.RestartedSince
            ? $"Changes written on {pending.Finished:g} are waiting for confirmation. Windows has restarted since, so the firmware has had a chance to use them."
            : $"Changes written on {pending.Finished:g} take effect after a restart. Restart Windows, then confirm here that the firmware kept them.";
        if (pending.RestartedSince)
        {
            var b = Layout.Button("Confirm now", "Primary", async (_, _) => await ConfirmAsync(pending.Id));
            b.IsEnabled = CanRun;
            DockPanel.SetDock(b, Dock.Right);
            g.Children.Add(b);
        }
        g.Children.Add(Text(text, pending.RestartedSince ? Brushes2.Accent : Brushes2.Warn));
        _banner.Content = g;
    }

    // ---------- Tabs ----------

    private void RenderTabs()
    {
        _tabs.Children.Clear();
        foreach (var (key, label) in new[]
                 {
                     ("check", "Optimizer"), ("settings", "All settings"),
                     ("review", _pending.Count > 0 ? $"Review & apply ({_pending.Count})" : "Review & apply"),
                     ("presets", "My presets"), ("backups", "Backups"), ("activity", "Activity"), ("profiles", "Profiles"),
                 })
        {
            var rb = new RadioButton { Content = label, Style = (Style)FindResource("PageTab"), GroupName = "biosTabs", IsChecked = key == _tab };
            rb.Checked += (_, _) => { _tab = key; RenderTab(); };
            _tabs.Children.Add(rb);
        }
    }

    private void Go(string tab)
    {
        _tab = tab;
        RenderTabs();
        RenderTab();
    }

    private void RenderTab()
    {
        try
        {
            _host.Content = _tab switch
            {
                "check" => OptimizerTab(),
                "profiles" => ProfilesTab(),
                "settings" => SettingsTab(),
                "review" => ReviewTab(),
                "backups" => BackupsTab(),
                "activity" => ActivityTab(),
                _ => PresetsTab(),
            };
        }
        catch (Exception ex)
        {
            Log.Error("BIOS page", ex);
            _host.Content = Text("This section couldn't be shown: " + ex.Message, Brushes2.Bad);
        }
    }

    // ---------- Optimizer ----------

    private BiosAnalysis? _analysis;

    /// <summary>
    /// What the matching profiles say about the last read. Safe changes start ticked; anything that belongs to security, starting
    /// Windows, overclocking or an unchecked profile is chosen one at a time, after its own confirmation.
    /// </summary>
    private UIElement OptimizerTab()
    {
        var root = new StackPanel();
        if (_board == null) return Text("Recognising your board…", Brushes2.Muted);
        if (_board.Ambiguous) root.Children.Add(ClarifyBoard(_board));
        if (_current == null)
        {
            root.Children.Add(BoardPanel(_board, BiosProfiles.Match(_profiles, _board)));
            root.Children.Add(Layout.Section("Nothing scanned yet"));
            root.Children.Add(Text("Scan and optimize reads the BIOS settings once with SCEWIN, which asks for administrator rights. You then see every setting that could be better, why, and what it is based on. Scanning changes nothing.", Brushes2.Muted));
            if (!CanRun) root.Children.Add(Text(_hw.IsAmi ? "SCEWIN has to be set up first. See above." : "This PC's firmware isn't one SCEWIN works with, so its settings can't be read.", Brushes2.Warn, margin: new Thickness(0, 8, 0, 0)));
            return root;
        }
        var a = _analysis = BiosOptimizer.Analyze(_current, _board, _context ??= BiosContext.Current(), _profiles);
        // A scan starts a new selection (it clears _checked). A dry run or an apply reads again too, but keeps what was picked.
        if (_checked == null || _checked.HiiCrc32 != _current.HiiCrc32) { _ticked.Clear(); _ticked.UnionWith(a.SafeSelection()); }
        _checked = _current;
        _ticked.RemoveWhere(id => !a.Items.Any(i => i.Id == id && i.CanChange));
        if (_currentInfo != null && (_currentInfo.Created < BiosStore.BootTime || (_currentInfo.BiosVersion.Length > 0 && _currentInfo.BiosVersion != _hw.BiosVersion)))
        {
            var stale = Layout.Notice(_currentInfo.Created < BiosStore.BootTime ? $"These settings were read on {_currentInfo.Created:g}, before Windows last started, so they may have changed since. Scan again to be sure." : "The BIOS was updated since these settings were read. Scan again.", Tone.Warn);
            stale.Margin = new Thickness(0, 0, 0, 12);
            root.Children.Add(stale);
        }
        root.Children.Add(BoardPanel(_board, a.Profiles));

        var summary = Text("", Brushes2.Get("Text.Soft"), 12.5);
        var apply = Layout.Button("", "Primary", async (_, _) => { if (Chosen(a) is { } x) await ApplyAsync(x.Changes, x.Watch); });
        var dry = Layout.Button("Dry run", "Ghost", async (_, _) => { if (Chosen(a) is { } x) await DryRunAsync(x.Changes, x.Watch); }, DryRunTip);
        void Count()
        {
            var n = _ticked.Count;
            apply.Content = n == 0 ? "Nothing selected" : $"Apply {n} change{(n == 1 ? "" : "s")}…";
            apply.IsEnabled = dry.IsEnabled = n > 0 && CanRun;
            System.Windows.Automation.AutomationProperties.SetName(apply, (string)apply.Content);
            summary.Text = $"{a.Changes.Count} recommendation{(a.Changes.Count == 1 ? "" : "s")}, {n} selected. {a.AlreadyRight} already right, {a.Skipped} left alone, {a.Unsupported} not offered by this BIOS.";
        }
        Count();
        var bar = new WrapPanel { Margin = new Thickness(-8, 10, 0, 12) };
        bar.Children.Add(Layout.Button("Select all safe changes", "Secondary", (_, _) => { _ticked.UnionWith(a.SafeSelection()); RenderTab(); }, "Low or moderate risk, at the board's default now, and not about security, overclocking or how Windows starts"));
        bar.Children.Add(Layout.Button("Clear", "Ghost", (_, _) => { _ticked.Clear(); RenderTab(); }));
        bar.Children.Add(dry);
        bar.Children.Add(Layout.Button("Save as a list…", "Ghost", (_, _) => SaveList(a.Changes.Where(i => _ticked.Contains(i.Id)).Select(i => i.Finding.Change!).ToList()), "The selected changes with instructions for making them yourself in the BIOS setup. Changes nothing."));
        bar.Children.Add(apply);
        root.Children.Add(Layout.Section("Recommendations"));
        root.Children.Add(summary);
        root.Children.Add(bar);

        if (a.Changes.Count == 0) root.Children.Add(Text("Every documented setting this BIOS offers is already right. There is nothing to change.", Brushes2.Ok, margin: new Thickness(0, 0, 0, 12)));
        else root.Children.Add(Rows(a.Changes, Count));

        var rest = a.Items.Where(i => !i.CanChange).ToList();
        if (rest.Count > 0)
        {
            root.Children.Add(Layout.Section("Nothing to change"));
            root.Children.Add(Rows(rest, Count));
        }

        root.Children.Add(Layout.Section("Everything else in this BIOS"));
        root.Children.Add(Text($"The other settings are listed under All settings. {a.Review.AtDefault:N0} are at the board's default, {a.Review.Customized.Count:N0} were changed from it, and for {a.Review.Unknown:N0} the BIOS doesn't say. "
                               + "No matching profile covers these, so Amethyst has no recommendation and doesn't touch them.", Brushes2.Muted, 12.5));
        if (a.Review.Customized.Count > 0)
        {
            var changed = Layout.Expandable(Text($"{a.Review.Customized.Count:N0} changed from the default", Brushes2.Get("Text")), null, () => Text(string.Join("\n", a.Review.Customized), Brushes2.Get("Text.Soft"), 12), "Changed from the default", last: true);
            var panel = Layout.Panel(changed);
            panel.Margin = new Thickness(0, 10, 0, 0);
            root.Children.Add(panel);
        }
        return root;
    }

    /// <summary>The ticked changes, and the values they depend on; null, after saying why, when they don't work together.</summary>
    private (List<BiosChange> Changes, Dictionary<string, string> Watch)? Chosen(BiosAnalysis a)
    {
        if (a.Problems(_ticked) is { Count: > 0 } problems)
        {
            Dialog.Show(_main, "These don't work together yet", "Change the selection first.", DialogKind.Warning, problems);
            return null;
        }
        var picked = a.Changes.Where(i => _ticked.Contains(i.Id)).ToList();
        var watch = new Dictionary<string, string>();
        foreach (var id in picked.SelectMany(i => i.Rule.Requires.Concat(i.Rule.ConflictsWith)).Where(id => !_ticked.Contains(id)).Distinct())
            if (a.Items.FirstOrDefault(i => i.Id == id)?.Finding.Setting is { CurrentCode: { } code } s) watch[s.Key] = code;
        return (picked.Select(i => { i.Finding.Change!.Include = true; return i.Finding.Change; }).ToList(), watch);
    }

    private Border BoardPanel(BoardIdentity id, List<BiosProfileMatched> matches)
    {
        var best = matches.FirstOrDefault(m => m.Profile.Trusted);
        var coverage = BiosProfiles.Coverage(matches, id);
        var sp = new StackPanel();
        sp.Children.Add(StatusRow("Board", Text(id.Display + (id.Revision.Length > 0 ? $", revision {id.Revision}" : "") + (id.BoardCode.Length > 0 ? $" ({id.BoardCode})" : ""), Brushes2.Get("Text.Strong"))));
        sp.Children.Add(StatusRow("Platform", Text(string.Join("  ·  ", new[] { id.Platform, id.Chipset.Length > 0 ? $"{id.Chipset} ({id.ChipsetSource})" : "chipset not recognised", id.CpuArchitecture, id.MemorySummary }.Where(x => x.Length > 0)), Brushes2.Get("Text.Soft"))));
        sp.Children.Add(Layout.Expandable(Labelled("Profile", best == null ? "None" : best.Profile.Title), Layout.Pill(coverage[0].State == "None" ? "No profile for this exact board" : coverage[0].State, coverage[0].State == "Verified" ? Tone.Ok : Tone.Neutral), () =>
        {
            var d = new StackPanel();
            d.Children.Add(Layout.Detail(coverage.Select(c => (c.Level, $"{c.State}. {c.Detail}")), 150));
            d.Children.Add(Text("A closer profile always goes before a looser one. Whatever a profile says, a value is only offered if this BIOS lists the setting and that option.", Brushes2.Muted, 12, new Thickness(0, 6, 0, 0)));
            return d;
        }, "Profile coverage", last: true));
        return Layout.Panel(sp);
    }

    private static UIElement Labelled(string label, string value)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(new TextBlock { Text = label, Foreground = Brushes2.Muted });
        var v = Text(value, Brushes2.Get("Text.Strong"));
        Grid.SetColumn(v, 1);
        g.Children.Add(v);
        return g;
    }

    /// <summary>The board's data contradicts itself: nothing is picked automatically until the user says which it is.</summary>
    private UIElement ClarifyBoard(BoardIdentity id)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        UIElement? action = null;
        if (id.Candidates.Count > 1)
        {
            var box = new ComboBox { Width = 180, ItemsSource = new[] { "Choose the chipset" }.Concat(id.Candidates).ToList(), SelectedIndex = 0 };
            System.Windows.Automation.AutomationProperties.SetName(box, "Chipset");
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedIndex < 1) return;
                AppSettings.Current.BiosChipsetChoice = (string)box.SelectedItem;
                AppSettings.Current.Save();
                _board = BoardDetection.Current();
                _checked = null;
                RenderTab();
            };
            action = box;
        }
        sp.Children.Add(Layout.Notice(string.Join(" ", id.Ambiguities) + " Until this is clear, only the general rules are used and nothing is selected for you." + (action != null ? " The chipset is printed on the board's box and in its manual." : ""), Tone.Warn, action));
        return sp;
    }

    private Border Rows(List<BiosRecommendation> items, Action ticked)
    {
        var rows = new StackPanel();
        var list = items.OrderBy(i => Array.IndexOf(BiosProfiles.Categories, i.Rule.Category)).ThenBy(i => i.Finding.State).ThenBy(i => i.Finding.Title, StringComparer.Ordinal).ToList();
        string? category = null;
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].Rule.Category != category)
            {
                category = list[i].Rule.Category;
                rows.Children.Add(new TextBlock { Text = category.ToUpperInvariant(), Style = (Style)FindResource("Eyebrow"), Margin = new Thickness(16, i == 0 ? 12 : 16, 0, 4) });
            }
            rows.Children.Add(RecommendationRow(list[i], ticked, i == list.Count - 1));
        }
        return Layout.Panel(rows);
    }

    private static string RiskWord(BiosRisk r) => r switch { BiosRisk.High => "High risk", BiosRisk.Caution => "Check after restart", _ => "Low risk" };

    private Border RecommendationRow(BiosRecommendation r, Action ticked, bool last)
    {
        var (f, k) = (r.Finding, r.Rule);
        var text = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        text.Children.Add(Text(f.Title, Brushes2.Get("Text")));
        var line = new TextBlock { Foreground = Brushes2.Muted, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
        if (f.Change != null)
        {
            line.Inlines.Add(f.Current + "  →  ");
            line.Inlines.Add(new System.Windows.Documents.Run(f.Recommended) { Foreground = Brushes2.Accent });
            line.Inlines.Add($"   ·   {BiosOptimizer.Label(k.Relevance)}");
        }
        else line.Text = f.Setting == null ? f.Detail : $"{f.Current}   ·   {(f.Detail.Length > 0 ? f.Detail : "Already right.")}";
        text.Children.Add(line);
        var side = new StackPanel { Orientation = Orientation.Horizontal };
        side.Children.Add(f.Change == null
            ? Layout.Pill(BiosKnowledge.Label(f.State), f.State switch { BiosState.AlreadyOptimized => Tone.Ok, BiosState.PotentiallyConflicting => Tone.Warn, _ => Tone.Neutral })
            : Layout.Pill(RiskWord(r.Risk), r.Risk switch { BiosRisk.High => Tone.Bad, BiosRisk.Caution => Tone.Warn, _ => Tone.Neutral }));
        if (f.Change != null)
        {
            var box = new CheckBox { IsChecked = _ticked.Contains(r.Id), Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = r.Hold.Length > 0 ? r.Hold + " Asks before it is selected." : "Include this change" };
            System.Windows.Automation.AutomationProperties.SetName(box, "Include " + f.Title);
            box.Click += (_, _) =>
            {
                if (box.IsChecked != true) _ticked.Remove(r.Id);
                else if (r.Hold.Length == 0 || Agreed(r)) _ticked.Add(r.Id);
                else box.IsChecked = false;
                ticked();
            };
            side.Children.Add(box);
        }
        return Layout.Expandable(text, side, () =>
        {
            var sp = new StackPanel();
            sp.Children.Add(Layout.Detail(
            [
                ("Found", f.Detail), ("Not selected for you", r.Hold), ("In this BIOS", f.Setting?.Name ?? ""), ("Now", f.Current), ("Recommended", f.Recommended), ("Options", f.Setting is { Kind: NvramKind.Options } s ? string.Join(", ", s.Options.Select(o => o.Label)) : ""),
                ("Board's default", f.Setting == null ? "" : f.Setting.Default is { } d ? f.Setting.Options.FirstOrDefault(o => NvramSetting.SameCode(o.Code, d))?.Label ?? d : k.Default.Length > 0 ? k.Default : "The BIOS doesn't say"),
                ("What it does", k.Why), ("Good for", BiosOptimizer.Label(k.Relevance) + ". " + k.Benefit), ("Risk", RiskWord(r.Risk) + ". " + k.Downside), ("Confidence", k.Confidence.Length > 0 ? char.ToUpperInvariant(k.Confidence[0]) + k.Confidence[1..] : ""),
                ("Needs", string.Join(", ", k.Requires.Select(Named))), ("Doesn't work with", string.Join(", ", k.ConflictsWith.Select(id => Named(id) + " set wrong"))), ("From", r.Attribution), ("Takes effect", k.RebootRequired ? "After a restart" : "At once"),
            ], 140));
            if (k.Source.StartsWith("https://", StringComparison.Ordinal))
            {
                var source = Layout.Button("Read the source", "Ghost", (_, _) => Native.Open(k.Source), k.Source);
                source.HorizontalAlignment = HorizontalAlignment.Left;
                source.Margin = new Thickness(-8, 8, 0, 0);
                sp.Children.Add(source);
            }
            return sp;
        }, f.Title, last);

        string Named(string id) => _analysis?.Items.FirstOrDefault(i => i.Id == id)?.Finding.Title ?? id;
    }

    /// <summary>One setting that is never part of a group: explained and agreed to by itself, then still part of the final confirmation.</summary>
    private bool Agreed(BiosRecommendation r) => Dialog.Confirm(_main, $"Include {r.Finding.Title}?", $"{r.Finding.Setting!.Name}: {r.Finding.Current} → {r.Finding.Recommended}. {r.Hold}", "Include", DialogKind.Warning,
        [r.Rule.Why, "Risk: " + r.Rule.Downside, "From: " + r.Attribution, "This only selects it. Writing to the BIOS asks again."], acknowledge: "I understand what this setting does and want to change it.");

    // ---------- Profiles ----------

    private UIElement ProfilesTab()
    {
        var root = new StackPanel();
        var bar = new WrapPanel { Margin = new Thickness(-8, 0, 0, 10) };
        var update = Layout.Button("Check for new profiles", "Secondary", async (_, _) => await UpdateProfilesAsync(quiet: false), BiosProfileStore.CanUpdate ? "Downloads Amethyst's signed profile package from GitHub" : "Not available yet: Amethyst has no key to check downloaded profiles with. New profiles come with app updates until then.");
        update.IsEnabled = BiosProfileStore.CanUpdate;
        ToolTipService.SetShowOnDisabled(update, true);
        bar.Children.Add(update);
        bar.Children.Add(Layout.Button("Import profile…", "Ghost", (_, _) => PickImport("BIOS profiles (*.json)|*.json")));
        bar.Children.Add(Layout.Button("Save compatibility report…", "Ghost", (_, _) => SaveReport(null), "Board, BIOS version and processor, to send in with a profile. No names or serial numbers."));
        bar.Children.Add(Layout.Button("How to make a profile", "Ghost", (_, _) => Native.Open($"https://github.com/{AppInfo.Repository}/blob/main/docs/BIOS_PROFILES.md")));
        root.Children.Add(bar);
        if (_board == null) return root;
        root.Children.Add(Text("Profiles say which settings are worth changing on which boards, and why. They contain only text: nothing in them is run, and they can't set voltages, clocks, memory timings or power limits, or turn off security.", Brushes2.Muted, 12.5));
        root.Children.Add(Layout.Section("Coverage of this board"));
        root.Children.Add(Layout.Facts(BiosProfiles.Coverage(BiosProfiles.Match(_profiles, _board), _board).Select(c => (c.Level, $"{c.State}. {c.Detail}")), 170));
        root.Children.Add(Layout.Section($"Installed profiles ({_profiles.Count})"));
        var rows = new StackPanel();
        var list = _profiles.OrderBy(p => BiosProfiles.Fit(p, _board) is { } t ? (int)t : 99).ThenBy(p => p.Title, StringComparer.Ordinal).ToList();
        for (var i = 0; i < list.Count; i++)
        {
            var p = list[i];
            var fits = BiosProfiles.Fit(p, _board) != null;
            var text = new StackPanel();
            text.Children.Add(Text(p.Title, Brushes2.Get("Text")));
            text.Children.Add(Text($"{p.Settings.Count} setting{(p.Settings.Count == 1 ? "" : "s")}  ·  version {p.Version}  ·  {(p.Origin == BiosProfileOrigin.Community ? "imported by you" : p.Origin == BiosProfileOrigin.Official ? "signed package" : "built in")}", Brushes2.Muted, 12));
            var side = new StackPanel { Orientation = Orientation.Horizontal };
            side.Children.Add(Layout.Pill(!p.Trusted ? "Unverified" : p.Verification == BiosVerification.Verified ? "Verified" : "Documented", !p.Trusted ? Tone.Warn : p.Verification == BiosVerification.Verified ? Tone.Ok : Tone.Neutral));
            if (fits) side.Children.Insert(0, new Border { Child = Layout.Pill("For this PC", Tone.Accent), Margin = new Thickness(0, 0, 8, 0) });
            rows.Children.Add(Layout.Expandable(text, side, () =>
            {
                var sp = new StackPanel();
                sp.Children.Add(Layout.Detail([("Id", p.Id), ("By", p.Author), ("Updated", p.Updated), ("Settings", string.Join(", ", p.Settings.Select(s => s.Title))), ("Tried on", string.Join("\n", p.Tests.Select(t => $"{t.Board}, BIOS {t.Bios}, {t.Date}: {t.Result}"))), ("Changes", string.Join("\n", p.Changes))], 110));
                if (p.Origin == BiosProfileOrigin.Community)
                {
                    var remove = Layout.Button("Remove", "Danger", (_, _) =>
                    {
                        if (!Dialog.Confirm(_main, "Remove this profile?", $"{p.Title}. BIOS settings aren't changed by this.", "Remove", DialogKind.Warning)) return;
                        BiosProfileStore.Remove(p.Id);
                        _profiles = BiosProfiles.Load();
                        RenderTab();
                    });
                    remove.HorizontalAlignment = HorizontalAlignment.Left;
                    remove.Margin = new Thickness(-8, 8, 0, 0);
                    sp.Children.Add(remove);
                }
                return sp;
            }, p.Title, i == list.Count - 1));
        }
        root.Children.Add(Layout.Panel(rows));
        return root;
    }

    /// <summary>At most once a day, when this page is opened, and only with the app's own update check on.</summary>
    private async Task AutoUpdateProfilesAsync()
    {
        var s = AppSettings.Current;
        if (!BiosProfileStore.CanUpdate || !s.CheckForUpdatesOnLaunch || DateTime.Now - s.LastBiosProfileCheck < TimeSpan.FromDays(1)) return;
        await UpdateProfilesAsync(quiet: true);
    }

    private async Task UpdateProfilesAsync(bool quiet)
    {
        try
        {
            var package = await BiosProfileStore.UpdateAsync();
            AppSettings.Current.LastBiosProfileCheck = DateTime.Now;
            AppSettings.Current.Save();
            if (package != null)
            {
                _profiles = await Task.Run(BiosProfiles.Load);
                _main.Toast($"BIOS profiles updated ({package.Profiles.Count})");
                RenderTab();
            }
            else if (!quiet) _main.Toast("You have the newest BIOS profiles");
        }
        catch (Exception ex)
        {
            Log.Warn("BIOS profile update: " + ex.Message);
            if (!quiet) Dialog.Show(_main, "The profiles couldn't be updated", ex.Message, DialogKind.Warning);
        }
    }

    private void SaveReport(BiosApplyRecord? run)
    {
        if (_board == null) return;
        var dlg = new SaveFileDialog { Filter = "Report (*.json)|*.json", FileName = Safe($"bios-report {_board.Display} {_hw.BiosVersion}.json") };
        if (dlg.ShowDialog(_main) != true) return;
        try { File.WriteAllText(dlg.FileName, BiosReport.Build(_board, run, _current)); _main.Toast("Report saved"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Dialog.Show(_main, "The report couldn't be saved", ex.Message, DialogKind.Error); }
    }

    /// <summary>For boards SCEWIN can't write to, and for anyone who would rather do it by hand.</summary>
    private void SaveList(List<BiosChange> changes)
    {
        var dlg = new SaveFileDialog { Filter = "Text (*.txt)|*.txt", FileName = $"BIOS changes {DateTime.Now:yyyy-MM-dd}.txt" };
        if (dlg.ShowDialog(_main) != true) return;
        var lines = new List<string>
        {
            "BIOS changes to make by hand. None of these has been made: this file is only a list.", $"{_hw.Board}, BIOS {_hw.BiosVersion}", "",
            "1. Restart the PC and press the key it shows for BIOS setup (usually Del or F2).", "2. Find each setting by its name, most boards have a search, and note its value before you change it.",
            "3. Save and exit. If the PC doesn't start, clear CMOS as the board's manual describes.", "",
        };
        lines.AddRange(changes.Select(c => $"{c.Name}\r\n    from: {c.From}\r\n    to:   {c.To}" + (c.RiskReason is { Length: > 0 } r ? $"\r\n    note: {r}" : "")));
        try { File.WriteAllLines(dlg.FileName, lines); _main.Toast("List saved"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Dialog.Show(_main, "The list couldn't be saved", ex.Message, DialogKind.Error); }
    }

    // ---------- Presets ----------

    private UIElement PresetsTab()
    {
        var all = BiosPresets.Custom();
        if (all.Count == 0)
        {
            var none = new StackPanel();
            none.Children.Add(Layout.Empty("You have no presets, and Amethyst doesn't include any. Import a preset file you trust, or save the changes in Review & apply as your own.", "\uE8A5"));
            var start = PresetButtons();
            start.HorizontalAlignment = HorizontalAlignment.Center;
            none.Children.Add(start);
            return none;
        }
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        var left = new StackPanel();
        var category = new ComboBox { ItemsSource = new[] { "All categories" }.Concat(BiosPresets.Categories).ToList(), SelectedItem = _presetCategory, Margin = new Thickness(0, 0, 0, 8) };
        category.SelectionChanged += (_, _) => { _presetCategory = (string)category.SelectedItem; RenderTab(); };
        left.Children.Add(category);

        var shown = all.Where(p => _presetCategory == "All categories" || p.Category == _presetCategory)
            .OrderBy(p => Array.IndexOf(BiosPresets.Categories, p.Category)).ThenBy(p => p.Title).ToList();
        var list = new ListBox { Style = (Style)FindResource("SelectList"), MaxHeight = 420 };
        foreach (var p in shown)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = p.Title, Foreground = Brushes2.Get("Text.Strong"), TextWrapping = TextWrapping.Wrap });
            var line = new TextBlock { FontSize = 11.5, Foreground = Brushes2.Muted, Text = $"{p.Category}  ·  {p.Platform}" };
            if (_current != null)
            {
                var fit = BiosPresets.Check(p, _current, _hw).Fit;
                line.Inlines.Add(new System.Windows.Documents.Run("  ·  " + FitWord(fit)) { Foreground = FitBrush(fit) });
            }
            sp.Children.Add(line);
            var li = new ListBoxItem { Content = sp, Tag = p.Id };
            System.Windows.Automation.AutomationProperties.SetName(li, p.Title);
            list.Items.Add(li);
        }
        if (shown.Count == 0) list.Items.Add(new ListBoxItem { Content = Text("No presets in this category.", Brushes2.Muted), IsEnabled = false });
        list.SelectedItem = list.Items.OfType<ListBoxItem>().FirstOrDefault(i => (i.Tag as string) == _presetId) ?? list.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag != null);
        var detail = new ContentControl();
        list.SelectionChanged += (_, _) =>
        {
            _presetId = (list.SelectedItem as ListBoxItem)?.Tag as string;
            detail.Content = PresetDetail(all.FirstOrDefault(p => p.Id == _presetId));
        };
        _presetId = (list.SelectedItem as ListBoxItem)?.Tag as string;
        detail.Content = PresetDetail(all.FirstOrDefault(p => p.Id == _presetId));
        left.Children.Add(Layout.Panel(list, new Thickness(4)));
        left.Children.Add(PresetButtons());
        grid.Children.Add(left);
        Grid.SetColumn(detail, 2);
        grid.Children.Add(detail);
        return grid;
    }

    private WrapPanel PresetButtons()
    {
        var w = new WrapPanel { Margin = new Thickness(-8, 8, 0, 0) };
        w.Children.Add(Layout.Button("Import preset…", "Ghost", (_, _) => PickImport("BIOS presets (*.json;*.txt)|*.json;*.txt")));
        w.Children.Add(Layout.Button("New from my changes…", "Ghost", (_, _) => SaveChangesAsPreset(), "Saves the changes in Review & apply as your own preset"));
        return w;
    }

    private UIElement PresetDetail(BiosPreset? p)
    {
        if (p == null) return Layout.Panel(Text("Pick a preset to see what it changes.", Brushes2.Muted, margin: new Thickness(16)));
        var sp = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
        sp.Children.Add(new TextBlock { Text = p.Title, Style = (Style)FindResource("SectionTitle"), TextWrapping = TextWrapping.Wrap });
        sp.Children.Add(Text($"{p.Category}  ·  {(p.Platform == "Any" ? "any platform" : p.Platform + " only")}{(p.CpuMatchText != null ? "  ·  " + p.CpuMatchText : "")}"
                             + (p.Author != null ? $"  ·  by {p.Author}" : "") + (p.VerifiedOn != null ? $"  ·  names checked on {p.VerifiedOn}" : ""), Brushes2.Muted, 12));
        if (p.Description.Length > 0) sp.Children.Add(Text(p.Description, Brushes2.Get("Text"), margin: new Thickness(0, 8, 0, 0)));

        sp.Children.Add(Eyebrow("COMPATIBILITY"));
        PresetCheck? check = _current != null ? BiosPresets.Check(p, _current, _hw) : null;
        sp.Children.Add(check == null
            ? Text("Read your BIOS settings first; the preset is then checked against them, setting by setting.", Brushes2.Warn)
            : Text($"{FitWord(check.Fit)}: {check.Summary}", FitBrush(check.Fit)));

        sp.Children.Add(Eyebrow("SETTINGS"));
        string? section = null;
        foreach (var e in p.Settings)
        {
            if (e.Section != null && e.Section != section)
            {
                section = e.Section;
                sp.Children.Add(Text(section, Brushes2.Muted, 12, new Thickness(0, 10, 0, 2)));
            }
            var status = check?.Entries.FirstOrDefault(x => x.Entry == e);
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
            var name = new StackPanel();
            name.Children.Add(Text($"{e.Name} = {e.Value}", Brushes2.Get("Text.Strong")));
            if (e.Note != null) name.Children.Add(Text(e.Note, Brushes2.Muted, 11.5));
            row.Children.Add(name);
            if (status != null)
            {
                var s = Text(status.Detail, status.Status switch
                {
                    PresetEntryStatus.WillChange => Brushes2.Accent,
                    PresetEntryStatus.AlreadySet => Brushes2.Muted,
                    _ => Brushes2.Warn,
                }, 12, new Thickness(12, 0, 0, 0));
                Grid.SetColumn(s, 1);
                row.Children.Add(s);
            }
            sp.Children.Add(row);
        }

        var buttons = new WrapPanel { Margin = new Thickness(-8, 14, 0, 0) };
        var changes = check?.Changes ?? [];
        var add = Layout.Button(changes.Count > 0 ? $"Review {changes.Count} change{(changes.Count == 1 ? "" : "s")}" : "Nothing to change", "Primary", (_, _) =>
        {
            Merge(changes);
            Go("review");
        });
        add.IsEnabled = check != null && check.Fit != PresetFit.Incompatible && changes.Count > 0;
        if (check?.Blocker != null) add.ToolTip = check.Blocker;
        buttons.Children.Add(add);
        buttons.Children.Add(Layout.Button("Export…", "Ghost", (_, _) =>
        {
            var dlg = new SaveFileDialog { Filter = "Amethyst BIOS preset (*.json)|*.json", FileName = Safe(p.Title) + ".json" };
            if (dlg.ShowDialog(_main) == true) BiosPresets.Export(p, dlg.FileName);
        }));
        buttons.Children.Add(Layout.Button("Delete", "Danger", (_, _) =>
        {
            if (!Dialog.Confirm(_main, "Delete this preset?", p.Title, "Delete", DialogKind.Warning)) return;
            BiosPresets.DeleteCustom(p);
            _presetId = null;
            RenderTab();
        }));
        sp.Children.Add(buttons);
        return Layout.Panel(sp);
    }

    private static string FitWord(PresetFit f) => f switch { PresetFit.Compatible => "Compatible", PresetFit.Partial => "Partly compatible", _ => "Not compatible" };

    private static Brush FitBrush(PresetFit f) => f switch { PresetFit.Compatible => Brushes2.Ok, PresetFit.Partial => Brushes2.Warn, _ => Brushes2.Bad };

    private void SaveChangesAsPreset()
    {
        if (_pending.Count == 0)
        {
            Dialog.Show(_main, "No changes to save", "Change some settings first (All settings tab), then save them as a preset.");
            return;
        }
        var title = Dialog.Prompt(_main, "New preset", $"Saves the {_pending.Count} change(s) in Review & apply as a preset you can reuse or share.", "My BIOS preset");
        if (title == null) return;
        var preset = BiosPresets.SaveCustom(new BiosPreset
        {
            Title = title, Category = "Custom", Platform = _hw.CpuVendor is "AMD" or "Intel" ? _hw.CpuVendor : "Any",
            Description = $"Made on {_hw.Board} (BIOS {_hw.BiosVersion}).",
            Settings = _pending.Select(c => new BiosPresetEntry { Name = c.Name, Value = c.To }).ToList(),
        });
        _presetId = preset.Id;
        _presetCategory = "All categories";
        Go("presets");
    }

    // ---------- Settings ----------

    private UIElement SettingsTab()
    {
        if (_current == null) return NeedRead("Read your BIOS settings to browse and change them.");
        var root = new StackPanel();
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var filter = new ComboBox { Width = 170, ItemsSource = new[] { "All settings", "Changed", "Lists", "Numbers", "Read-only" }, SelectedItem = _filter, Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(filter, Dock.Right);
        bar.Children.Add(filter);
        var exportButtons = new StackPanel { Orientation = Orientation.Horizontal };
        exportButtons.Children.Add(Layout.Button("Import nvram.txt…", "Ghost", (_, _) => PickImport("SCEWIN scripts (*.txt)|*.txt")));
        exportButtons.Children.Add(Layout.Button("Export current…", "Ghost", (_, _) => ExportScript(BiosStore.CurrentPath, "nvram")));
        DockPanel.SetDock(exportButtons, Dock.Right);
        bar.Children.Add(exportButtons);
        var search = new TextBox { Text = _search, ToolTip = "Search names and help text" };
        System.Windows.Automation.AutomationProperties.SetName(search, "Search settings");
        bar.Children.Add(search);
        root.Children.Add(bar);

        var count = Text("", Brushes2.Muted, 11.5, new Thickness(2, 0, 0, 6));
        root.Children.Add(count);
        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
        var left = new StackPanel();
        split.Children.Add(left);
        var header = new Grid { Margin = new Thickness(14, 0, 14, 4) };
        foreach (var (t, w, c) in new[] { ("SETTING", new GridLength(1, GridUnitType.Star), 0), ("CURRENT", new GridLength(140), 1), ("CHANGE TO", new GridLength(120), 2) })
        {
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            var tb = new TextBlock { Text = t, Style = (Style)FindResource("Eyebrow") };
            Grid.SetColumn(tb, c);
            header.Children.Add(tb);
        }
        left.Children.Add(header);
        var list = new ListBox { Style = (Style)FindResource("SelectList"), Height = 420, ItemTemplate = RowTemplate.Value };
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        left.Children.Add(Layout.Panel(list, new Thickness(4)));
        var editor = new ContentControl { Margin = new Thickness(0, 22, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        Grid.SetColumn(editor, 2);
        split.Children.Add(editor);
        root.Children.Add(split);

        void Fill()
        {
            var pendingByKey = _pending.ToDictionary(c => c.Key);
            var rows = _current!.Settings
                .Where(s => _search.Length == 0 || s.Name.Contains(_search, StringComparison.OrdinalIgnoreCase) || s.Help.Contains(_search, StringComparison.OrdinalIgnoreCase))
                .Where(s => _filter switch
                {
                    "Changed" => pendingByKey.ContainsKey(s.Key),
                    "Lists" => s.Kind == NvramKind.Options,
                    "Numbers" => s.Kind == NvramKind.Number,
                    "Read-only" => s.Kind == NvramKind.Raw,
                    _ => true,
                })
                .Select(s => new BiosSettingRow { Setting = s, Pending = pendingByKey.TryGetValue(s.Key, out var c) ? "→ " + c.To : "" })
                .ToList();
            list.ItemsSource = rows;
            count.Text = $"{rows.Count:N0} of {_current.Settings.Count:N0} settings";
            list.SelectedItem = rows.FirstOrDefault(r => r.Setting.Key == _settingKey);
        }
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is BiosSettingRow r) { _settingKey = r.Setting.Key; editor.Content = SettingEditor(r.Setting, Fill); }
        };
        search.TextChanged += (_, _) => { _search = search.Text.Trim(); Fill(); };
        filter.SelectionChanged += (_, _) => { _filter = (string)filter.SelectedItem; Fill(); };
        Fill();
        var selected = _current.Find(_settingKey ?? "");
        editor.Content = selected != null ? SettingEditor(selected, Fill) : Text("Select a setting to see its help text and change it.", Brushes2.Muted);
        return root;
    }

    private static readonly Lazy<DataTemplate> RowTemplate = new(() => (DataTemplate)XamlReader.Parse("""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
          <Grid>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width="*" /><ColumnDefinition Width="140" /><ColumnDefinition Width="120" />
            </Grid.ColumnDefinitions>
            <StackPanel>
              <TextBlock Text="{Binding Name}" Foreground="{DynamicResource Text.Strong}" TextTrimming="CharacterEllipsis" />
              <TextBlock Text="{Binding Kind}" Foreground="{DynamicResource Text.Muted}" FontSize="11" />
            </StackPanel>
            <TextBlock Grid.Column="1" Text="{Binding Current}" Foreground="{DynamicResource Text.Soft}" TextTrimming="CharacterEllipsis" VerticalAlignment="Center" Margin="0,0,8,0" />
            <TextBlock Grid.Column="2" Text="{Binding Pending}" Foreground="{DynamicResource Accent.Text}" TextTrimming="CharacterEllipsis" VerticalAlignment="Center" />
          </Grid>
        </DataTemplate>
        """));

    private UIElement SettingEditor(NvramSetting s, Action refreshList)
    {
        var sp = new StackPanel { Margin = new Thickness(16, 12, 16, 14) };
        sp.Children.Add(new TextBlock { Text = s.Name, Style = (Style)FindResource("SectionTitle"), TextWrapping = TextWrapping.Wrap });
        if (s.Help.Length > 0 && s.Help != s.Name) sp.Children.Add(Text(s.Help, Brushes2.Get("Text"), 12.5, new Thickness(0, 4, 0, 0)));
        sp.Children.Add(Text($"Current: {s.CurrentLabel}  ·  token {s.Token}, offset {s.Offset}, width {s.Width}", Brushes2.Muted, 11.5, new Thickness(0, 6, 0, 8)));
        var existing = _pending.FirstOrDefault(c => c.Key == s.Key);
        if (s.Kind == NvramKind.Raw)
        {
            sp.Children.Add(Text("This value isn't a list or a plain number, so it can't be changed here safely. It's shown for reference.", Brushes2.Warn));
            return Layout.Panel(sp);
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        Func<string> read;
        if (s.Kind == NvramKind.Options)
        {
            var combo = new ComboBox { Width = 290, ItemsSource = s.Options.Select(o => $"{o.Label}  [{o.Code}]").ToList() };
            var pick = existing?.ToCode is { } code ? s.Options.FindIndex(o => NvramSetting.SameCode(o.Code, code)) : s.Selected;
            combo.SelectedIndex = Math.Max(0, pick);
            System.Windows.Automation.AutomationProperties.SetName(combo, "New value");
            row.Children.Add(combo);
            read = () => "[" + s.Options[combo.SelectedIndex].Code + "]";
        }
        else
        {
            var box = new TextBox { Width = 160, Text = existing?.To ?? s.Value, HorizontalAlignment = HorizontalAlignment.Left };
            System.Windows.Automation.AutomationProperties.SetName(box, "New value");
            row.Orientation = Orientation.Vertical;
            row.Children.Add(box);
            row.Children.Add(Text($"0 to {s.MaxNumber:N0}. The BIOS doesn't publish the valid range, so check the help text.", Brushes2.Muted, 11.5, new Thickness(0, 6, 0, 0)));
            read = () => box.Text;
        }
        sp.Children.Add(row);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-8, 10, 0, 0) };
        buttons.Children.Add(Layout.Button(existing != null ? "Update change" : "Add to changes", "Secondary", (_, _) =>
        {
            try
            {
                var change = BiosChange.For(s, read(), "Manual");
                _pending.RemoveAll(c => c.Key == s.Key);
                if (change != null) _pending.Add(change);
                RenderTabs();
                refreshList();
            }
            catch (ArgumentException ex) { Dialog.Show(_main, "Can't use that value", ex.Message, DialogKind.Warning); }
        }));
        if (existing != null)
            buttons.Children.Add(Layout.Button("Remove change", "Ghost", (_, _) => { _pending.RemoveAll(c => c.Key == s.Key); RenderTabs(); refreshList(); }));
        sp.Children.Add(buttons);
        if (existing != null) sp.Children.Add(RiskLine(existing));
        return Layout.Panel(sp);
    }

    // ---------- Review & apply ----------

    private UIElement ReviewTab()
    {
        if (_pending.Count == 0)
            return Text("No changes yet. Pick a preset, change settings one by one, or restore a backup; everything you choose is listed here before anything is written.", Brushes2.Muted);
        var root = new StackPanel();
        var included = _pending.Where(c => c.Include).ToList();
        var high = included.Count(c => c.Risk == BiosRisk.High);
        var caution = included.Count(c => c.Risk == BiosRisk.Caution);
        root.Children.Add(Text($"{included.Count} of {_pending.Count} change(s) selected" + (high > 0 ? $"  ·  {high} high risk" : "") + (caution > 0 ? $"  ·  {caution} to check" : ""),
            high > 0 ? Brushes2.Warn : Brushes2.Get("Text.Strong"), margin: new Thickness(0, 0, 0, 8)));

        var rows = new StackPanel();
        foreach (var c in _pending.OrderByDescending(c => c.Risk).ThenBy(c => c.Name))
        {
            var g = new Grid { Margin = new Thickness(12, 8, 8, 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var cb = new CheckBox { IsChecked = c.Include, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 8, 0) };
            System.Windows.Automation.AutomationProperties.SetName(cb, "Include " + c.Name);
            cb.Click += (_, _) => { c.Include = cb.IsChecked == true; RenderTab(); };
            g.Children.Add(cb);
            var text = new StackPanel();
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes2.Get("Text.Strong") };
            line.Inlines.Add(c.Name + ":  ");
            line.Inlines.Add(new System.Windows.Documents.Run(c.From) { Foreground = Brushes2.Muted });
            line.Inlines.Add("  →  ");
            line.Inlines.Add(new System.Windows.Documents.Run(c.To) { Foreground = Brushes2.Accent });
            text.Children.Add(line);
            text.Children.Add(RiskLine(c));
            if (!c.Include && c.OptIn)
                text.Children.Add(Text(c.OptInReason ?? BiosPresets.SecurityOptIn, Brushes2.Warn, 11.5));
            text.Children.Add(Text($"{c.Source}  ·  {c.Key}", Brushes2.Muted, 11));
            Grid.SetColumn(text, 1);
            g.Children.Add(text);
            var remove = Layout.Button("Remove", "Ghost", (_, _) => { _pending.Remove(c); RenderTabs(); RenderTab(); });
            remove.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(remove, 2);
            g.Children.Add(remove);
            rows.Children.Add(new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, 1), Child = g });
        }
        root.Children.Add(Layout.Panel(new ScrollViewer { MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = rows }));

        root.Children.Add(Text("Applying reads the settings again, stops if anything here has changed since, saves a backup, writes only the changes above, then reads them back to check each one. "
                               + "The firmware uses them after a restart, and you can confirm that here afterwards.", Brushes2.Muted, 12, new Thickness(0, 8, 0, 0)));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(Layout.Button("Clear all", "Ghost", (_, _) => { _pending.Clear(); RenderTabs(); RenderTab(); }));
        var dry = Layout.Button("Dry run", "Ghost", async (_, _) => await DryRunAsync(included), DryRunTip);
        dry.IsEnabled = CanRun && included.Count > 0 && _current != null;
        buttons.Children.Add(dry);
        buttons.Children.Add(Layout.Button("Save as a list…", "Ghost", (_, _) => SaveList(included), "The changes with instructions for making them yourself in the BIOS setup. Changes nothing."));
        var apply = Layout.Button($"Apply {included.Count} change{(included.Count == 1 ? "" : "s")}…", "Primary", async (_, _) => await ApplyAsync(_pending.Where(c => c.Include).ToList()));
        apply.IsEnabled = CanRun && included.Count > 0 && _current != null;
        if (!CanRun) apply.ToolTip = _tool?.Problem ?? "SCEWIN isn't set up.";
        buttons.Children.Add(apply);
        root.Children.Add(buttons);
        return root;
    }

    private static UIElement RiskLine(BiosChange c)
    {
        if (c.Risk == BiosRisk.Low) return Text("Low risk", Brushes2.Muted, 11.5);
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Margin = new Thickness(0, 2, 0, 2) };
        tb.Inlines.Add(new System.Windows.Documents.Run(c.Risk == BiosRisk.High ? "High risk: " : "Check after restart: ") { Foreground = c.Risk == BiosRisk.High ? Brushes2.Bad : Brushes2.Warn, FontWeight = FontWeights.SemiBold });
        tb.Inlines.Add(new System.Windows.Documents.Run(c.RiskReason ?? "") { Foreground = Brushes2.Get("Text.Soft") });
        return tb;
    }

    private void Merge(IEnumerable<BiosChange> changes)
    {
        foreach (var c in changes)
        {
            _pending.RemoveAll(p => p.Key == c.Key);
            _pending.Add(c);
        }
        RenderTabs();
    }

    private async Task ApplyAsync(List<BiosChange> chosen, Dictionary<string, string>? watch = null, IEnumerable<string>? notes = null)
    {
        if (chosen.Count == 0 || _current == null || _tool == null) return;
        var high = chosen.Count(c => c.Risk == BiosRisk.High);
        var details = chosen.OrderByDescending(c => c.Risk).Select(c => (c.Risk == BiosRisk.High ? "High risk: " : c.Risk == BiosRisk.Caution ? "Check: " : "") + c.Describe()).Concat(notes ?? []).ToList();
        var message = $"SCEWIN will write {chosen.Count} setting(s) to your motherboard's BIOS (NVRAM). "
                      + "Your current settings are backed up first. "
                      + "They take effect after a restart. If the PC doesn't start, clear CMOS as your motherboard manual describes; the BIOS then goes back to its defaults. A backup can only be restored from Windows, so it doesn't help a PC that no longer starts.";
        var ack = high > 0 ? $"I understand these change my BIOS, including {high} high-risk change(s)." : "I understand these change my BIOS settings.";
        if (!Dialog.Confirm(_main, "Write these changes to the BIOS?", message, "Write to BIOS", high > 0 ? DialogKind.Warning : DialogKind.Question, details, acknowledge: ack)) return;

        var job = new BiosApplyJob
        {
            Title = "Apply BIOS changes", ScewinPath = _tool.ExePath, ExpectedHiiCrc32 = _current.HiiCrc32, ExpectedSettings = _current.Settings.Count, Changes = chosen, Watch = watch ?? [],
            Source = string.Join(", ", chosen.Select(c => c.Source).Distinct()),
        };
        var result = await RunJobAsync(job, "Backing up, writing and reading back with SCEWIN. This can take a minute…");
        if (result == null) return;
        var record = result.Data != null ? BiosStore.Run(result.Data) : null;
        if (record != null)
        {
            _pending.RemoveAll(p => record.Changes.Any(r => r.Change.Key == p.Key && r.Status == BiosChangeStatus.Written));
            ShowRecord(record);
        }
        else if (result.Error != null) Dialog.Show(_main, "Nothing was written", result.Error, DialogKind.Error);
        _tab = "activity";
        RefreshAll();
    }

    private const string DryRunTip = "Reads the BIOS settings again, builds the file that would be written and checks it. Writes nothing.";

    private async Task DryRunAsync(List<BiosChange> chosen, Dictionary<string, string>? watch = null)
    {
        if (chosen.Count == 0 || _current == null || _tool == null) return;
        var result = await RunJobAsync(new BiosApplyJob
        {
            Title = "Check BIOS changes", ScewinPath = _tool.ExePath, ExpectedHiiCrc32 = _current.HiiCrc32, ExpectedSettings = _current.Settings.Count, Changes = chosen, Watch = watch ?? [], DryRun = true, Source = "Dry run",
        }, "Dry run: reading the BIOS settings and checking the import file. Nothing is written…");
        if (result == null) return;
        if (result.Error != null) Dialog.Show(_main, "The dry run stopped", result.Error, DialogKind.Warning);
        else Dialog.Show(_main, "Dry run passed", "Nothing was written to the BIOS. Whether the BIOS accepts the values only shows when they are really written.",
            result.Results.All(x => x.Success) ? DialogKind.Success : DialogKind.Warning, result.Results.Select(x => $"{(x.Success ? "" : "Failed: ")}{x.Name}: {x.Message}"));
        RefreshAll();
    }

    /// <summary>Takes back one apply, and nothing that was changed since.</summary>
    private async Task UndoAsync(BiosApplyRecord run)
    {
        if (_current == null) { Dialog.Show(_main, "Scan first", "Amethyst compares the BIOS settings with what was there before. Press Scan and optimize, then undo."); return; }
        BiosTransaction.Undo undo;
        try { undo = BiosTransaction.PlanUndo(run, _current); }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or IOException or ArgumentException) { Dialog.Show(_main, "This can't be undone here", ex.Message, DialogKind.Warning); return; }
        if (undo.Changes.Count == 0) { Dialog.Show(_main, "Nothing to undo", "None of these settings still has the value this apply gave it.", details: undo.LeftAlone); return; }
        await ApplyAsync(undo.Changes, notes: undo.LeftAlone.Select(l => "Left alone: " + l));
    }

    private void ShowRecord(BiosApplyRecord r)
    {
        var lines = new List<string>();
        if (r.Error != null) lines.Add("Failed: " + r.Error);
        lines.AddRange(r.Changes.Select(c => $"{StatusWord(c.Status)}: {c.Change.Describe()}{(c.Detail.Length > 0 ? " (" + c.Detail + ")" : "")}"));
        lines.AddRange(r.SideEffects.Select(e => "Also changed, though nobody asked for it: " + e));
        lines.AddRange(r.Problems.Select(p => "SCEWIN: " + p));
        if (r.ScewinSaidNotModified && r.Count(BiosChangeStatus.Written) == 0) lines.Add("SCEWIN: System configuration not modified.");
        if (r.BackupId != null) lines.Add("A backup of the settings from before is under Backups.");
        var message = r.ConfirmedAt != null
            ? "These settings were read again after a restart."
            : r.Count(BiosChangeStatus.Written) > 0
                ? "\"Written\" means SCEWIN's read-back shows the new value stored in NVRAM. The firmware only uses it after a restart: restart Windows, then press Confirm now on this page."
                : "Nothing new is stored in NVRAM. SCEWIN's messages below say why.";
        var ok = r.Error == null && r.Changes.All(c => c.Status is BiosChangeStatus.Written or BiosChangeStatus.Confirmed);
        Dialog.Show(_main, r.Headline, message, ok ? DialogKind.Success : r.Count(BiosChangeStatus.Written) + r.Count(BiosChangeStatus.Confirmed) > 0 ? DialogKind.Warning : DialogKind.Error, lines);
    }

    private static string StatusWord(BiosChangeStatus s) => s switch
    {
        BiosChangeStatus.Written => "Written",
        BiosChangeStatus.NotWritten => "Failed: not written",
        BiosChangeStatus.Missing => "Failed: not found",
        BiosChangeStatus.Confirmed => "Kept after restart",
        BiosChangeStatus.Reverted => "Failed: reverted after restart",
        _ => "Not attempted",
    };

    // ---------- Backups ----------

    private UIElement BackupsTab()
    {
        var root = new StackPanel();
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-8, 0, 0, 10) };
        var create = Layout.Button("Create backup", "Secondary", async (_, _) =>
        {
            var note = Dialog.Prompt(_main, "Create backup", "Reads the BIOS settings now and saves them. Add a note so you can tell backups apart.", "Manual backup", "Back up");
            if (note != null) await ReadAsync(backup: true, note: note);
        });
        create.IsEnabled = CanRun;
        bar.Children.Add(create);
        bar.Children.Add(Layout.Button("Import backup…", "Ghost", (_, _) => PickImport("SCEWIN scripts (*.txt)|*.txt")));
        bar.Children.Add(Layout.Button("Open folder", "Ghost", (_, _) => Native.OpenFolder(BiosStore.BackupsDir)));
        root.Children.Add(bar);

        var backups = BiosStore.Backups();
        if (backups.Count == 0)
        {
            root.Children.Add(Text("No backups yet. One is made automatically before every apply, and you can make one any time. Backups are kept in Amethyst's data folder, so updates never remove them.", Brushes2.Muted));
            return root;
        }
        var rows = new StackPanel();
        foreach (var b in backups)
        {
            var g = new Grid { Margin = new Thickness(14, 9, 8, 9) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel();
            text.Children.Add(Text($"{b.Created:g}  ·  {b.Note}", Brushes2.Get("Text.Strong")));
            var sameLayout = _current?.HiiCrc32 != null && string.Equals(_current.HiiCrc32, b.HiiCrc32, StringComparison.OrdinalIgnoreCase);
            var meta = new TextBlock { FontSize = 11.5, Foreground = Brushes2.Muted, TextWrapping = TextWrapping.Wrap,
                Text = $"{(b.Kind == "auto" ? "Automatic" : b.Kind == "imported" ? "Imported" : "Manual")}  ·  {(b.Board.Length > 0 ? $"{b.Board}, BIOS {b.BiosVersion}  ·  " : "")}{b.Count:N0} settings  ·  layout {b.HiiCrc32}" };
            if (_current != null && !sameLayout) meta.Inlines.Add(new System.Windows.Documents.Run("  ·  different BIOS layout") { Foreground = Brushes2.Warn });
            text.Children.Add(meta);
            g.Children.Add(text);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var restore = Layout.Button("Review restore", "Ghost", (_, _) => ReviewRestore(b));
            restore.IsEnabled = _current != null;
            btns.Children.Add(restore);
            btns.Children.Add(Layout.Button("Export…", "Ghost", (_, _) => ExportScript(BiosStore.BackupPath(b.Id), "nvram-backup-" + b.Created.ToString("yyyyMMdd-HHmm"))));
            btns.Children.Add(Layout.Button("Delete", "Danger", (_, _) =>
            {
                if (!Dialog.Confirm(_main, "Delete this backup?", $"{b.Created:g} · {b.Note}. It's removed from Amethyst's data folder and can't be recovered.", "Delete", DialogKind.Warning)) return;
                BiosStore.DeleteBackup(b.Id);
                RenderTab();
            }));
            Grid.SetColumn(btns, 1);
            g.Children.Add(btns);
            rows.Children.Add(new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, 1), Child = g });
        }
        root.Children.Add(Layout.Panel(rows));
        return root;
    }

    private void ReviewRestore(BiosSnapshotInfo b)
    {
        if (_current == null) return;
        NvramScript target;
        try { BiosStore.CheckBackup(b.Id); target = NvramScript.Load(BiosStore.BackupPath(b.Id)); }
        catch (Exception ex) { Dialog.Show(_main, "Backup can't be read", ex.Message, DialogKind.Error); return; }
        var diff = BiosDiff.Between(_current, target, $"Backup {b.Created:g}");
        if (diff.Changes.Count == 0)
        {
            Dialog.Show(_main, "Nothing to restore", diff.SameLayout ? "Your current settings already match this backup." : $"No settings could be matched safely ({diff.Unmatched} unmatched), so nothing would change.");
            return;
        }
        if (!diff.SameLayout && !Dialog.Confirm(_main, "Backup from a different BIOS layout",
                $"This backup's layout ({b.HiiCrc32}) differs from your BIOS ({_current.HiiCrc32}), usually because of a BIOS update. {diff.Changes.Count} setting(s) were matched by name and value; "
                + $"{diff.Unmatched} couldn't be matched and are left alone. Review the matched changes?", "Review changes", DialogKind.Warning)) return;
        Merge(diff.Changes);
        Go("review");
    }

    // ---------- Activity ----------

    private UIElement ActivityTab()
    {
        var root = new StackPanel();
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-8, 0, 0, 10) };
        bar.Children.Add(Layout.Button("Open logs folder", "Ghost", (_, _) => Native.OpenFolder(BiosStore.LogsDir), "SCEWIN's full output for every read and write"));
        root.Children.Add(bar);
        var runs = BiosStore.Runs().Take(20).ToList();
        if (runs.Count == 0)
        {
            root.Children.Add(Text("Nothing applied yet. Each apply is listed here with what was written, what SCEWIN reported, and whether the firmware kept it after a restart.", Brushes2.Muted));
            return root;
        }
        var rows = new StackPanel();
        foreach (var r in runs)
        {
            var g = new Grid { Margin = new Thickness(14, 9, 8, 9) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel();
            var good = r.Error == null && r.Changes.All(c => c.Status is BiosChangeStatus.Written or BiosChangeStatus.Confirmed);
            text.Children.Add(Text($"{r.Started:g}  ·  {r.Headline}", good ? Brushes2.Get("Text.Strong") : Brushes2.Warn));
            text.Children.Add(Text(r.Source + (r.Problems.Count > 0 ? $"  ·  {r.Problems.Count} SCEWIN warning(s)" : ""), Brushes2.Muted, 11.5));
            g.Children.Add(text);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            btns.Children.Add(Layout.Button("Details", "Ghost", (_, _) => ShowRecord(r)));
            if (r.BackupId != null && (r.Error != null || r.Changes.Any(c => c.Status is BiosChangeStatus.Written or BiosChangeStatus.Confirmed)))
            {
                var undo = Layout.Button("Undo…", "Ghost", async (_, _) => await UndoAsync(r), "Puts back the values from before this apply. Shows them first.");
                undo.IsEnabled = CanRun;
                btns.Children.Add(undo);
            }
            btns.Children.Add(Layout.Button("Report…", "Ghost", (_, _) => SaveReport(r), "Board, BIOS version and results, to send in with a profile. No names or serial numbers."));
            if (r.ImportLog != null && File.Exists(r.ImportLog)) btns.Children.Add(Layout.Button("Log", "Ghost", (_, _) => Native.Open(r.ImportLog)));
            if (r.AwaitingRestart || r.ConfirmedAt != null)
            {
                var confirm = Layout.Button(r.ConfirmedAt != null ? "Check again" : "Confirm now", "Secondary", async (_, _) => await ConfirmAsync(r.Id));
                confirm.IsEnabled = CanRun && r.RestartedSince;
                if (!r.RestartedSince) confirm.ToolTip = "Restart Windows first: the firmware only uses new settings when the PC starts.";
                btns.Children.Add(confirm);
            }
            Grid.SetColumn(btns, 1);
            g.Children.Add(btns);
            rows.Children.Add(new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, 1), Child = g });
        }
        root.Children.Add(Layout.Panel(rows));
        return root;
    }

    // ---------- Running SCEWIN ----------

    private async Task<JobResult?> RunJobAsync(OperationJob job, string busy)
    {
        _busyText.Text = busy;
        _busy.Visibility = Visibility.Visible;
        _read.IsEnabled = false;
        IsHitTestVisible = false;
        try
        {
            return await Jobs.RunAsync(_main, job, needsAdmin: true, wantsRestorePoint: false);
        }
        finally
        {
            _busy.Visibility = Visibility.Collapsed;
            IsHitTestVisible = true;
            _read.IsEnabled = CanRun;
        }
    }

    /// <summary>The one button: read, recognise, compare, and show the safe changes ticked.</summary>
    private async Task ScanAsync()
    {
        _tab = "check";
        await ReadAsync();
    }

    private async Task ReadAsync(bool backup = false, string note = "")
    {
        if (!CanRun || _tool == null) return;
        var result = await RunJobAsync(new BiosReadJob { Title = backup ? "Back up BIOS settings" : "Read BIOS settings", ScewinPath = _tool.ExePath, SaveBackup = backup, BackupNote = note },
            backup ? "Reading and backing up the BIOS settings with SCEWIN…" : "Reading the BIOS settings with SCEWIN…");
        if (result?.Error != null) Dialog.Show(_main, "Couldn't read the BIOS settings", result.Error, DialogKind.Error);
        else if (result != null) _checked = null;
        RefreshAll();
        // Changes staged against an older read are rebuilt so "From" is right; ones that no longer apply are dropped.
        if (_current != null && _pending.Count > 0)
        {
            var rebuilt = _pending.Select(c => _current.Find(c.Key) is { } s && s.Name == c.Name ? TryChange(s, c) : null).OfType<BiosChange>().ToList();
            _pending.Clear();
            _pending.AddRange(rebuilt);
            RenderTabs();
            RenderTab();
        }
    }

    private static BiosChange? TryChange(NvramSetting s, BiosChange old)
    {
        try
        {
            var c = BiosChange.For(s, old.ToCode != null ? "[" + old.ToCode + "]" : old.To, old.Source);
            if (c != null) c.Include = old.Include;
            return c;
        }
        catch (ArgumentException) { return null; }
    }

    private async Task ConfirmAsync(string runId)
    {
        if (!CanRun || _tool == null) return;
        var result = await RunJobAsync(new BiosReadJob { Title = "Confirm BIOS changes", ScewinPath = _tool.ExePath, ConfirmRunId = runId }, "Reading the BIOS settings again to confirm…");
        if (result?.Error != null) Dialog.Show(_main, "Couldn't read the BIOS settings", result.Error, DialogKind.Error);
        else if (BiosStore.Run(runId) is { } r) ShowRecord(r);
        RefreshAll();
    }

    // ---------- Files ----------

    private void Locate()
    {
        var dlg = new OpenFileDialog { Filter = "SCEWIN (SCEWIN_64.exe)|SCEWIN_64.exe|Programs (*.exe)|*.exe", Title = "Locate SCEWIN_64.exe" };
        if (dlg.ShowDialog(_main) != true) return;
        var tool = Scewin.Inspect(dlg.FileName);
        if (!tool.SignatureValid)
        {
            Dialog.Show(_main, "Not used", $"{tool.Problem} Signer: {tool.Signer ?? "none"}.", DialogKind.Error);
            return;
        }
        AppSettings.Current.ScewinPath = dlg.FileName;
        AppSettings.Current.Save();
        if (tool.Problem != null) Dialog.Show(_main, "Almost there", tool.Problem, DialogKind.Warning);
        RefreshAll();
    }

    private void PickImport(string filter)
    {
        var dlg = new OpenFileDialog { Filter = filter + "|All files (*.*)|*.*", Multiselect = true };
        if (dlg.ShowDialog(_main) == true) ImportFiles(dlg.FileNames);
    }

    /// <summary>
    /// .json is a preset. .txt is either a SCEWIN script (kept as an imported backup, then optionally compared with the
    /// current settings) or a "Setting | Value" preset. Importing never writes anything to the BIOS.
    /// </summary>
    public void ImportFiles(IEnumerable<string> files)
    {
        static bool Mine(string f) => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);
        var list = files.ToList();
        var messages = list.Where(f => !Mine(f)).Select(f => $"Skipped: {Path.GetFileName(f)}. This page imports SCEWIN scripts (.txt) and presets (.json, .txt).").ToList();
        BiosSnapshotInfo? review = null;
        foreach (var f in list.Where(Mine))
        {
            try
            {
                if (f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) && IsScript(f))
                {
                    var info = BiosStore.ImportBackup(f);
                    messages.Add($"{Path.GetFileName(f)}: saved under Backups ({info.Count:N0} settings).");
                    // Remember the choice and keep going, so the other dropped files are still imported and listed.
                    if (review == null && _current != null && Dialog.Confirm(_main, "Compare with your BIOS?", $"{Path.GetFileName(f)} is a SCEWIN settings file. Review how it differs from your current settings? Nothing is written until you apply.", "Review differences"))
                        review = info;
                }
                else if (f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && BiosProfiles.LooksLikeProfile(f))
                {
                    var profile = BiosProfileStore.Import(f);
                    _profiles = BiosProfiles.Load();
                    messages.Add($"{Path.GetFileName(f)}: imported the community profile \"{profile.Title}\" ({profile.Settings.Count} settings). {(_board != null && BiosProfiles.Fit(profile, _board) != null ? "It is for this board. Amethyst hasn't checked it, so nothing in it is ticked." : "It isn't for this board.")}");
                    _tab = "profiles";
                }
                else
                {
                    var preset = BiosPresets.Import(f);
                    _presetId = preset.Id;
                    _presetCategory = "All categories";
                    messages.Add($"{Path.GetFileName(f)}: imported as the preset \"{preset.Title}\" ({preset.Settings.Count} settings).");
                    _tab = "presets";
                }
            }
            catch (Exception ex) { messages.Add($"Failed: {Path.GetFileName(f)}. {ex.Message}"); }
        }
        RenderTabs();
        RenderTab();
        // With a review chosen and nothing else to report, go straight to it, as before.
        if (messages.Count > 0 && !(review != null && messages.Count == 1))
            Dialog.Show(_main, "Import", "Nothing has been written to the BIOS.", messages.Any(m => m.StartsWith("Failed", StringComparison.Ordinal) || m.StartsWith("Skipped", StringComparison.Ordinal)) ? DialogKind.Warning : DialogKind.Success, messages);
        if (review != null) ReviewRestore(review);
    }

    private static bool IsScript(string path)
    {
        try { NvramScript.Load(path); return true; }
        catch (InvalidDataException) { return false; }
    }

    private void ExportScript(string source, string name)
    {
        if (!File.Exists(source)) return;
        var dlg = new SaveFileDialog { Filter = "SCEWIN script (*.txt)|*.txt", FileName = Safe(name) + ".txt" };
        if (dlg.ShowDialog(_main) == true) File.Copy(source, dlg.FileName, overwrite: true);
    }

    // ---------- Small helpers ----------

    private UIElement NeedRead(string text)
    {
        var sp = new StackPanel();
        sp.Children.Add(Text(text, Brushes2.Muted));
        if (CanRun)
        {
            var b = Layout.Button("Read BIOS settings", "Secondary", async (_, _) => await ReadAsync());
            b.HorizontalAlignment = HorizontalAlignment.Left;
            b.Margin = new Thickness(0, 10, 0, 0);
            sp.Children.Add(b);
        }
        return sp;
    }

    private TextBlock Eyebrow(string text) => new() { Text = text, Style = (Style)FindResource("Eyebrow"), Margin = new Thickness(0, 14, 0, 6) };

    private static TextBlock Text(string text, Brush brush, double size = 13, Thickness? margin = null) =>
        new() { Text = text, Foreground = brush, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = margin ?? new Thickness(0) };

    private static string Safe(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}
