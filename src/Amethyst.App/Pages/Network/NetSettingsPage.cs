using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Network;

namespace Amethyst.App.Pages.Network;

public enum NetPageScope { Adapter, Ethernet, WiFi, Advanced }

/// <summary>
/// Adapter settings, for one scope: settings for any adapter, Ethernet-only, Wi-Fi-only, or every property the driver
/// exposes (Advanced). Only properties the installed driver reports are shown, with their current values.
/// </summary>
public sealed class NetSettingsPage : UserControl
{
    private readonly MainWindow _main;
    private readonly NetPageScope _scope;
    private readonly StackPanel _body;
    private readonly Button _apply, _discard;
    private readonly TextBlock _status = new() { Foreground = Brushes2.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis };
    private SettingsEditor? _editor;
    private string? _selected;

    private static readonly string[] GroupOrder =
    [
        NetKnowledge.GroupOffload, NetKnowledge.GroupBuffers, NetKnowledge.GroupLink, NetKnowledge.GroupEnergy, NetKnowledge.GroupRoaming,
        NetKnowledge.GroupRadio, NetKnowledge.GroupPower, NetKnowledge.GroupWake, NetKnowledge.GroupOther,
    ];

    public NetSettingsPage(MainWindow main, NetPageScope scope)
    {
        _main = main;
        _scope = scope;
        var (title, description) = scope switch
        {
            NetPageScope.Adapter => ("Network Adapter Optimization",
                "Driver settings that apply to wired and wireless adapters alike: RSS, RSC, interrupt moderation, offloads, buffers and power management. Only what your adapter's driver offers is shown, with its current value."),
            NetPageScope.Ethernet => ("Ethernet Optimization",
                "Settings that only exist on wired adapters: link speed and duplex, flow control, jumbo frames and Energy-Efficient Ethernet. Keep Auto Negotiation unless you're working around a faulty cable."),
            NetPageScope.WiFi => ("Wi-Fi Optimization",
                "Your Wi-Fi connection (signal, channel, band, supported standards) and the settings only wireless adapters have. Amethyst never changes your router."),
            _ => ("Advanced Network Settings",
                "Every advanced property the driver exposes, including vendor settings Amethyst has no notes for. Values are limited to the choices the driver itself offers."),
        };
        var (root, body, actions) = Layout.Page(title, description);
        _body = body;
        actions.Children.Add(_status);
        _discard = Layout.Button("Discard", "Ghost", (_, _) => _editor?.Discard());
        _apply = Layout.Button("Apply changes", "Primary", async (_, _) => await ApplyAsync(), "Apply the pending changes together (one adapter restart)");
        actions.Children.Add(Layout.Button("Refresh", "Secondary", async (_, _) => await LoadAsync(true), "Read the settings again", "\uE72C"));
        actions.Children.Add(_discard);
        actions.Children.Add(_apply);
        UpdateButtons();
        Content = root;
        Loaded += async (_, _) => await LoadAsync(false);
    }

    private void UpdateButtons()
    {
        var n = _editor?.Pending.Count ?? 0;
        _apply.IsEnabled = n > 0;
        _discard.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        _apply.Content = n switch { 0 => "Apply changes", 1 => "Apply 1 change", _ => $"Apply {n} changes" };
    }

    private async Task ApplyAsync()
    {
        if (_editor == null) return;
        _apply.IsEnabled = false;
        await _editor.ApplyAsync(_scope switch
        {
            NetPageScope.Ethernet => "Ethernet settings",
            NetPageScope.WiFi => "Wi-Fi settings",
            NetPageScope.Advanced => "Advanced network settings",
            _ => "Network adapter settings",
        }, s => _status.Text = s ?? "");
        UpdateButtons();
    }

    private IEnumerable<NetAdapterInfo> Eligible(NetworkSnapshot s) => _scope switch
    {
        NetPageScope.Ethernet => s.Adapters.Where(a => a.Kind == ConnectionKind.Ethernet),
        NetPageScope.WiFi => s.Adapters.Where(a => a.Kind == ConnectionKind.WiFi),
        NetPageScope.Adapter => s.Adapters.Where(a => a.Kind is ConnectionKind.Ethernet or ConnectionKind.WiFi),
        _ => s.Adapters,
    };

    private async Task LoadAsync(bool refresh)
    {
        _body.Children.Clear();
        _body.Children.Add(NetUi.Loading());
        NetworkSnapshot s;
        try { s = await NetUi.SnapshotAsync(refresh); }
        catch (Exception ex) { _body.Children.Clear(); _body.Children.Add(NetUi.Error("Could not read the network adapters", ex)); return; }
        _editor = new SettingsEditor(_main, s);
        _editor.Changed += UpdateButtons;
        _editor.Reload += async () => await LoadAsync(true);
        UpdateButtons();
        Build(s);
    }

