using System.Net;
using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Network;

namespace Amethyst.App.Pages.Network;

/// <summary>Network stability: adapter power management, link negotiation, errors, DHCP, DNS reliability and Wi-Fi disconnects.</summary>
public sealed class NetStabilityPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _body;

    public NetStabilityPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Network Stability",
            "Checks for what causes drops and dropouts: power saving, link negotiation, packet errors, DHCP, DNS reliability and Wi-Fi disconnects. Read-only; each finding says where to fix it.");
        _body = body;
        actions.Children.Add(Layout.Button("Refresh", "Secondary", async (_, _) => await LoadAsync(true), "Read everything again", "\uE72C"));
        actions.Children.Add(Layout.Button("Apply Maximum Stability…", "Primary", (_, _) => _main.Navigate("netprofiles"), "Preview the Maximum Stability profile"));
        Content = root;
        Loaded += async (_, _) => await LoadAsync(false);
    }

    private async Task LoadAsync(bool refresh)
    {
        _body.Children.Clear();
        _body.Children.Add(NetUi.Loading());
        NetworkSnapshot s;
        try { s = await NetUi.SnapshotAsync(refresh); }
        catch (Exception ex) { _body.Children.Clear(); _body.Children.Add(NetUi.Error("The network adapters couldn't be read.", ex, () => LoadAsync(true))); return; }
        _body.Children.Clear();

        var adapters = s.Adapters.Where(a => a.Kind != ConnectionKind.Other).OrderByDescending(a => a.IsUp).ToList();
        if (adapters.Count == 0) _body.Children.Add(Layout.Empty("No Ethernet or Wi-Fi adapter was found.", "\uE839"));
        var first = true;
        foreach (var a in adapters)
        {
            _body.Children.Add(Layout.Section($"{a.Label} · {a.Description}", first ? 0 : Layout.SectionGap));
            first = false;
            var findings = NetworkStability.Assess(a, s);
            if (a.Kind == ConnectionKind.WiFi && s.WifiPowerAc is > 0)
                findings.Add(new(FindingLevel.Info, $"Wireless power saving when plugged in: {NetValues.WifiPowerLabels[Math.Min(3, (int)s.WifiPowerAc.Value)]}",
                    "Power saving lets the radio doze between beacons, which shows up as latency spikes. Maximum Performance (Wi-Fi page) keeps it awake."));
            if (a.Kind == ConnectionKind.WiFi && a.Properties.FirstOrDefault(p => NetKnowledge.ForProperty(p)?.Id == "roaming") is { } roam)
                findings.Add(new(FindingLevel.Info, $"Roaming aggressiveness: {roam.DisplayFor(roam.Value)}",
                    "With one access point, a lower setting avoids needless scans (latency spikes). With mesh or several access points, keep it at the default or higher."));
            _body.Children.Add(NetUi.Findings(findings));
        }

        _body.Children.Add(Layout.Section("Disconnects in the last 7 days"));
        var events = new StackPanel();
        events.Children.Add(Layout.Muted("Reading Windows' event logs…", 12));
        _body.Children.Add(events);
        _ = FillEventsAsync(events, s);

        _body.Children.Add(Layout.Section("DNS reliability"));
        _body.Children.Add(Layout.Muted("Sends 20 queries to each DNS server this PC uses and counts failures. Occasional failures cause 'site can't be reached' errors that look like a dropped connection.", 12));
        var dnsOut = new StackPanel();
        Button? dnsButton = null;
        dnsButton = Layout.Button("Test DNS reliability", "Secondary", async (_, _) =>
        {
            dnsButton!.IsEnabled = false;
            dnsOut.Children.Clear();
            dnsOut.Children.Add(NetUi.Loading("Querying…"));
            try
            {
                var servers = s.Adapters.Where(a => a.IsUp).SelectMany(a => a.DnsV4.Concat(a.DnsV6)).Distinct().Take(4).ToList();
                var findings = new List<DiagnosticFinding>();
                foreach (var server in servers)
                {
                    if (!IPAddress.TryParse(server, out var ip)) continue;
                    int fail = 0; var times = new List<double?>();
                    for (var i = 0; i < 20; i++)
                    {
                        var r = await DnsProbe.QueryAsync(ip, DnsProbe.TestNames[i % DnsProbe.TestNames.Length], 2000);
                        times.Add(r.Ok ? r.Milliseconds : null);
                        if (!r.Ok) fail++;
                    }
                    var st = LatencyStats.From(times, ProbeMethod.Tcp);
                    findings.Add(new(fail == 0 ? FindingLevel.Ok : fail <= 1 ? FindingLevel.Warning : FindingLevel.Problem,
                        $"{server}: {20 - fail} of 20 answered", st.AnyReply ? $"median {NetUi.Ms(st.Median)}, slowest {NetUi.Ms(st.Max)}" : "No answers."));
                }
                dnsOut.Children.Clear();
                if (findings.Count == 0) dnsOut.Children.Add(Layout.Muted("No DNS servers are configured on connected adapters.", 12));
                else
                {
                    dnsOut.Children.Add(NetUi.Findings(findings));
                    if (findings.Any(f => f.Level != FindingLevel.Ok))
                        dnsOut.Children.Add(Layout.Muted("If a server misses queries, try another resolver on the DNS page and test again.", 11.5));
                }
            }
            catch (Exception ex) { dnsOut.Children.Clear(); dnsOut.Children.Add(NetUi.Error("The test failed", ex)); }
            finally { dnsButton.IsEnabled = true; }
        });
        dnsButton.HorizontalAlignment = HorizontalAlignment.Left;
        dnsButton.Margin = new Thickness(0, 10, 0, 10);
        _body.Children.Add(dnsButton);
        _body.Children.Add(dnsOut);
    }

    private static async Task FillEventsAsync(StackPanel into, NetworkSnapshot s)
    {
        var e = await NetworkStability.ReadEventsAsync(7);
        into.Children.Clear();
        var findings = new List<DiagnosticFinding>();
        if (e.NetworkDisconnects is { } n)
            findings.Add(new(n > 20 ? FindingLevel.Warning : FindingLevel.Ok, $"{n} network disconnect{(n == 1 ? "" : "s")}",
                "Every time Windows lost a network (cable unplugged, Wi-Fi dropped, adapter restarted, sleep). Changes Amethyst applies restart the adapter and count here too."));
        if (s.HasWifi && e.WifiDisconnects is { } w)
            findings.Add(new(w > 20 ? FindingLevel.Warning : FindingLevel.Ok, $"{w} Wi-Fi disconnect{(w == 1 ? "" : "s")}, {e.WifiRoams ?? 0} Wi-Fi connections",
                "Connections include roams between access points. Many disconnects without sleep or moving around point to weak signal, interference or adapter power saving."));
        if (findings.Count == 0) into.Children.Add(Layout.Muted("The event logs couldn't be read.", 12));
        else into.Children.Add(NetUi.Findings(findings));
    }
}
