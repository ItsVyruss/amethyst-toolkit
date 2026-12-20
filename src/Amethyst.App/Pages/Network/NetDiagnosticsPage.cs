using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Network;

namespace Amethyst.App.Pages.Network;

/// <summary>
/// The network dashboard: every interface with its model, driver, link, addresses, DNS, gateway, Wi-Fi signal and
/// profile, plus on-demand tests that say whether a problem is the adapter, the router, DNS or upstream.
/// </summary>
public sealed class NetDiagnosticsPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _overview = new();
    private readonly StackPanel _results = new();
    private readonly Button _run;
    private readonly TextBlock _progress = new() { Foreground = Brushes2.Muted, Margin = new Thickness(0, 0, 0, 8) };
    private CancellationTokenSource? _cts;

    public NetDiagnosticsPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Network Diagnostics",
            "Your network at a glance, and tests that find where a problem is: the adapter, the router, DNS, or beyond (modem and ISP). Tests run only when you start them.");
        actions.Children.Add(Layout.Button("Refresh", "Secondary", async (_, _) => await LoadAsync(true), "Read the adapters again", "\uE72C"));
        _run = Layout.Button("Run diagnostics", "Primary", async (_, _) => await RunAsync(), "About 15 seconds: router, internet (ping and HTTPS), DNS and web checks");
        actions.Children.Add(_run);
        body.Children.Add(_results);
        body.Children.Add(Layout.Section("Interfaces", 0));
        body.Children.Add(_overview);
        Content = root;
        Loaded += async (_, _) => await LoadAsync(false);
        Unloaded += (_, _) => _cts?.Cancel();
    }

    private async Task LoadAsync(bool refresh)
    {
        _overview.Children.Clear();
        _overview.Children.Add(NetUi.Loading());
        NetworkSnapshot s;
        List<WifiStatus> wifi;
        try
        {
            s = await NetUi.SnapshotAsync(refresh);
            wifi = await Task.Run(WifiReader.Read);
        }
        catch (Exception ex) { _overview.Children.Clear(); _overview.Children.Add(NetUi.Error("Could not read the network adapters", ex)); return; }
        _overview.Children.Clear();
        foreach (var w in s.Warnings) _overview.Children.Add(Layout.Notice(w, Tone.Warn));
        if (s.Adapters.Count == 0) { _overview.Children.Add(Layout.Empty("No physical network adapter was found. Check Device Manager; Reset and Recovery has steps for a missing adapter.", "\uE839")); return; }
        foreach (var a in s.Adapters.OrderByDescending(a => a.IsUp).ThenBy(a => a.Kind))
            _overview.Children.Add(Card(a, wifi.FirstOrDefault(w => string.Equals(w.InterfaceGuid, a.Guid, StringComparison.OrdinalIgnoreCase))));
        _overview.Children.Add(Layout.Section("System"));
        _overview.Children.Add(NetUi.Facts([
            ("Auto-tuning", s.Tcp.AutoTuning ?? "unknown"),
            ("Congestion control", s.Tcp.CongestionProvider ?? "unknown"),
            ("ECN", s.Tcp.Ecn ?? "unknown"),
            ("RSS / RSC (system)", $"{s.Tcp.Rss ?? "?"} / {s.Tcp.Rsc ?? "?"}"),
        ]));
    }

    private UIElement Card(NetAdapterInfo a, WifiStatus? w)
    {
        var sp = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(16, 12, 16, 4) };
        var pill = Layout.Pill(a.IsUp ? "Connected" : a.Status, a.IsUp ? Tone.Ok : Tone.Neutral);
        DockPanel.SetDock(pill, Dock.Right);
        head.Children.Add(pill);
        head.Children.Add(new TextBlock { Text = $"{a.Name} · {a.KindLabel}", Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold, FontSize = 14 });
        sp.Children.Add(head);
        var rows = new List<(string, string)>
        {
            ("Model", a.Description),
            ("Driver", $"{a.DriverProvider} {a.DriverVersion}{(a.DriverDate.Length > 0 ? " (" + a.DriverDate + ")" : "")}"),
            ("MAC address", a.MacAddress),
        };
        if (a.IsUp)
        {
            rows.Add(("Link speed", NetAdapterInfo.FormatSpeed(a.LinkSpeedBps) + (a.FullDuplex == false ? " (half duplex)" : "")));
            rows.Add(("IPv4", string.Join(", ", a.Ipv4Addresses) + (a.Dhcp == true ? " (DHCP)" : a.Dhcp == false ? " (static)" : "")));
            rows.Add(("IPv6", a.Ipv6Enabled == false ? "turned off on this adapter" : string.Join(", ", a.Ipv6Addresses.Where(x => !x.StartsWith("fe80", StringComparison.OrdinalIgnoreCase)).DefaultIfEmpty("link-local only"))));
            rows.Add(("Gateway", string.Join(", ", a.Ipv4Gateways.Concat(a.Ipv6Gateways))));
            rows.Add(("DNS", string.Join(", ", a.DnsV4.Concat(a.DnsV6)) + (a.DnsV4Static ? " (set manually)" : " (automatic)")));
            rows.Add(("Network profile", a.NetworkCategory == null ? "" : $"{a.NetworkCategory}{(a.ProfileName != null ? " · " + a.ProfileName : "")}"));
            if (w is { Connected: true })
                rows.Add(("Wi-Fi", $"{w.Ssid} · {(w.RssiDbm is { } d ? $"{d} dBm, {WifiMath.SignalLabel(d).Split(':')[0].ToLowerInvariant()}" : w.SignalQuality + "%")} · {w.Band ?? "?"} ch {w.Channel?.ToString() ?? "?"} · {w.PhyType}"));
            if (a.RxErrors + a.TxErrors + a.RxDiscards + a.TxDiscards > 0)
                rows.Add(("Errors / discards", $"{a.RxErrors + a.TxErrors:N0} / {a.RxDiscards + a.TxDiscards:N0} since the adapter started"));
        }
        var list = rows.Where(r => !string.IsNullOrWhiteSpace(r.Item2)).ToList();
        for (var i = 0; i < list.Count; i++) sp.Children.Add(Layout.Row(list[i].Item1, list[i].Item2, i == list.Count - 1));
        return new Border { Style = (Style)FindResource("Panel"), Margin = new Thickness(0, 0, 0, 12), Child = sp };
    }

    private async Task RunAsync()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        _run.IsEnabled = false;
        _results.Children.Clear();
        _results.Children.Add(_progress);
        _progress.Text = "Starting…";
        try
        {
            var report = await NetworkDiagnostics.RunAsync(new Progress<string>(t => _progress.Text = t), _cts.Token);
            _results.Children.Clear();
            _results.Children.Add(Verdict(report));
        }
        catch (OperationCanceledException) { _progress.Text = "Stopped."; }
        catch (Exception ex) { _results.Children.Clear(); _results.Children.Add(NetUi.Error("Diagnostics failed", ex)); }
        finally { _run.IsEnabled = true; }
    }

    private static UIElement Verdict(DiagnosticsReport report)
    {
        var v = report.Verdict;
        var f = report.Facts;
        var sp = new StackPanel { Margin = new Thickness(0, 0, 0, Layout.SectionGap) };
        var tone = v.Area switch { ProblemArea.None => Tone.Ok, ProblemArea.Quality => Tone.Warn, _ => Tone.Bad };
        sp.Children.Add(Layout.Section("Result", 0));
        var head = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
        var line = new WrapPanel();
        line.Children.Add(Layout.Pill(DiagnosticClassifier.AreaLabel(v.Area), tone));
        line.Children.Add(new TextBlock { Text = v.Headline, Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(line);
        head.Children.Add(new TextBlock { Text = v.Explanation, TextWrapping = TextWrapping.Wrap, Foreground = Brushes2.Get("Text"), Margin = new Thickness(0, 8, 0, 0) });
        sp.Children.Add(Layout.Panel(head));
        sp.Children.Add(new Border { Height = 12 });
        sp.Children.Add(NetUi.Facts([
            ("Gateway", f.GatewayStats == null ? "not tested" : $"{f.Gateway}: {f.GatewayStats.Describe()}"),
            ("Internet", f.External == null ? "not tested" : f.External.Describe()),
            ("HTTPS connections", f.TcpTried == 0 ? "not tested" : $"{f.TcpOk} of {f.TcpTried} public servers reachable"),
            ("Packet loss", f.External == null ? "" : $"{f.External.LossPercent:0.#}%"),
            ("Latency / jitter", f.External is { AnyReply: true } e ? $"{NetUi.Ms(e.Avg)} / {NetUi.Ms(e.Jitter)}" : ""),
            ("DNS", f.SystemDnsOk == null ? "not tested" : f.SystemDnsOk == true ? $"works ({NetUi.Ms(f.SystemDnsMs)})" : "fails"),
            ("Web check", f.HttpOk == null ? "not tested" : f.HttpOk == true ? "works" : f.CaptivePortal ? "redirected (sign-in page or proxy)" : "fails"),
        ]));
        if (v.Findings.Count > 0)
        {
            sp.Children.Add(new Border { Height = 12 });
            sp.Children.Add(NetUi.Findings(v.Findings));
        }
        sp.Children.Add(Layout.Muted($"Tested {report.Time:T}. A server that ignores ping isn't treated as down; HTTPS connections decide.", 11.5));
        return sp;
    }
}
