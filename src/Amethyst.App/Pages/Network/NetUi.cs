using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Network;

namespace Amethyst.App.Pages.Network;

/// <summary>Shared pieces of the Network Optimization pages: the cached snapshot, the apply flow, and setting rows.</summary>
internal static class NetUi
{
    private static NetworkSnapshot? _snapshot;
    private static DateTime _readAt;
    private static Task<NetworkSnapshot>? _reading;

    /// <summary>
    /// The network configuration, read once and shared by the pages for a short while (reading takes a couple of
    /// seconds). Nothing is read in the background: only when a page opens or asks to refresh.
    /// </summary>
    public static async Task<NetworkSnapshot> SnapshotAsync(bool refresh = false)
    {
        if (!refresh && _snapshot != null && DateTime.Now - _readAt < TimeSpan.FromSeconds(45)) return _snapshot;
        _reading ??= WindowsNetworkSystem.Instance.ReadAsync(CancellationToken.None);
        try
        {
            var s = await _reading;
            _snapshot = s;
            _readAt = DateTime.Now;
            return s;
        }
        finally { _reading = null; }
    }

    public static void Invalidate() => _snapshot = null;

    private static Style S(string key) => (Style)Application.Current.Resources[key];

    public static UIElement Loading(string text = "Reading network settings…") => Layout.Empty(text, "\uE895");

    public static UIElement Error(string what, Exception ex) =>
        Layout.Notice($"{what}: {ex.Message}", Tone.Bad);

    /// <summary>A change that deserves an explicit acknowledgement: it can cut the connection or slow it down.</summary>
    public static string? RiskWarning(NetChange c, NetworkSnapshot s)
    {
        var t = c.Target;
        switch (t.Kind)
        {
            case NetSettingKind.AdapterProperty:
            {
                var p = s.Find(t.AdapterGuid)?.Property(t.Key);
                var info = p == null ? null : NetKnowledge.ForProperty(p);
                if (p == null || info == null) return null;
                if (info.Id is "interruptModeration" or "checksum" or "lso" or "rss" && c.To == "0") return info.Warning ?? $"Turning {info.Title} off moves work to the CPU.";
                if (info.Id == "speedDuplex" && NetKnowledge.IsForcedSpeed(p, c.To)) return info.Warning;
                if (info.Id is "jumbo" or "vlanId" or "wirelessMode") return info.Warning;
                return null;
            }
            case NetSettingKind.Ipv6Binding when c.To == "Disabled": return NetKnowledge.Ipv6.Warning;
            case NetSettingKind.TcpGlobal when t.Key == "autotuning" && c.To != "Normal": return NetKnowledge.AutoTuning.Warning;
            case NetSettingKind.TcpGlobal when t.Key == "congestion" && c.To == "BBR2": return "BBR2 is newer on Windows and has had compatibility problems with some apps (including local connections). Undo it if anything misbehaves.";
            case NetSettingKind.ConnectionProfile when c.To == "Private": return "Private makes this PC discoverable and enables file sharing on this network. Only use it on a network you trust.";
            default: return null;
        }
    }

