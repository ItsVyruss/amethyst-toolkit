using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Network;

public enum ProblemArea { None, Adapter, Gateway, Dns, Upstream, Quality }

public enum FindingLevel { Ok, Info, Warning, Problem }

public sealed record DiagnosticFinding(FindingLevel Level, string Title, string Detail);

public sealed record DiagnosticVerdict(ProblemArea Area, string Headline, string Explanation, List<DiagnosticFinding> Findings);

/// <summary>What the tests observed. Plain data, so the classification can be tested without a network.</summary>
public sealed class DiagnosticFacts
{
    public bool AnyAdapterUp { get; set; }
    public string? ConnectionKind { get; set; }
    public bool HasUsableAddress { get; set; }
    public bool OnlyAutoconfigAddress { get; set; }
    public bool HasGateway { get; set; }
    public string? Gateway { get; set; }
    public LatencyStats? GatewayStats { get; set; }
    public LatencyStats? ExternalIcmp { get; set; }
    /// <summary>TCP connections to public IP addresses (no DNS involved): how many of how many succeeded.</summary>
    public int TcpOk { get; set; }
    public int TcpTried { get; set; }
    public LatencyStats? External { get; set; }
    public bool? SystemDnsOk { get; set; }
    public double? SystemDnsMs { get; set; }
    /// <summary>Whether any configured DNS server answered direct queries; null when none are configured or tested.</summary>
    public bool? ConfiguredDnsOk { get; set; }
    public bool? PublicDnsOk { get; set; }
    public bool? HttpOk { get; set; }
    /// <summary>The connectivity check returned something other than Microsoft's expected text: a sign-in page or a filtering proxy.</summary>
    public bool CaptivePortal { get; set; }

    public bool ExternalReachable => (ExternalIcmp?.AnyReply ?? false) || TcpOk > 0;
}

/// <summary>
/// Turns test results into a verdict that says where a problem is: the adapter (or its DHCP address), the gateway
/// (router / local network), DNS, or upstream (modem / ISP / beyond), plus connection-quality findings.
/// A failed ping alone is never treated as "the internet is down": TCP and HTTPS checks decide.
/// </summary>
public static class DiagnosticClassifier
{
    public const double LossWarnPercent = 2, JitterWarnMs = 20, GatewayWarnMs = 20, ExternalWarnMs = 100;

