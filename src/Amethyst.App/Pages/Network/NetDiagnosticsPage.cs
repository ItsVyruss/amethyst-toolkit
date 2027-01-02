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
        body.Children.Add(Layout.Section("Ping"));
        body.Children.Add(PingPanel());
        body.Children.Add(Layout.Section("DNS lookup"));
        body.Children.Add(LookupPanel());
        body.Children.Add(Layout.Section("Route trace"));
        body.Children.Add(TracePanel());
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
        catch (Exception ex) { _overview.Children.Clear(); _overview.Children.Add(NetUi.Error("The network adapters couldn't be read.", ex, () => LoadAsync(true))); return; }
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
        head.Children.Add(new TextBlock { Text = $"{a.Label}", Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold, FontSize = 14 });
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
        var facts = Layout.Facts(rows);
        facts.BorderThickness = new Thickness(0);
        sp.Children.Add(facts);
        return new Border { Style = (Style)FindResource("Panel"), Margin = new Thickness(0, 0, 0, 12), Child = sp };
    }

    private Border PingPanel() => HostTool("Sends 10 pings and reports the time, variation and loss. A host that ignores pings may still work fine.", "one.one.one.one", "Ping", async (host, progress, ct) =>
    {
        var ip = await HostLookup.AddressAsync(host, ct);
        var s = await LatencyProbe.MeasureAsync(ip, 10, 300, null, new Progress<int>(n => progress($"{ip}: {n} of 10…")), ct);
        return s.AnyReply ? $"{ip} answered. {s.Describe()}" : $"{ip} didn't answer. Either it ignores pings, or it can't be reached.";
    });

    private Border LookupPanel() => HostTool("Asks Windows for the addresses of a name, the way every program on this PC does, or for the name of an address.", "github.com", "Look up", async (host, progress, ct) =>
    {
        progress("Looking it up…");
        return HostLookup.Describe(await HostLookup.RunAsync(host, ct));
    });

    /// <summary>A host box with one button that runs a test and shows its answer in words.</summary>
    private Border HostTool(string about, string example, string verb, Func<string, Action<string>, CancellationToken, Task<string>> run)
    {
        var sp = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
        sp.Children.Add(Layout.Muted(about, 12.5));
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        var host = new TextBox { Text = example, Width = 280, Height = 32 };
        System.Windows.Automation.AutomationProperties.SetName(host, $"{verb}: host name or IP address");
        var answer = new TextBlock { Foreground = Brushes2.Get("Text"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
        CancellationTokenSource? cts = null;
        Button? go = null;
        async Task Go()
        {
            if (cts != null) { cts.Cancel(); return; }
            answer.Visibility = Visibility.Visible;
            if (RouteTrace.Validate(host.Text) is { } problem) { answer.Text = problem; return; }
            go!.Content = "Stop";
            using var c = cts = new CancellationTokenSource();
            try { answer.Text = await run(host.Text.Trim(), t => { if (cts == c) answer.Text = t; }, c.Token); }
            catch (OperationCanceledException) { answer.Text = "Stopped."; }
            catch (System.Net.Sockets.SocketException ex) { answer.Text = HostLookup.Explain(ex, host.Text.Trim()); }
            catch (Exception ex) { answer.Text = "That didn't work: " + ex.Message; }
            finally { cts = null; go.Content = verb; }
        }
        go = Layout.Button(verb, "Secondary", async (_, _) => await Go());
        host.KeyDown += async (_, e) => { if (e.Key == System.Windows.Input.Key.Enter && cts == null) { e.Handled = true; await Go(); } };
        Unloaded += (_, _) => cts?.Cancel();
        bar.Children.Add(host);
        bar.Children.Add(go);
        sp.Children.Add(bar);
        sp.Children.Add(answer);
        return Layout.Panel(sp);
    }

    /// <summary>The routers between this PC and a host, one row per hop as each answers.</summary>
    private Border TracePanel()
    {
        var sp = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
        sp.Children.Add(Layout.Muted("Shows each router on the way to a host and how long it takes to answer. High times at one hop only matter if every hop after it is high too.", 12.5));
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        var host = new TextBox { Text = "1.1.1.1", Width = 280, Height = 32 };
        System.Windows.Automation.AutomationProperties.SetName(host, "Host name or IP address");
        var list = new StackPanel();
        var summary = new TextBlock { Foreground = Brushes2.Get("Text"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
        CancellationTokenSource? cts = null;
        Button? go = null;
        go = Layout.Button("Trace", "Secondary", async (_, _) =>
        {
            if (cts != null) { cts.Cancel(); return; }
            summary.Visibility = Visibility.Visible;
            if (RouteTrace.Validate(host.Text) is { } problem) { summary.Text = problem; return; }
            list.Children.Clear();
            summary.Text = "Tracing…";
            go!.Content = "Stop";
            using var c = cts = new CancellationTokenSource();
            try
            {
                var hops = await RouteTrace.RunAsync(host.Text, new Progress<RouteHop>(h =>
                {
                    var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                    foreach (var w in new[] { 40, 300, 100 }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
                    g.ColumnDefinitions.Add(new ColumnDefinition());
                    string[] cells = [h.Number.ToString(), h.Address?.ToString() ?? "No answer", h.BestMs is { } ms ? NetUi.Ms(ms) : "", h.Answered is > 0 && h.Answered < h.Sent ? $"answered {h.Answered} of {h.Sent}" : ""];
                    for (var i = 0; i < 4; i++)
                    {
                        var t = new TextBlock { Text = cells[i], FontSize = 12.5, Foreground = i is 0 or 3 || h.Address == null ? Brushes2.Muted : Brushes2.Get("Text") };
                        Grid.SetColumn(t, i); g.Children.Add(t);
                    }
                    list.Children.Add(g);
                }), ct: c.Token);
                summary.Text = RouteTrace.Summary(hops, host.Text.Trim());
            }
            catch (OperationCanceledException) { summary.Text = "Stopped."; }
            catch (Exception ex) { summary.Text = "The trace couldn't run: " + ex.Message; }
            finally { cts = null; go.Content = "Trace"; }
        }, "Sends pings with a growing hop limit, like tracert");
        Unloaded += (_, _) => cts?.Cancel();
        bar.Children.Add(host);
        bar.Children.Add(go);
        sp.Children.Add(bar);
        sp.Children.Add(summary);
        sp.Children.Add(list);
        return Layout.Panel(sp);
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