    /// <summary>
    /// Confirms, runs the changes in the elevated worker (which re-checks everything against the real system),
    /// records history and shows what Windows actually kept. Returns true when the job ran.
    /// </summary>
    public static async Task<bool> ApplyAsync(MainWindow main, string title, IReadOnlyList<NetChange> changes, NetworkSnapshot s,
        NetRunKind kind = NetRunKind.Change, Action<string?>? status = null, string? intro = null)
    {
        if (changes.Count == 0)
        {
            Dialog.Show(main, title, "Nothing to change: every setting already has that value.", DialogKind.Info);
            return false;
        }
        var warnings = changes.Select(c => RiskWarning(c, s)).Where(w => w != null).Distinct().ToList();
        var disruptive = changes.Any(c => c.Disruptive);
        var message = (intro ?? "") + (intro == null ? "" : "\n\n") +
                      "Amethyst records each original value first, so every change can be undone on Network > Reset and Recovery.";
        if (disruptive)
            message += "\n\nThe adapter restarts or reconnects to apply some of these: the connection drops for a few seconds, and downloads, calls or online games in progress will disconnect.";
        var details = changes.Select(c => c.Summary).Concat(warnings.Select(w => "Warning: " + w)).ToList();
        if (!Dialog.Confirm(main, title, message, changes.Count == 1 ? "Apply change" : $"Apply {changes.Count} changes",
                warnings.Count > 0 || disruptive ? DialogKind.Warning : DialogKind.Question, details,
                acknowledge: warnings.Count > 0 ? "I've read the warnings and want to apply these changes." : null))
            return false;

        var job = new NetworkApplyJob { Title = title, Kind = kind, Changes = changes.ToList() };
        var progress = status == null ? null : new Progress<JobProgress>(p => status(p.Step));
        status?.Invoke("Applying…");
        JobResult? result;
        try { result = await Jobs.RunAsync(main, job, needsAdmin: true, wantsRestorePoint: false, progress); }
        finally { status?.Invoke(null); Invalidate(); }
        if (result == null) return false;

        var ok = result.Results.Count(r => r.Success);
        var outcome = result.Error != null ? OperationOutcome.Failed
            : result.AllSucceeded ? OperationOutcome.Success
            : ok > 0 ? OperationOutcome.Partial : OperationOutcome.Failed;
        OperationHistory.Add("Network", title, outcome, result.Error ?? $"{ok} of {result.Results.Count} settings in place" + (result.Data != null ? $" (run {result.Data})" : ""));
        Jobs.ShowResults(main, title, result, "To undo, open Network > Reset and Recovery.");
        return true;
    }

    /// <summary>Runs a recovery command, elevated, after the caller has confirmed it.</summary>
    public static async Task<JobResult?> CommandAsync(MainWindow main, string title, string command, string? adapterGuid = null, bool needsAdmin = true)
    {
        var job = new NetworkCommandJob { Title = title, Command = command, AdapterGuid = adapterGuid };
        var result = await Jobs.RunAsync(main, job, needsAdmin, wantsRestorePoint: false);
        Invalidate();
        if (result == null) return null;
        OperationHistory.Add("Network", title, result.AllSucceeded ? OperationOutcome.Success : OperationOutcome.Failed, result.Error ?? result.Results.FirstOrDefault()?.Message);
        return result;
    }

    // ---------- pieces ----------

    public static Border EvidencePill(Evidence e) => Layout.Pill(NetKnowledge.EvidenceLabel(e), e switch
    {
        Evidence.Measurable => Tone.Ok,
        Evidence.Situational => Tone.Accent,
        Evidence.Minimal => Tone.Warn,
        _ => Tone.Neutral,
    }, e switch
    {
        Evidence.Measurable => "The effect shows up in measurements (throughput, CPU, latency or drop counters).",
        Evidence.Situational => "Helps on some hardware or networks and does nothing on others.",
        Evidence.Minimal => "Real, but usually smaller than normal internet variation.",
        _ => "Only affects sleep, wake or power use, not speed or latency.",
    });