    public static DiagnosticVerdict Classify(DiagnosticFacts f)
    {
        var findings = new List<DiagnosticFinding>();

        if (!f.AnyAdapterUp)
            return new(ProblemArea.Adapter, "No network connection",
                "No network adapter is connected. Check the cable or that Wi-Fi is connected, and that the adapter isn't disabled (Device Manager or Settings > Network).", findings);
        if (!f.HasUsableAddress)
            return f.OnlyAutoconfigAddress
                ? new(ProblemArea.Adapter, "No address from the router (DHCP failed)",
                    "The adapter only has a 169.254.x.x address, which Windows assigns itself when no DHCP server answers. Restart the router, then renew the address on the Reset and Recovery page. If other devices work, check the cable or Wi-Fi password and the adapter driver.", findings)
                : new(ProblemArea.Adapter, "The adapter has no IP address",
                    "The adapter is connected but has no usable IPv4 or IPv6 address. Check its IP settings (a wrong static address?) or renew DHCP.", findings);
        if (!f.HasGateway)
            return new(ProblemArea.Adapter, "No default gateway",
                "The adapter has an address but no route to the internet (no default gateway). A static IP configuration is probably missing its gateway, or the router didn't provide one.", findings);

        var gatewayAnswered = f.GatewayStats?.AnyReply == true;
        if (gatewayAnswered)
            findings.Add(new(FindingLevel.Ok, "Gateway reachable", $"{f.Gateway}: {f.GatewayStats!.Describe()}"));
        else if (f.GatewayStats != null)
            findings.Add(new(FindingLevel.Info, "Gateway doesn't answer ping", "Some routers ignore ping; that alone isn't a fault."));

        if (!f.ExternalReachable)
        {
            if (f.HttpOk == true)
                return new(ProblemArea.None, "Internet works through a proxy or filter",
                    "Web requests work but direct connections to public addresses don't. A proxy, firewall or restrictive network is in the way. Games and apps that connect directly may fail.", findings);
            return gatewayAnswered
                ? new(ProblemArea.Upstream, "Router reachable, internet isn't",
                    "Your PC reaches the router, but nothing beyond it answers, neither ping nor HTTPS connections. The problem is upstream: the modem, the ISP, or the router's internet connection. Restart the modem and router; check the ISP's status page.", findings)
                : new(ProblemArea.Gateway, "The router or local network isn't responding",
                    "Neither the router nor anything on the internet answers. Restart the router; check the cable or Wi-Fi connection. If the router is fine for other devices, check this adapter (Reset and Recovery page).", findings);
        }

        if (f.ExternalIcmp is { AnyReply: false } && f.TcpOk > 0)
            findings.Add(new(FindingLevel.Info, "Ping is blocked, connections work",
                "Public servers don't answer ping on this network but HTTPS connections succeed, so the internet is up. Latency was measured with TCP connections instead."));
        else
            findings.Add(new(FindingLevel.Ok, "Internet reachable", f.External?.Describe() ?? "Connections to public servers succeed."));

        if (f.CaptivePortal)
            return new(ProblemArea.Upstream, "A sign-in page is intercepting traffic",
                "The network answers web requests with its own page (hotel, airport or guest Wi-Fi sign-in, or a filtering proxy). Open a browser and sign in.", findings);

        if (f.SystemDnsOk == false)
        {
            if (f.ConfiguredDnsOk == true)
                return new(ProblemArea.Dns, "Windows' DNS lookups fail, but the servers answer",
                    "The configured DNS servers respond directly, yet Windows' resolver fails. Flush the DNS cache (DNS page) and check the hosts file or any DNS filtering software.", findings);
            return new(ProblemArea.Dns, "Internet reachable, names don't resolve",
                f.PublicDnsOk == true
                    ? "Connections by IP address work, and public resolvers answer, but the DNS servers this PC uses don't. Switch to a public resolver on the DNS page or restart the router (if it's the DNS server)."
                    : "Connections by IP address work, but name lookups fail. Check the DNS settings on the DNS page; a firewall may be blocking DNS.", findings);
        }
        if (f.SystemDnsOk == true)
            findings.Add(new(FindingLevel.Ok, "DNS works", f.SystemDnsMs is { } ms ? $"Lookup took {ms:0} ms through Windows' resolver." : "Names resolve."));

        // Quality: where does loss or delay start?
        var area = ProblemArea.None;
        var gwLoss = f.GatewayStats?.AnyReply == true ? f.GatewayStats.LossPercent : 0;
        if (f.External is { AnyReply: true } ext)
        {
            if (gwLoss >= LossWarnPercent)
            {
                findings.Add(new(FindingLevel.Problem, $"Packet loss on the local network ({gwLoss:0.#}%)",
                    f.ConnectionKind == "Wi-Fi"
                        ? "Packets are lost between this PC and the router. On Wi-Fi that usually means weak signal or interference: move closer, use 5/6 GHz, or use a cable. See the Wi-Fi page."
                        : "Packets are lost between this PC and the router: check the cable and port, and look for errors on the Stability page."));
                area = ProblemArea.Quality;
            }
            else if (ext.LossPercent >= LossWarnPercent)
            {
                findings.Add(new(FindingLevel.Problem, $"Packet loss beyond the router ({ext.LossPercent:0.#}%)",
                    "The local network is clean but packets are lost further out: the modem, the ISP or the route. If it persists, contact the ISP with these results."));
                area = ProblemArea.Quality;
            }
            if (f.GatewayStats is { AnyReply: true, Avg: > GatewayWarnMs } g)
            {
                findings.Add(new(FindingLevel.Warning, $"Slow local link ({g.Avg:0} ms to the router)",
                    "The router should answer in a few ms. High values point to Wi-Fi congestion, power saving, or a busy router."));
                area = ProblemArea.Quality;
            }
            if (ext.Jitter is > JitterWarnMs)
            {
                findings.Add(new(FindingLevel.Warning, $"Unstable latency (jitter {ext.Jitter:0} ms)",
                    (f.GatewayStats?.Jitter ?? 0) > JitterWarnMs / 2
                        ? "Latency already varies on the local network. On Wi-Fi, check signal and power saving; check whether something is downloading."
                        : "Latency varies beyond the router. Run the latency-under-load test on the Latency page: if it rises under load, the fix is SQM on the router."));
                area = ProblemArea.Quality;
            }
            if (ext.Avg is > ExternalWarnMs)
                findings.Add(new(FindingLevel.Info, $"High latency to public servers ({ext.Avg:0} ms)",
                    "This depends on distance and the ISP's routing; Windows settings can't shorten it."));
        }

        return area == ProblemArea.Quality
            ? new(ProblemArea.Quality, "Connected, with quality problems", "The connection works, but the findings below explain what is hurting it and where.", findings)
            : new(ProblemArea.None, "No problems found", "The adapter, router, internet connection and DNS all work.", findings);
    }

