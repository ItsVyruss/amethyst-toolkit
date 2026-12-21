using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Amethyst.Core.Network;

namespace Amethyst.App.Pages.Network;

/// <summary>Latency and responsiveness: measured, never promised. Baseline latency, jitter, loss, and latency under load.</summary>
public sealed class NetLatencyPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _baseline = new();
    private readonly StackPanel _load = new();
    private readonly Button _runBaseline, _runLoad;
    private CancellationTokenSource? _cts;

    public NetLatencyPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Latency and Responsiveness",
            "Measure before you change anything, and again after. Nothing here changes a setting; the tests run only when you start them.");
        var stop = Layout.Button("Stop", "Secondary", (_, _) => _cts?.Cancel(), "Stop the running test");
        stop.Visibility = Visibility.Collapsed;
        actions.Children.Add(stop);
        body.Children.Add(Layout.Notice("Latency to a game server depends mostly on distance, your ISP and Wi-Fi quality. Windows settings can remove spikes caused by power saving, but they can't shorten the route. Use these numbers to see what actually changed.", Tone.Neutral));

        body.Children.Add(Layout.Section("Baseline latency"));
        body.Children.Add(Layout.Muted("40 samples each to your router and three public servers (Cloudflare, Google, Quad9), about 40 seconds. If a server ignores ping, TCP connection times are used instead.", 12));
        _runBaseline = Layout.Button("Run latency test", "Primary", async (_, _) => await RunBaselineAsync());
        _runBaseline.HorizontalAlignment = HorizontalAlignment.Left;
        _runBaseline.Margin = new Thickness(0, 10, 0, 10);
        body.Children.Add(_runBaseline);
        body.Children.Add(_baseline);

        body.Children.Add(Layout.Section("Latency under load (bufferbloat)"));
        body.Children.Add(Layout.Muted("Measures latency while the connection is saturated, first downloading and then uploading for about 8 seconds each from Cloudflare's speed-test servers (speed.cloudflare.com). On a fast connection this uses several hundred MB of data.", 12));
        _runLoad = Layout.Button("Run load test", "Secondary", async (_, _) => await RunLoadAsync());
        _runLoad.HorizontalAlignment = HorizontalAlignment.Left;
        _runLoad.Margin = new Thickness(0, 10, 0, 10);
        body.Children.Add(_runLoad);
        body.Children.Add(_load);
        Content = root;
        // The run buttons are off exactly while a test runs.
        _runBaseline.IsEnabledChanged += (_, _) => stop.Visibility = _runBaseline.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
        Unloaded += (_, _) => _cts?.Cancel();
    }

    private async Task RunBaselineAsync()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _runBaseline.IsEnabled = _runLoad.IsEnabled = false;
        _baseline.Children.Clear();
        var progress = new TextBlock { Foreground = Brushes2.Muted };
        _baseline.Children.Add(progress);
        try
        {
            var targets = new List<(string Label, IPAddress Ip, IPEndPoint? Tcp)>();
            var s = await NetUi.SnapshotAsync();
            if (s.Adapters.Where(a => a.IsUp).SelectMany(a => a.Ipv4Gateways).FirstOrDefault() is { } gw && IPAddress.TryParse(gw, out var gwIp))
                targets.Add(($"Router ({gw})", gwIp, null));
            targets.Add(("Cloudflare (1.1.1.1)", IPAddress.Parse("1.1.1.1"), LatencyProbe.TcpTargets[0]));
            targets.Add(("Google (8.8.8.8)", IPAddress.Parse("8.8.8.8"), LatencyProbe.TcpTargets[1]));
            targets.Add(("Quad9 (9.9.9.9)", IPAddress.Parse("9.9.9.9"), LatencyProbe.TcpTargets[2]));
            var results = new List<(string, LatencyStats)>();
            foreach (var (label, ip, tcp) in targets)
            {
                var p = new Progress<int>(n => progress.Text = $"{label}: {n} of 40…");
                results.Add((label, await LatencyProbe.MeasureAsync(ip, 40, 200, tcp, p, ct)));
            }
            _baseline.Children.Clear();
            _baseline.Children.Add(Table(results));
            _baseline.Children.Add(Interpret(results));
        }
        catch (OperationCanceledException) { progress.Text = "Stopped."; }
        catch (Exception ex) { _baseline.Children.Clear(); _baseline.Children.Add(NetUi.Error("The test failed", ex)); }
        finally { _runBaseline.IsEnabled = _runLoad.IsEnabled = true; }
    }

    private static UIElement Table(List<(string Label, LatencyStats Stats)> results)
    {
        var grid = new Grid { Margin = new Thickness(16, 10, 16, 10) };
        string[] heads = ["Target", "Method", "Average", "Min", "Max", "Jitter", "Loss"];
        for (var c = 0; c < heads.Length; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = c == 0 ? new GridLength(2, GridUnitType.Star) : new GridLength(1, GridUnitType.Star) });
        void Cell(int r, int c, string text, Brush? brush = null, bool head = false)
        {
            var tb = new TextBlock { Text = text, Margin = new Thickness(0, 4, 8, 4), Foreground = brush ?? (head ? Brushes2.Muted : Brushes2.Get("Text")), FontSize = head ? 12 : 13 };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, c);
            grid.Children.Add(tb);
        }
        grid.RowDefinitions.Add(new RowDefinition());
        for (var c = 0; c < heads.Length; c++) Cell(0, c, heads[c], head: true);
        for (var i = 0; i < results.Count; i++)
        {
            var (label, st) = results[i];
            grid.RowDefinitions.Add(new RowDefinition());
            var r = i + 1;
            Cell(r, 0, label, Brushes2.Get("Text.Strong"));
            Cell(r, 1, st.Method == ProbeMethod.Icmp ? "Ping" : "TCP");
            if (!st.AnyReply) { Cell(r, 2, "no replies", Brushes2.Bad); continue; }
            Cell(r, 2, NetUi.Ms(st.Avg));
            Cell(r, 3, NetUi.Ms(st.Min));
            Cell(r, 4, NetUi.Ms(st.Max), st.Max > st.Avg * 3 && st.Max > 30 ? Brushes2.Warn : null);
            Cell(r, 5, NetUi.Ms(st.Jitter), st.Jitter > DiagnosticClassifier.JitterWarnMs ? Brushes2.Warn : null);
            Cell(r, 6, $"{st.LossPercent:0.#}%", st.LossPercent >= DiagnosticClassifier.LossWarnPercent ? Brushes2.Bad : null);
        }
        return Layout.Panel(grid);
    }

    private static UIElement Interpret(List<(string Label, LatencyStats Stats)> results)
    {
        var findings = new List<DiagnosticFinding>();
        var router = results.FirstOrDefault(r => r.Label.StartsWith("Router", StringComparison.Ordinal)).Stats;
        var external = results.Where(r => !r.Label.StartsWith("Router", StringComparison.Ordinal) && r.Stats.AnyReply).Select(r => r.Stats).ToList();
        if (router is { AnyReply: true })
        {
            if (router.Avg > DiagnosticClassifier.GatewayWarnMs || router.Jitter > 10)
                findings.Add(new(FindingLevel.Warning, "The local link adds delay or spikes",
                    "Your router should answer in a few ms with little variation. On Wi-Fi, check signal and set wireless power saving to Maximum Performance (Wi-Fi page); on Ethernet, check Energy-Efficient Ethernet (Ethernet page)."));
            else findings.Add(new(FindingLevel.Ok, "Local link is clean", $"Router: {router.Describe()}"));
            if (router.Max > Math.Max(30, (router.Avg ?? 0) * 4))
                findings.Add(new(FindingLevel.Info, "Occasional spikes to the router",
                    "Periodic spikes on Wi-Fi are often background scans (roaming) or power saving. Lower roaming aggressiveness and Maximum Performance power saving reduce them; compare again afterwards."));
        }
        if (external.Count > 0)
        {
            var best = external.MinBy(e => e.Avg ?? double.MaxValue)!;
            findings.Add(new(FindingLevel.Info, $"Best public latency {NetUi.Ms(best.Avg)}",
                "This is the floor set by your ISP and distance. Game servers further away will be higher."));
            if (external.Any(e => e.LossPercent >= DiagnosticClassifier.LossWarnPercent))
                findings.Add(new(FindingLevel.Problem, "Packet loss to the internet",
                    router is { AnyReply: true } && router.LossPercent < DiagnosticClassifier.LossWarnPercent
                        ? "The router path is clean, so the loss is beyond it: modem, ISP or route."
                        : "Loss already appears on the local link (Wi-Fi signal, cable or adapter)."));
        }
        return findings.Count == 0 ? new Border() : new Border { Margin = new Thickness(0, 12, 0, 0), Child = NetUi.Findings(findings) };
    }

    private async Task RunLoadAsync()
    {
        if (!Dialog.Confirm(_main, "Run the latency-under-load test?",
                "For about 20 seconds Amethyst downloads and then uploads as fast as your connection allows, from Cloudflare's public speed-test service, while measuring latency. On a fast connection this uses several hundred MB of data, and others on your network will notice it during the test.",
                "Run test"))
            return;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        _runBaseline.IsEnabled = _runLoad.IsEnabled = false;
        _load.Children.Clear();
        var progress = new TextBlock { Foreground = Brushes2.Muted };
        _load.Children.Add(progress);
        try
        {
            var r = await LatencyProbe.BufferbloatAsync(IPAddress.Parse("1.1.1.1"), 8, new Progress<string>(t => progress.Text = t), _cts.Token);
            _load.Children.Clear();
            var tone = r.Grade switch { "A+" or "A" => Tone.Ok, "B" => Tone.Accent, "?" => Tone.Neutral, _ => Tone.Bad };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            head.Children.Add(Layout.Pill("Grade " + r.Grade, tone));
            _load.Children.Add(head);
            _load.Children.Add(NetUi.Facts([
                ("Idle", r.Idle.Describe()),
                ("While downloading", r.Download?.Describe() ?? "not measured"),
                ("While uploading", r.Upload?.Describe() ?? "not measured"),
                ("Download speed (during test)", r.DownloadMbps is { } d ? $"{d:0} Mbps" : "–"),
                ("Upload speed (during test)", r.UploadMbps is { } u ? $"{u:0} Mbps" : "–"),
            ]));
            _load.Children.Add(new Border { Height = 10 });
            _load.Children.Add(Layout.Notice(r.Summary, tone == Tone.Bad ? Tone.Warn : Tone.Neutral));
        }
        catch (OperationCanceledException) { progress.Text = "Stopped."; }
        catch (Exception ex) { _load.Children.Clear(); _load.Children.Add(NetUi.Error("The test failed", ex)); }
        finally { _runBaseline.IsEnabled = _runLoad.IsEnabled = true; }
    }
}
