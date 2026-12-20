using System.Net;
using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Network;

namespace Amethyst.App.Pages.Network;

/// <summary>TCP/IP: auto-tuning, ECN, congestion control, system RSS/RSC, MTU (display and validation only), IPv4/IPv6 and network profile.</summary>
public sealed class NetTcpPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _body;
    private readonly Button _apply, _discard;
    private readonly TextBlock _status = new() { Foreground = Brushes2.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis };
    private SettingsEditor? _editor;

    public NetTcpPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("TCP/IP Optimization",
            "Windows' TCP/IP settings, changed only through netsh and the NetTCPIP cmdlets (no old registry tweaks). Windows' defaults are right for almost every connection; this page shows them, explains them, and lets you correct settings other tools changed.");
        _body = body;
        actions.Children.Add(_status);
        _discard = Layout.Button("Discard", "Ghost", (_, _) => _editor?.Discard());
        _apply = Layout.Button("Apply changes", "Primary", async (_, _) =>
        {
            if (_editor == null) return;
            _apply!.IsEnabled = false;
            await _editor.ApplyAsync("TCP/IP settings", s => _status.Text = s ?? "");
            Update();
        });
        actions.Children.Add(Layout.Button("Refresh", "Secondary", async (_, _) => await LoadAsync(true), "Read the settings again", "\uE72C"));
        actions.Children.Add(_discard);
        actions.Children.Add(_apply);
        Update();
        Content = root;
        Loaded += async (_, _) => await LoadAsync(false);
    }

    private void Update()
    {
        var n = _editor?.Pending.Count ?? 0;
        _apply.IsEnabled = n > 0;
        _discard.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        _apply.Content = n switch { 0 => "Apply changes", 1 => "Apply 1 change", _ => $"Apply {n} changes" };
    }

    private async Task LoadAsync(bool refresh)
    {
        _body.Children.Clear();
        _body.Children.Add(NetUi.Loading());
        NetworkSnapshot s;
        try { s = await NetUi.SnapshotAsync(refresh); }
        catch (Exception ex) { _body.Children.Clear(); _body.Children.Add(NetUi.Error("Could not read TCP/IP settings", ex)); return; }
        _editor = new SettingsEditor(_main, s);
        _editor.Changed += Update;
        _editor.Reload += async () => await LoadAsync(true);
        Update();
        _body.Children.Clear();

        _body.Children.Add(Layout.Section("System-wide", 0));
        var global = new StackPanel();
        static List<(string, string)> Opts(IEnumerable<string> values) => values.Select(v => (v, v == "HighlyRestricted" ? "Highly restricted" : v)).ToList();
        global.Children.Add(_editor.Row(new NetTarget(NetSettingKind.TcpGlobal, "autotuning"), NetKnowledge.AutoTuning, Opts(NetValues.AutoTuningLevels)));
        global.Children.Add(_editor.Row(new NetTarget(NetSettingKind.TcpGlobal, "ecn"), NetKnowledge.Ecn, Opts(NetValues.EcnValues)));
        var providers = NetValues.CongestionProviders.Where(p => p != "BBR2" || s.Build >= 22000);
        global.Children.Add(_editor.Row(new NetTarget(NetSettingKind.TcpGlobal, "congestion"), NetKnowledge.Congestion, Opts(providers)));
        global.Children.Add(_editor.Row(new NetTarget(NetSettingKind.OffloadGlobal, "rss"), NetKnowledge.GlobalRss, Opts(NetValues.OnOff)));
        global.Children.Add(_editor.Row(new NetTarget(NetSettingKind.OffloadGlobal, "rsc"), NetKnowledge.GlobalRsc, Opts(NetValues.OnOff), last: true));
        _body.Children.Add(Layout.Panel(global));

        foreach (var a in s.Adapters.Where(a => a.Kind != ConnectionKind.Other || a.IsUp).OrderByDescending(a => a.IsUp))
        {
            _body.Children.Add(Layout.Section($"{a.Name} · {a.KindLabel}{(a.IsUp ? "" : " · " + a.Status.ToLowerInvariant())}"));
            _body.Children.Add(NetUi.Facts([
                ("IPv4 address", string.Join(", ", a.Ipv4Addresses) + (a.Dhcp == true ? " (DHCP)" : a.Dhcp == false ? " (static)" : "")),
                ("IPv6 address", string.Join(", ", a.Ipv6Addresses.Where(x => !x.StartsWith("fe80", StringComparison.OrdinalIgnoreCase)).DefaultIfEmpty(a.Ipv6Enabled == false ? "IPv6 is turned off on this adapter" : "link-local only"))),
                ("Gateway", string.Join(", ", a.Ipv4Gateways.Concat(a.Ipv6Gateways))),
                ("MTU", $"IPv4 {a.MtuV4?.ToString() ?? "–"} · IPv6 {a.MtuV6?.ToString() ?? "–"}"),
                ("Connectivity", a.Ipv4Connectivity != null ? $"IPv4: {a.Ipv4Connectivity} · IPv6: {a.Ipv6Connectivity}" : ""),
            ]));
            var rows = new StackPanel();
            if (a.Ipv6Enabled != null)
                rows.Children.Add(_editor.Row(new NetTarget(NetSettingKind.Ipv6Binding, "ipv6", a.Guid), NetKnowledge.Ipv6, [("Enabled", "Enabled"), ("Disabled", "Disabled")]));
            if (a.NetworkCategory != null)
                rows.Children.Add(_editor.Row(new NetTarget(NetSettingKind.ConnectionProfile, "category", a.Guid), NetKnowledge.NetworkCategory, [("Private", "Private"), ("Public", "Public")],
                    a.NetworkCategory == "DomainAuthenticated" ? "This is a domain network; its profile is set by the domain." : null));
            if (rows.Children.Count > 0)
            {
                _body.Children.Add(new Border { Height = 12 });
                if (rows.Children[^1] is Border last) last.BorderThickness = new Thickness(0);
                _body.Children.Add(Layout.Panel(rows));
            }
            if (a.IsUp && a.Ipv4Gateways.Count > 0) _body.Children.Add(MtuTester(a));
        }
    }

    /// <summary>Path MTU test: measures, compares with the interface MTU, explains. Never changes the MTU.</summary>
    private static UIElement MtuTester(NetAdapterInfo a)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var result = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Brushes2.Get("Text.Soft"), Margin = new Thickness(0, 6, 0, 0) };
        Button? button = null;
        button = Layout.Button("Check MTU", "Secondary", async (_, _) =>
        {
            button!.IsEnabled = false;
            result.Text = "Testing packet sizes with the don't-fragment flag…";
            try
            {
                var path = await PathMtu.ProbeAsync(IPAddress.Parse("1.1.1.1"));
                var (level, text) = PathMtu.Evaluate(a.MtuV4, path);
                result.Foreground = Layout.ToneBrush(NetUi.LevelTone(level));
                result.Text = (path != null ? $"Path MTU to the internet: {path}. " : "") + text;
            }
            catch (Exception ex) { result.Text = "The test failed: " + ex.Message; }
            finally { button.IsEnabled = true; }
        }, "Find the largest packet that reaches the internet unfragmented. Read-only: the MTU is never changed.");
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(0);
        sp.Children.Add(button);
        sp.Children.Add(result);
        sp.Children.Add(Layout.Muted("MTU is shown and checked, not changed: Windows' path MTU discovery adjusts to the network automatically, and a wrong MTU breaks connections.", 11.5));
        return sp;
    }
}