    public static string AreaLabel(ProblemArea a) => a switch
    {
        ProblemArea.Adapter => "Adapter",
        ProblemArea.Gateway => "Router / local network",
        ProblemArea.Dns => "DNS",
        ProblemArea.Upstream => "Upstream (modem / ISP)",
        ProblemArea.Quality => "Connection quality",
        _ => "Healthy",
    };
}

public sealed record DiagnosticsReport(DiagnosticFacts Facts, DiagnosticVerdict Verdict, DateTime Time);

/// <summary>Runs the diagnostic tests. Takes about 10-20 seconds, only when asked; nothing runs in the background.</summary>
public static class NetworkDiagnostics
{
    public const string ConnectTestUrl = "http://www.msftconnecttest.com/connecttest.txt";
    public const string ConnectTestText = "Microsoft Connect Test";

    public static async Task<DiagnosticsReport> RunAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var f = new DiagnosticFacts();
        progress?.Report("Checking adapters…");
        var nics = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .ToList();
        f.AnyAdapterUp = nics.Count > 0;
        var withGateway = nics.Select(n => (Nic: n, Props: n.GetIPProperties()))
            .Where(x => x.Props.GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any)))
            .ToList();
        var primary = withGateway.FirstOrDefault();
        var all = nics.SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(u => u.Address)).ToList();
        f.HasUsableAddress = all.Any(a => a.AddressFamily == AddressFamily.InterNetwork && !IsAutoconfig(a) && !IPAddress.IsLoopback(a))
                             || all.Any(a => a.AddressFamily == AddressFamily.InterNetworkV6 && !a.IsIPv6LinkLocal && !IPAddress.IsLoopback(a));
        f.OnlyAutoconfigAddress = !f.HasUsableAddress && all.Any(IsAutoconfig);
        f.HasGateway = primary.Nic != null;
        if (primary.Nic != null)
        {
            f.ConnectionKind = primary.Nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "Ethernet";
            var gw = primary.Props.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                     ?? primary.Props.GatewayAddresses[0].Address;
            f.Gateway = gw.ToString();
            progress?.Report("Testing the router (gateway)…");
            f.GatewayStats = await LatencyProbe.MeasureAsync(gw, 10, 200, ct: ct);
        }

        if (f.HasUsableAddress && f.HasGateway)
        {
            progress?.Report("Testing the internet connection…");
            f.ExternalIcmp = await LatencyProbe.MeasureAsync(IPAddress.Parse("1.1.1.1"), 20, 200, ct: ct);
            foreach (var t in LatencyProbe.TcpTargets)
            {
                f.TcpTried++;
                if (await LatencyProbe.TcpConnectAsync(t, 2000, ct) != null) f.TcpOk++;
            }
            f.External = f.ExternalIcmp.AnyReply || f.TcpOk == 0
                ? f.ExternalIcmp
                : await LatencyProbe.MeasureAsync(IPAddress.Parse("1.1.1.1"), 15, 200, LatencyProbe.TcpTargets[0], ct: ct);

            progress?.Report("Testing DNS…");
            var resolved = await DnsProbe.SystemResolveAsync(["www.msftconnecttest.com", "www.microsoft.com"], ct);
            f.SystemDnsOk = resolved.Any(r => r.Ok);
            f.SystemDnsMs = resolved.Where(r => r.Ok).Select(r => r.Ms).DefaultIfEmpty().Min();
            if (f.SystemDnsMs == 0) f.SystemDnsMs = null;
            var configured = nics.SelectMany(n => n.GetIPProperties().DnsAddresses).Where(a => !a.IsIPv6SiteLocal && !a.IsIPv6LinkLocal).Distinct().Take(3).ToList();
            if (configured.Count > 0)
            {
                var ok = false;
                foreach (var server in configured) if ((await DnsProbe.QueryAsync(server, "www.microsoft.com", 2000, ct)).Ok) { ok = true; break; }
                f.ConfiguredDnsOk = ok;
            }
            if (f.SystemDnsOk == false || f.ConfiguredDnsOk == false)
                f.PublicDnsOk = (await DnsProbe.QueryAsync(IPAddress.Parse("1.1.1.1"), "www.microsoft.com", 2000, ct)).Ok
                                || (await DnsProbe.QueryAsync(IPAddress.Parse("8.8.8.8"), "www.microsoft.com", 2000, ct)).Ok;

            if (f.SystemDnsOk == true)
            {
                progress?.Report("Testing web access…");
                (f.HttpOk, f.CaptivePortal) = await HttpCheckAsync(ct);
            }
        }
        var verdict = DiagnosticClassifier.Classify(f);
        Log.Info($"Network diagnostics: {verdict.Area} - {verdict.Headline}");
        return new DiagnosticsReport(f, verdict, DateTime.Now);
    }

    private static bool IsAutoconfig(IPAddress a)
    {
        if (a.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = a.GetAddressBytes();
        return b[0] == 169 && b[1] == 254;
    }

    /// <summary>Windows' own connectivity check: a fixed text file over HTTP. Anything else means a sign-in page or proxy.</summary>
    private static async Task<(bool? Ok, bool Portal)> HttpCheckAsync(CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(6) };
            using var response = await http.GetAsync(ConnectTestUrl, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            var ok = response.IsSuccessStatusCode && text.Trim() == ConnectTestText;
            return (ok, !ok);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return (false, false);
        }
    }
}

