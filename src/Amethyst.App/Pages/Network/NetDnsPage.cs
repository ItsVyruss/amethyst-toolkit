using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Network;

namespace Amethyst.App.Pages.Network;

/// <summary>DNS per adapter: current servers, presets or custom IPv4/IPv6 servers, automatic, restore previous, and tests.</summary>
public sealed class NetDnsPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _adapters = new();
    private readonly StackPanel _tools = new();

    public NetDnsPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("DNS",
            "Choose the DNS servers each adapter uses, test name resolution and compare resolver response times.");
        actions.Children.Add(Layout.Button("Refresh", "Secondary", async (_, _) => await LoadAsync(true), "Read the settings again", "\uE72C"));
        body.Children.Add(Layout.Notice("DNS only turns names into addresses. It does not change ping, jitter or download speed once a connection is open. A faster resolver makes the first connection to a site start sooner; that's all.", Tone.Neutral));
        _adapters.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(_adapters);
        body.Children.Add(Layout.Section("Tests"));
        body.Children.Add(_tools);
        Content = root;
        BuildTools();
        Loaded += async (_, _) => await LoadAsync(false);
    }

    private async Task LoadAsync(bool refresh)
    {
        _adapters.Children.Clear();
        _adapters.Children.Add(NetUi.Loading());
        NetworkSnapshot s;
        try { s = await NetUi.SnapshotAsync(refresh); }
        catch (Exception ex) { _adapters.Children.Clear(); _adapters.Children.Add(NetUi.Error("The DNS settings couldn't be read.", ex, () => LoadAsync(true))); return; }
        _adapters.Children.Clear();
        var list = s.Adapters.Where(a => a.IsUp || a.DnsV4Static || a.DnsV6Static).OrderByDescending(a => a.IsUp).ToList();
        if (list.Count == 0) { _adapters.Children.Add(Layout.Empty("No connected adapters.", "\uE839")); return; }
        var runs = NetworkBackupStore.Runs();
        var reverted = NetworkBackupStore.RevertedEntryIds(runs);
        foreach (var a in list) _adapters.Children.Add(AdapterCard(a, s, runs, reverted));
    }

    private UIElement AdapterCard(NetAdapterInfo a, NetworkSnapshot s, List<NetRun> runs, HashSet<string> reverted)
    {
        var target = new NetTarget(NetSettingKind.Dns, "dns", a.Guid);
        var panel = new StackPanel { Margin = new Thickness(16, 14, 16, 16) };
        panel.Children.Add(new TextBlock { Text = $"{a.Label}", Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold });
        string Servers(List<string> l, bool fixedList) => l.Count == 0 ? "none" : string.Join(", ", l) + (fixedList ? " (set manually)" : " (automatic)");
        panel.Children.Add(new TextBlock { Text = $"IPv4: {Servers(a.DnsV4, a.DnsV4Static)}", Foreground = Brushes2.Get("Text.Soft"), Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = a.Ipv6Enabled == false ? "IPv6: turned off on this adapter" : $"IPv6: {Servers(a.DnsV6, a.DnsV6Static)}", Foreground = Brushes2.Get("Text.Soft"), TextWrapping = TextWrapping.Wrap });
        if (DnsPresets.Match(a.DnsV4.Concat(a.DnsV6)) is { } match && (a.DnsV4Static || a.DnsV6Static))
            panel.Children.Add(Layout.Muted($"These are {match.Name}'s servers.", 12));

        // Choice
        var combo = new ComboBox { Width = 260, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(combo, "DNS servers for " + a.Name);
        combo.Items.Add(new ComboBoxItem { Content = "Automatic (from the router / DHCP)", Tag = "auto" });
        foreach (var p in DnsPresets.All) combo.Items.Add(new ComboBoxItem { Content = p.Name, Tag = p.Id, ToolTip = p.Note });
        combo.Items.Add(new ComboBoxItem { Content = "Custom…", Tag = "custom" });
        combo.SelectedIndex = 0;
        var v4 = new TextBox { Width = 420, HorizontalAlignment = HorizontalAlignment.Left };
        var v6 = new TextBox { Width = 420, HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = a.Ipv6Enabled != false };
        System.Windows.Automation.AutomationProperties.SetName(v4, "IPv4 DNS servers");
        System.Windows.Automation.AutomationProperties.SetName(v6, "IPv6 DNS servers");
        var custom = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
        custom.Children.Add(Layout.Muted("IPv4 servers (comma separated)", 12));
        custom.Children.Add(v4);
        custom.Children.Add(Layout.Muted("IPv6 servers (optional; empty keeps IPv6 automatic)", 12));
        custom.Children.Add(v6);
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Brushes2.Muted, Margin = new Thickness(0, 6, 0, 0), Text = "Use the servers the router or ISP hands out (usually the router itself)." };
        var includeV6 = new CheckBox { Content = "Also set IPv6 servers", IsChecked = a.Ipv6Enabled == true, IsEnabled = a.Ipv6Enabled == true, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        combo.SelectionChanged += (_, _) =>
        {
            var id = (string)((ComboBoxItem)combo.SelectedItem).Tag;
            custom.Visibility = id == "custom" ? Visibility.Visible : Visibility.Collapsed;
            includeV6.Visibility = DnsPresets.Find(id) != null ? Visibility.Visible : Visibility.Collapsed;
            note.Text = DnsPresets.Find(id) is { } p ? $"{p.Note}  IPv4 {string.Join(", ", p.V4)} · IPv6 {string.Join(", ", p.V6)}"
                : id == "auto" ? "Use the servers the router or ISP hands out (usually the router itself)." : "";
        };
        panel.Children.Add(combo);
        panel.Children.Add(includeV6);
        panel.Children.Add(custom);
        panel.Children.Add(note);

        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var apply = Layout.Button("Use these servers", "Primary", async (_, _) =>
        {
            var id = (string)((ComboBoxItem)combo.SelectedItem).Tag;
            DnsConfig config;
            if (id == "auto") config = DnsConfig.Automatic;
            else if (DnsPresets.Find(id) is { } p) config = new DnsConfig(false, p.V4, includeV6.IsChecked != true, includeV6.IsChecked == true ? p.V6 : []);
            else
            {
                var l4 = DnsConfig.ParseList(v4.Text, AddressFamily.InterNetwork, out var e4);
                var l6 = DnsConfig.ParseList(v6.Text, AddressFamily.InterNetworkV6, out var e6);
                if (e4.Count + e6.Count > 0) { Dialog.Show(_main, "Check the addresses", "", DialogKind.Warning, e4.Concat(e6)); return; }
                if (l4.Count == 0 && l6.Count == 0) { Dialog.Show(_main, "No servers entered", "Enter at least one server, or choose Automatic.", DialogKind.Warning); return; }
                config = new DnsConfig(l4.Count == 0, l4, l6.Count == 0, l6);
            }
            await Change(a, s, target, config);
        }, "Set these DNS servers on this adapter (administrator)");
        apply.Margin = new Thickness(0, 0, 8, 0);
        buttons.Children.Add(apply);

        // Restore the configuration in place before Amethyst's last DNS change on this adapter.
        var last = runs.SelectMany(r => r.Entries.Select(e => (Run: r, Entry: e)))
            .FirstOrDefault(x => x.Entry.Target == target && x.Entry.Status == NetEntryStatus.Applied && !reverted.Contains(x.Entry.Id) && x.Entry.RevertsEntryId == null);
        if (last.Entry != null)
        {
            var restore = Layout.Button("Restore previous", "Secondary", async (_, _) =>
            {
                var skipped = new List<string>();
                var c = NetworkRollback.ForEntry(last.Run, last.Entry, s, skipped);
                if (c == null) { Dialog.Show(_main, "Nothing to restore", string.Join("\n", skipped), DialogKind.Info); return; }
                if (await NetUi.ApplyAsync(_main, $"Restore DNS on {a.Name}", [c], s, NetRunKind.Rollback)) await LoadAsync(true);
            }, $"Back to {last.Entry.OriginalDisplay} (before the change on {last.Entry.Time:g})");
            restore.Margin = new Thickness(0, 0, 8, 0);
            buttons.Children.Add(restore);
        }
        panel.Children.Add(buttons);
        return new Border { Style = (Style)FindResource("Panel"), Margin = new Thickness(0, 12, 0, 0), Child = panel };
    }

    private async Task Change(NetAdapterInfo a, NetworkSnapshot s, NetTarget target, DnsConfig config)
    {
        var change = NetValues.Change(s, target, config.Format());
        if (NetValues.Validate(change, s) is { } problem) { Dialog.Show(_main, "Can't use these servers", problem, DialogKind.Warning); return; }
        if (await NetUi.ApplyAsync(_main, $"DNS on {a.Name}", [change], s, intro: "The DNS cache is cleared afterwards. Changing DNS doesn't affect ping or speed."))
            await LoadAsync(true);
    }

    private static UIElement CacheView(List<DnsCacheEntry> entries)
    {
        if (entries.Count == 0) return Layout.Empty("The DNS cache is empty.", "\uE774");
        var sp = new StackPanel();
        var list = new StackPanel();
        var count = Layout.Muted("", 12);
        const int most = 200;
        void Fill(string filter)
        {
            list.Children.Clear();
            var shown = entries.Where(e => $"{e.Name} {e.Data} {e.Type}".Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
            count.Text = shown.Count > most ? $"First {most} of {shown.Count} entries" : $"{shown.Count} entries";
            foreach (var e in shown.Take(most))
            {
                var g = new Grid { Margin = new Thickness(16, 6, 16, 6) };
                foreach (var w in new[] { new GridLength(3, GridUnitType.Star), new GridLength(70), new GridLength(3, GridUnitType.Star), new GridLength(90) }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
                string[] cells = [e.Name, e.Type, e.Found ? e.Data : "No such name", e.SecondsLeft >= 3600 ? $"{e.SecondsLeft / 3600} h left" : e.SecondsLeft >= 60 ? $"{e.SecondsLeft / 60} min left" : $"{e.SecondsLeft} s left"];
                for (var c = 0; c < 4; c++)
                {
                    var t = new TextBlock { Text = cells[c], FontSize = 12.5, Foreground = c == 0 ? Brushes2.Get("Text") : Brushes2.Muted, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 12, 0), ToolTip = cells[c] };
                    Grid.SetColumn(t, c); g.Children.Add(t);
                }
                list.Children.Add(Layout.Line(g));
            }
        }
        var search = Layout.SearchBox("Filter names", out var box, 230);
        box.TextChanged += (_, _) => Fill(box.Text.Trim());
        sp.Children.Add(Layout.Section("DNS cache", search, 12));
        sp.Children.Add(Layout.Panel(list));
        count.Margin = new Thickness(0, 8, 0, 0);
        sp.Children.Add(count);
        Fill("");
        return sp;
    }

    private void BuildTools()
    {
        var output = new StackPanel();
        var row = new WrapPanel();
        void Add(string text, string tip, Func<Task> run)
        {
            Button? b = null;
            b = Layout.Button(text, "Secondary", async (_, _) =>
            {
                b!.IsEnabled = false;
                try { await run(); }
                catch (Exception ex) { output.Children.Clear(); output.Children.Add(NetUi.Error(text, ex)); }
                finally { b.IsEnabled = true; }
            }, tip);
            b.Margin = new Thickness(0, 0, 8, 8);
            row.Children.Add(b);
        }
        Add("Flush DNS cache", "Clears Windows' cache of name lookups (ipconfig /flushdns)", async () =>
        {
            // Works without administrator rights on current Windows; fall back to elevation if it doesn't.
            var r = await NetUi.CommandAsync(_main, "Flush DNS cache", NetworkCommands.FlushDns, needsAdmin: false);
            if (r != null && !r.AllSucceeded) r = await NetUi.CommandAsync(_main, "Flush DNS cache", NetworkCommands.FlushDns);
            output.Children.Clear();
            if (r != null) output.Children.Add(Layout.Notice(r.AllSucceeded ? "DNS cache cleared." : r.Error ?? r.Results.FirstOrDefault()?.Message ?? "Failed", r.AllSucceeded ? Tone.Ok : Tone.Bad));
        });
        Add("Test resolution", "Resolve a few well-known names through Windows' resolver", async () =>
        {
            output.Children.Clear();
            output.Children.Add(NetUi.Loading("Resolving names…"));
            var results = await DnsProbe.SystemResolveAsync(["www.microsoft.com", "www.google.com", "www.cloudflare.com", "github.com"]);
            output.Children.Clear();
            output.Children.Add(NetUi.Findings(results.Select(r => new DiagnosticFinding(r.Ok ? FindingLevel.Ok : FindingLevel.Problem,
                $"{r.Name}: {(r.Ok ? NetUi.Ms(r.Ms) : "failed")}", r.Detail))));
            output.Children.Add(Layout.Muted("Times include Windows' cache: a name looked up recently answers in under a millisecond.", 11.5));
        });
        Add("Compare resolvers", "Time your current DNS servers and the presets with direct queries (no cache)", async () =>
        {
            output.Children.Clear();
            output.Children.Add(NetUi.Loading("Querying each resolver directly (about 20 seconds)…"));
            var s = await NetUi.SnapshotAsync();
            var targets = new List<(string Server, string Label)>();
            foreach (var srv in s.Adapters.Where(a => a.IsUp).SelectMany(a => a.DnsV4).Distinct().Take(3)) targets.Add((srv, "Current: " + srv));
            foreach (var p in DnsPresets.All) targets.Add((p.V4[0], p.Name));
            var timings = new List<DnsServerTiming>();
            foreach (var (server, label) in targets.DistinctBy(t => t.Server)) timings.Add(await DnsProbe.TimeServerAsync(server, label));
            output.Children.Clear();
            var ordered = timings.OrderBy(t => t.Stats.Median ?? double.MaxValue).ToList();
            output.Children.Add(NetUi.Findings(ordered.Select(t => new DiagnosticFinding(
                t.Stats.AnyReply ? (t.Failures == 0 ? FindingLevel.Ok : FindingLevel.Warning) : FindingLevel.Problem,
                $"{t.Label}: {(t.Stats.AnyReply ? "median " + NetUi.Ms(t.Stats.Median) : "no answer")}",
                t.Stats.AnyReply ? $"min {NetUi.Ms(t.Stats.Min)} · max {NetUi.Ms(t.Stats.Max)} · {t.Failures} failed of {t.Stats.Sent}" : "The server didn't answer; it may be blocked on this network."))));
            output.Children.Add(Layout.Muted("Each server gets the same queries over UDP, after one warm-up round. Differences of a few ms only affect how quickly a connection starts, not its speed or ping. Your router (if it's your current DNS) answers from its own cache.", 11.5));
        });
        Add("Show DNS cache", "The names Windows looked up recently. Read-only; nothing is saved or sent.", async () =>
        {
            output.Children.Clear();
            output.Children.Add(NetUi.Loading("Reading the cache…"));
            var entries = await DnsCache.ReadAsync();
            output.Children.Clear();
            output.Children.Add(CacheView(entries));
        });
        _tools.Children.Add(row);
        _tools.Children.Add(output);
    }
}