    /// <summary>The "what it changes / helps / downsides / hardware" block for a setting.</summary>
    public static StackPanel Explanation(SettingInfo info)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 6, 0, 2) };
        void Line(string label, string text)
        {
            var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 2, 0, 2), Foreground = Brushes2.Get("Text.Soft") };
            tb.Inlines.Add(new System.Windows.Documents.Run(label + "  ") { Foreground = Brushes2.Muted });
            tb.Inlines.Add(new System.Windows.Documents.Run(text));
            sp.Children.Add(tb);
        }
        Line("Changes", info.What);
        Line("Helps", info.Helps);
        Line("Downsides", info.Downsides);
        Line("Needs", info.Hardware);
        Line("Benefit", NetKnowledge.EvidenceLabel(info.Evidence) + info.Evidence switch
        {
            Evidence.Measurable => ": measure before and after on the Latency or Diagnostics page.",
            Evidence.Situational => ": depends on your hardware and network.",
            Evidence.Minimal => ": usually below what a game or speed test can show.",
            _ => ".",
        });
        if (info.Warning != null) sp.Children.Add(new TextBlock { Text = info.Warning, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Brushes2.Warn, Margin = new Thickness(0, 4, 0, 0) });
        return sp;
    }

    public static ToggleButton DetailsToggle(UIElement details, string text = "Details")
    {
        details.Visibility = Visibility.Collapsed;
        var t = new ToggleButton { Style = S("DetailsToggle"), Content = text, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        t.Checked += (_, _) => details.Visibility = Visibility.Visible;
        t.Unchecked += (_, _) => details.Visibility = Visibility.Collapsed;
        return t;
    }

    /// <summary>A key/value grid of facts inside a panel.</summary>
    public static Border Facts(IEnumerable<(string Label, string Value)> rows)
    {
        var list = rows.Where(r => !string.IsNullOrWhiteSpace(r.Value)).ToList();
        var sp = new StackPanel();
        for (var i = 0; i < list.Count; i++) sp.Children.Add(Layout.Row(list[i].Label, list[i].Value, i == list.Count - 1));
        return Layout.Panel(sp);
    }

    public static Tone LevelTone(FindingLevel l) => l switch
    {
        FindingLevel.Ok => Tone.Ok,
        FindingLevel.Warning => Tone.Warn,
        FindingLevel.Problem => Tone.Bad,
        _ => Tone.Accent,
    };

    /// <summary>A list of findings, each with a status pill.</summary>
    public static Border Findings(IEnumerable<DiagnosticFinding> findings)
    {
        var sp = new StackPanel();
        var list = findings.ToList();
        for (var i = 0; i < list.Count; i++)
        {
            var f = list[i];
            var g = new DockPanel { Margin = new Thickness(16, 10, 16, 10) };
            var pill = Layout.Pill(f.Level switch { FindingLevel.Ok => "OK", FindingLevel.Warning => "Check", FindingLevel.Problem => "Problem", _ => "Note" }, LevelTone(f.Level));
            pill.Margin = new Thickness(0, 0, 14, 0);
            pill.VerticalAlignment = VerticalAlignment.Top;
            pill.MinWidth = 64;
            DockPanel.SetDock(pill, Dock.Left);
            g.Children.Add(pill);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = f.Title, Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            if (f.Detail.Length > 0) text.Children.Add(new TextBlock { Text = f.Detail, Style = S("Muted"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            g.Children.Add(text);
            sp.Children.Add(new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, i == list.Count - 1 ? 0 : 1), Child = g });
        }
        return Layout.Panel(sp);
    }

    /// <summary>Chips to pick one adapter. Returns null when there's only one (nothing to pick).</summary>
    public static WrapPanel? AdapterChips(IReadOnlyList<NetAdapterInfo> adapters, string? selectedGuid, Action<NetAdapterInfo> pick)
    {
        if (adapters.Count < 2) return null;
        var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        var group = "netAdapter" + Guid.NewGuid().ToString("N");
        foreach (var a in adapters)
        {
            var rb = new RadioButton
            {
                Style = S("FilterChip"), GroupName = group, IsChecked = a.Guid == selectedGuid,
                Content = $"{a.Name} · {a.KindLabel}{(a.IsUp ? "" : " · " + a.Status.ToLowerInvariant())}", ToolTip = a.Description,
            };
            var adapter = a;
            rb.Checked += (_, _) => pick(adapter);
            wrap.Children.Add(rb);
        }
        return wrap;
    }

    public static string Ms(double? v) => v == null ? "–" : v.Value.ToString(v < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + " ms";
}

/// <summary>
/// Editable rows for a set of settings. Edits are collected as pending changes and applied together (one adapter
/// restart), never as you click. Each row shows the current value, the evidence, an explanation and, when Amethyst
/// changed it before, an Undo for that one setting.
/// </summary>
internal sealed class SettingsEditor
{
    private readonly MainWindow _main;
    private readonly Dictionary<NetTarget, NetChange> _pending = new();
    private readonly List<NetRun> _runs;
    private readonly HashSet<string> _reverted;
    public NetworkSnapshot Snapshot { get; }
    public event Action? Changed;
    public event Action? Reload;

    public SettingsEditor(MainWindow main, NetworkSnapshot snapshot)
    {
        _main = main;
        Snapshot = snapshot;
        _runs = NetworkBackupStore.Runs();
        _reverted = NetworkBackupStore.RevertedEntryIds(_runs);
    }

    public IReadOnlyCollection<NetChange> Pending => _pending.Values;

    public async Task ApplyAsync(string title, Action<string?>? status)
    {
        var list = _pending.Values.ToList();
        if (await NetUi.ApplyAsync(_main, title, list, Snapshot, NetRunKind.Change, status))
        {
            _pending.Clear();
            Reload?.Invoke();
        }
    }

    public void Discard()
    {
        _pending.Clear();
        Reload?.Invoke();
    }

    /// <summary>The latest change Amethyst made to this setting that hasn't been undone yet.</summary>
    private (NetRun Run, NetChangeRecord Entry)? LastChange(NetTarget t)
    {
        foreach (var run in _runs)
            foreach (var e in run.Entries)
                if (e.Target == t && e.Status == NetEntryStatus.Applied && !_reverted.Contains(e.Id) && e.RevertsEntryId == null)
                    return (run, e);
        return null;
    }

    /// <summary>
    /// A row for <paramref name="t"/>. <paramref name="options"/> are (value, label) pairs; when null, the row is a
    /// number box for numeric adapter properties or read-only otherwise. <paramref name="readOnlyNote"/> explains why a
    /// setting can't be changed here.
    /// </summary>
    public UIElement Row(NetTarget t, SettingInfo? info, IReadOnlyList<(string Value, string Label)>? options, string? readOnlyNote = null, AdapterProperty? numeric = null, bool last = false)
    {
        var current = NetValues.Read(Snapshot, t);
        var title = NetValues.Title(Snapshot, t);
        var grid = new Grid { Margin = new Thickness(16, 12, 16, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
        var head = new WrapPanel();
        head.Children.Add(new TextBlock { Text = info?.Title ?? title, Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        if (info != null) head.Children.Add(NetUi.EvidencePill(info.Evidence));
        left.Children.Add(head);
        var sub = info != null && !string.Equals(info.Title, title, StringComparison.OrdinalIgnoreCase) && t.Kind == NetSettingKind.AdapterProperty ? $"Driver name: {title} · " : "";
        left.Children.Add(new TextBlock
        {
            Text = $"{sub}Now: {NetValues.Display(Snapshot, t, current)}" + (t.Kind == NetSettingKind.AdapterProperty && Snapshot.Find(t.AdapterGuid)?.Property(t.Key) is { DefaultValue: { } d } p ? $" · driver default: {p.DisplayFor(d)}" : ""),
            Style = (Style)Application.Current.Resources["Muted"], FontSize = 12, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap,
        });
        if (info != null)
        {
            left.Children.Add(new TextBlock { Text = info.What, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Brushes2.Get("Text.Soft"), Margin = new Thickness(0, 4, 0, 0) });
            var details = NetUi.Explanation(info);
            left.Children.Add(NetUi.DetailsToggle(details, "Evidence and tradeoffs"));
            left.Children.Add(details);
        }
        else if (t.Kind == NetSettingKind.AdapterProperty)
            left.Children.Add(new TextBlock { Text = "A vendor setting Amethyst has no notes for. The choices are the driver's own; change it only if you know what it does.", TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Brushes2.Muted, Margin = new Thickness(0, 4, 0, 0) });
        if (readOnlyNote != null) left.Children.Add(new TextBlock { Text = readOnlyNote, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Brushes2.Warn, Margin = new Thickness(0, 4, 0, 0) });
        grid.Children.Add(left);

        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right };
        if (readOnlyNote == null && current != null)
        {
            if (options != null)
            {
                var combo = new ComboBox { Width = 230 };
                System.Windows.Automation.AutomationProperties.SetName(combo, title);
                foreach (var (value, label) in options)
                    combo.Items.Add(new ComboBoxItem { Content = label + (string.Equals(value, current, StringComparison.OrdinalIgnoreCase) ? "  (current)" : ""), Tag = value });
                var pendingValue = _pending.TryGetValue(t, out var pc) ? pc.To : current;
                combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => string.Equals((string)i.Tag, pendingValue, StringComparison.OrdinalIgnoreCase));
                combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ComboBoxItem i) SetPending(t, (string)i.Tag, current); };
                right.Children.Add(combo);
            }
            else if (numeric is { IsNumeric: true })
            {
                var box = new TextBox { Width = 120, Text = _pending.TryGetValue(t, out var pc) ? pc.To : current, HorizontalAlignment = HorizontalAlignment.Right };
                System.Windows.Automation.AutomationProperties.SetName(box, title);
                var hint = new TextBlock { Text = $"{numeric.Min}–{numeric.Max}" + (numeric.Step is > 1 ? $", steps of {numeric.Step}" : ""), FontSize = 11, Foreground = Brushes2.Muted, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 3, 0, 0) };
                box.TextChanged += (_, _) =>
                {
                    var v = box.Text.Trim();
                    var ok = numeric.Accepts(v);
                    hint.Foreground = ok ? Brushes2.Muted : Brushes2.Bad;
                    if (ok) SetPending(t, v, current);
                    else if (_pending.Remove(t)) Changed?.Invoke();
                };
                right.Children.Add(box);
                right.Children.Add(hint);
            }
        }
        else if (current == null)
            right.Children.Add(Layout.Pill("Not available", Tone.Neutral, "This PC or adapter doesn't report this setting."));

        if (LastChange(t) is { } last1)
        {
            var (run, entry) = last1;
            var undo = new Button { Style = (Style)Application.Current.Resources["Link"], Content = $"Undo (back to {entry.OriginalDisplay})", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0), ToolTip = $"Changed {entry.Time:g} by '{run.Title}'" };
            undo.Click += async (_, _) =>
            {
                var skipped = new List<string>();
                var c = NetworkRollback.ForEntry(run, entry, Snapshot, skipped);
                if (c == null) { Dialog.Show(_main, "Nothing to undo", string.Join("\n", skipped), DialogKind.Info); return; }
                if (await NetUi.ApplyAsync(_main, $"Undo: {entry.Title}", [c], Snapshot, NetRunKind.Rollback)) Reload?.Invoke();
            };
            right.Children.Add(undo);
        }
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Child = grid };
    }

    private void SetPending(NetTarget t, string value, string? current)
    {
        if (string.Equals(value, current, StringComparison.OrdinalIgnoreCase)) _pending.Remove(t);
        else _pending[t] = NetValues.Change(Snapshot, t, value);
        Changed?.Invoke();
    }

    /// <summary>A row for an adapter property, with the choices the driver offers (forced multi-gig speeds excluded).</summary>
    public UIElement PropertyRow(NetAdapterInfo a, AdapterProperty p, bool last = false)
    {
        var t = new NetTarget(NetSettingKind.AdapterProperty, p.Keyword, a.Guid);
        var info = NetKnowledge.ForProperty(p);
        if (info != null && !NetKnowledge.Applies(info, a.Kind) && info.Scope != AdapterScope.Any) info = null;
        if (p.IsEnum)
        {
            var options = new List<(string, string)>();
            for (var i = 0; i < p.ValidValues.Count; i++)
            {
                var v = p.ValidValues[i];
                if (NetKnowledge.IsForcedMultiGig(p, v) && !string.Equals(v, p.Value, StringComparison.OrdinalIgnoreCase)) continue;
                var label = i < p.ValidDisplayValues.Count ? p.ValidDisplayValues[i] : v;
                if (string.Equals(v, p.DefaultValue, StringComparison.OrdinalIgnoreCase)) label += "  (default)";
                options.Add((v, label));
            }
            return Row(t, info, options, last: last);
        }
        if (p.IsNumeric) return Row(t, info, null, numeric: p, last: last);
        return Row(t, info, null, "Free-text value: Amethyst doesn't change it. Use Device Manager > the adapter > Advanced if you need to.", last: last);
    }
}