/// <summary>Path MTU: display and validation only. Amethyst never changes the MTU.</summary>
public static class PathMtu
{
    /// <summary>
    /// Finds the largest packet that reaches <paramref name="target"/> without fragmenting, by binary search with the
    /// don't-fragment flag. Null when the target doesn't answer ping at all (then nothing can be concluded).
    /// </summary>
    public static async Task<int?> ProbeAsync(IPAddress target, CancellationToken ct = default)
    {
        if (target.AddressFamily != AddressFamily.InterNetwork) return null;
        using var ping = new Ping();
        async Task<bool> Fits(int payload)
        {
            try
            {
                var r = await ping.SendPingAsync(target, TimeSpan.FromMilliseconds(1500), new byte[payload], new PingOptions(64, true), ct);
                return r.Status == IPStatus.Success;
            }
            catch (PingException) { return false; }
        }
        if (!await Fits(32)) return null;
        int lo = 548, hi = 1472; // IPv4 MTU 576..1500 minus 28 bytes of IP and ICMP headers
        if (await Fits(hi)) return hi + 28;
        if (!await Fits(lo)) return null;
        while (lo < hi - 1)
        {
            var mid = (lo + hi) / 2;
            if (await Fits(mid)) lo = mid; else hi = mid;
        }
        return lo + 28;
    }

    /// <summary>Explains an interface MTU and a measured path MTU. Returns a level and the text.</summary>
    public static (FindingLevel Level, string Text) Evaluate(int? interfaceMtu, int? pathMtu, bool ipv6 = false)
    {
        var min = ipv6 ? 1280 : 576;
        if (interfaceMtu == null) return (FindingLevel.Info, "No MTU reported for this interface.");
        if (interfaceMtu < min) return (FindingLevel.Problem, $"The interface MTU ({interfaceMtu}) is below the minimum {min} for {(ipv6 ? "IPv6" : "IPv4")}. Something has set it wrongly; Windows' default is 1500.");
        if (interfaceMtu > 1500 && interfaceMtu < 9000 && pathMtu is <= 1500)
            return (FindingLevel.Warning, $"The interface MTU is {interfaceMtu} (jumbo) but the path to the internet carries {pathMtu}. That's normal if jumbo frames are on for a LAN; internet traffic still uses 1500 or less.");
        if (pathMtu == null) return (FindingLevel.Info, $"Interface MTU {interfaceMtu}. The path MTU couldn't be measured because the test server doesn't answer ping.");
        if (pathMtu < interfaceMtu)
            return (FindingLevel.Info, $"Interface MTU {interfaceMtu}; the path to the internet carries {pathMtu} (typical for PPPoE: 1492, or VPNs and tunnels). Windows discovers this automatically (path MTU discovery), so no change is needed unless large transfers stall.");
        return (FindingLevel.Ok, $"Interface MTU {interfaceMtu} matches the path ({pathMtu}). No change needed.");
    }
}