    private void Build(NetworkSnapshot s)
    {
        _body.Children.Clear();
        foreach (var w in s.Warnings) { _body.Children.Add(Layout.Notice(w, Tone.Warn)); _body.Children.Add(new Border { Height = 12 }); }
        var adapters = Eligible(s).OrderByDescending(a => a.IsUp).ThenBy(a => a.Name).ToList();
        if (adapters.Count == 0)
        {
            _body.Children.Add(Layout.Empty(_scope switch
            {
                NetPageScope.Ethernet => "No wired (Ethernet) adapter was found. Ethernet settings only apply to wired adapters.",
                NetPageScope.WiFi => "No Wi-Fi adapter was found. Wi-Fi settings only apply to wireless adapters.",
                _ => "No physical network adapter was found.",
            }, _scope == NetPageScope.WiFi ? "\uE701" : "\uE839"));
            if (_scope == NetPageScope.WiFi) AddWifiPowerPlan(s);
            return;
        }
        var adapter = adapters.FirstOrDefault(a => a.Guid == _selected) ?? adapters[0];
        _selected = adapter.Guid;
        if (NetUi.AdapterChips(adapters, adapter.Guid, a => { _selected = a.Guid; Build(s); }) is { } chips) _body.Children.Add(chips);

        _body.Children.Add(NetUi.Facts([
            ("Adapter", $"{adapter.Description} ({adapter.Name})"),
            ("Type", adapter.KindLabel + (adapter.IsUp ? $" · connected at {NetAdapterInfo.FormatSpeed(adapter.LinkSpeedBps)}" : " · " + adapter.Status)),
            ("Driver", $"{adapter.DriverProvider} {adapter.DriverVersion}{(adapter.DriverDate.Length > 0 ? " (" + adapter.DriverDate + ")" : "")}"),
        ]));

        if (_scope == NetPageScope.WiFi)
        {
            var holder = new StackPanel();
            _body.Children.Add(holder);
            _ = FillWifiStatusAsync(holder, adapter);
        }

        if (_scope == NetPageScope.Advanced) { BuildAdvanced(adapter); return; }

        var wanted = _scope switch { NetPageScope.Ethernet => AdapterScope.Ethernet, NetPageScope.WiFi => AdapterScope.WiFi, _ => AdapterScope.Any };
        var rows = adapter.Properties
            .Select(p => (Prop: p, Info: NetKnowledge.ForProperty(p)))
            .Where(x => x.Info != null && x.Info.Scope == wanted && NetKnowledge.Applies(x.Info, adapter.Kind))
            .ToList();
        var groups = rows.GroupBy(x => x.Info!.Group).OrderBy(g => Array.IndexOf(GroupOrder, g.Key) is var i && i < 0 ? 99 : i);
        foreach (var g in groups)
        {
            _body.Children.Add(Layout.Section(g.Key));
            var list = new StackPanel();
            var items = g.ToList();
            for (var i = 0; i < items.Count; i++) list.Children.Add(_editor!.PropertyRow(adapter, items[i].Prop, i == items.Count - 1 && !(_scope == NetPageScope.Adapter && g.Key == NetKnowledge.GroupPower)));
            if (_scope == NetPageScope.Adapter && g.Key == NetKnowledge.GroupPower) list.Children.Add(PowerOffRow(adapter, s));
            _body.Children.Add(Layout.Panel(list));
        }
        if (_scope == NetPageScope.Adapter && !groups.Any(g => g.Key == NetKnowledge.GroupPower))
        {
            _body.Children.Add(Layout.Section(NetKnowledge.GroupPower));
            _body.Children.Add(Layout.Panel(PowerOffRow(adapter, s)));
        }
        if (rows.Count == 0)
            _body.Children.Add(Layout.Empty("This adapter's driver doesn't expose any of the settings on this page. See Advanced Network Settings for everything it does offer.", "\uE946"));

        // Settings this page covers that the driver doesn't offer: said plainly rather than shown as switches that do nothing.
        var missing = NetKnowledge.Properties.Where(i => i.Scope == wanted && i.Evidence != Evidence.NoPerformanceEffect && rows.All(r => r.Info!.Id != i.Id)).Select(i => i.Title).ToList();
        if (missing.Count > 0)
        {
            _body.Children.Add(Layout.Section("Not offered by this driver"));
            _body.Children.Add(Layout.Muted("These aren't exposed by " + adapter.Description + "'s driver, so there's nothing to change: " + string.Join(", ", missing) + ". A newer driver from the adapter or PC maker may add some.", 12));
        }

        if (_scope == NetPageScope.WiFi) AddWifiPowerPlan(s);
    }

    private UIElement PowerOffRow(NetAdapterInfo a, NetworkSnapshot s)
    {
        var t = new NetTarget(NetSettingKind.PowerOff, "powerOff", a.Guid);
        string? note = a.PowerOff switch
        {
            "Enabled" or "Disabled" when !s.CanSetPowerOff => "Windows' network cmdlets on this version can't change this. Change it in Device Manager > " + a.Description + " > Power Management.",
            "Enabled" or "Disabled" => null,
            _ => "Not reported by this adapter's driver.",
        };
        return _editor!.Row(t, NetKnowledge.PowerOff, [("Enabled", "Allowed"), ("Disabled", "Not allowed")], note, last: true);
    }

    private void BuildAdvanced(NetAdapterInfo adapter)
    {
        _body.Children.Add(Layout.Section($"All driver properties ({adapter.Properties.Count})"));
        if (adapter.Properties.Count == 0) { _body.Children.Add(Layout.Empty("The driver doesn't expose any advanced properties.", "\uE946")); return; }
        _body.Children.Add(Layout.Notice("Settings Amethyst knows are explained; the rest are the driver vendor's own. Multi-gigabit speeds can't be forced, and free-text values (such as a MAC address override) aren't changed here.", Tone.Neutral));
        _body.Children.Add(new Border { Height = 12 });
        var list = new StackPanel();
        var props = adapter.Properties.OrderBy(p => p.DisplayName).ToList();
        for (var i = 0; i < props.Count; i++) list.Children.Add(_editor!.PropertyRow(adapter, props[i], i == props.Count - 1));
        _body.Children.Add(Layout.Panel(list));
    }

    private void AddWifiPowerPlan(NetworkSnapshot s)
    {
        if (s.WifiPowerAc == null && s.WifiPowerDc == null) return;
        _body.Children.Add(Layout.Section("Wireless power saving (power plan)"));
        var options = NetValues.WifiPowerLabels.Select((l, i) => (i.ToString(), l)).ToList();
        var list = new StackPanel();
        list.Children.Add(_editor!.Row(new NetTarget(NetSettingKind.WifiPowerSaving, "ac"), NetKnowledge.WifiPower, options, s.WifiPowerAc == null ? "Not in the active power plan." : null));
        list.Children.Add(_editor.Row(new NetTarget(NetSettingKind.WifiPowerSaving, "dc"), NetKnowledge.WifiPower, options, s.WifiPowerDc == null ? "Not in the active power plan." : null, last: true));
        _body.Children.Add(Layout.Panel(list));
    }

    private static async Task FillWifiStatusAsync(StackPanel holder, NetAdapterInfo adapter)
    {
        var all = await Task.Run(WifiReader.Read);
        var w = all.FirstOrDefault(x => string.Equals(x.InterfaceGuid, adapter.Guid, StringComparison.OrdinalIgnoreCase)) ?? (all.Count == 1 ? all[0] : null);
        holder.Children.Add(Layout.Section("Wi-Fi connection"));
        if (w == null) { holder.Children.Add(Layout.Muted("Windows' WLAN service didn't report this adapter.", 12)); return; }
        if (!w.Connected) { holder.Children.Add(Layout.Muted($"Not connected ({w.State}). Supported standards: {string.Join(", ", w.SupportedPhyTypes)}.", 12)); return; }
        var signal = w.RssiDbm is { } dbm ? $"{dbm} dBm ({w.SignalQuality}% quality) · {WifiMath.SignalLabel(dbm)}" : $"{w.SignalQuality}%";
        holder.Children.Add(NetUi.Facts([
            ("Network", w.Ssid ?? ""),
            ("Signal", signal),
            ("Band / channel", w.Band != null ? $"{w.Band}, channel {w.Channel} ({w.FrequencyMhz} MHz)" : "not reported"),
            ("Standard", w.PhyType ?? ""),
            ("Link rate", w.RxRateMbps != null ? $"{w.RxRateMbps} Mbps receive / {w.TxRateMbps} Mbps transmit" : ""),
            ("Security", w.Authentication ?? ""),
            ("Access point", w.Bssid ?? ""),
            ("Adapter supports", string.Join(", ", w.SupportedPhyTypes)),
        ]));
        var tips = new List<string>();
        if (w.RssiDbm is < -67) tips.Add("The signal is weak for real-time traffic. Moving closer, removing obstacles, or a wired connection helps far more than any adapter setting.");
        if (w.Band == "2.4 GHz" && w.SupportedPhyTypes.Any(p => p.Contains("ac") || p.Contains("ax") || p.Contains("be")))
            tips.Add("You're on 2.4 GHz although the adapter supports 5 GHz. If the router offers 5 or 6 GHz, it's usually faster and less crowded (shorter range).");
        if (tips.Count > 0) { holder.Children.Add(new Border { Height = 10 }); holder.Children.Add(Layout.Notice(string.Join("\n\n", tips), Tone.Warn)); }
    }
}
