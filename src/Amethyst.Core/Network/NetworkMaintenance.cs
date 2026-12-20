using System.Text.Json;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Network;

public sealed record StabilityEvents(int? WifiDisconnects, int? WifiRoams, int? NetworkDisconnects, int Days);

/// <summary>Read-only stability evidence from Windows' event logs.</summary>
public static class NetworkStability
{
    /// <summary>
    /// Counts disconnects over the last <paramref name="days"/> days: WLAN-AutoConfig 8003 (Wi-Fi disconnected) and
    /// 8001 (connected, which includes roams to another access point), and NetworkProfile 10001 (a network was lost).
    /// A count is null when the log can't be read.
    /// </summary>
    public static async Task<StabilityEvents> ReadEventsAsync(int days = 7, CancellationToken ct = default)
    {
        var script = $$"""
            $ErrorActionPreference = 'SilentlyContinue'
            $since = (Get-Date).AddDays(-{{days}})
            function C($log, $id) {
              try { @(Get-WinEvent -FilterHashtable @{ LogName = $log; Id = $id; StartTime = $since } -ErrorAction Stop).Count }
              catch { if ($_.FullyQualifiedErrorId -like 'NoMatchingEventsFound*') { 0 } else { $null } }
            }
            [ordered]@{
              wifiDisconnects = (C 'Microsoft-Windows-WLAN-AutoConfig/Operational' 8003)
              wifiConnects = (C 'Microsoft-Windows-WLAN-AutoConfig/Operational' 8001)
              networkDisconnects = (C 'Microsoft-Windows-NetworkProfile/Operational' 10001)
            } | ConvertTo-Json -Compress
            """;
        var r = await ProcessRunner.PowerShellAsync(script, TimeSpan.FromSeconds(40), ct);
        try
        {
            using var doc = JsonDocument.Parse(r.Output.Trim());
            int? N(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
            return new StabilityEvents(N("wifiDisconnects"), N("wifiConnects"), N("networkDisconnects"), days);
        }
        catch (JsonException)
        {
            return new StabilityEvents(null, null, null, days);
        }
    }

    /// <summary>Plain-language checks of one adapter's current state, for the Stability page.</summary>
    public static List<DiagnosticFinding> Assess(NetAdapterInfo a, NetworkSnapshot s)
    {
        var list = new List<DiagnosticFinding>();
        if (!a.IsUp) { list.Add(new(FindingLevel.Info, "Not connected", $"Status: {a.Status}.")); return list; }

        var errors = a.RxErrors + a.TxErrors;
        var discards = a.RxDiscards + a.TxDiscards;
        var packets = Math.Max(1, a.RxPackets + a.TxPackets);
        if (errors > 0)
            list.Add(new(errors * 10000 / packets > 1 ? FindingLevel.Problem : FindingLevel.Warning, $"{errors:N0} packet errors since the adapter started",
                a.Kind == ConnectionKind.Ethernet ? "Errors on a wired link usually mean a damaged cable, a bad port or a duplex mismatch (a forced speed)." : "Errors on Wi-Fi usually come from weak signal or interference."));
        else list.Add(new(FindingLevel.Ok, "No packet errors", "The adapter has reported no transmit or receive errors."));
        if (discards > 0)
            list.Add(new(FindingLevel.Warning, $"{discards:N0} packets discarded",
                "Packets were dropped because buffers were full or the system was busy. Raising receive buffers (Adapter page) can help when this keeps growing under load."));

        var speed = a.Property("*SpeedDuplex");
        if (speed?.Value is { } sv && NetKnowledge.IsForcedSpeed(speed, sv))
            list.Add(new(FindingLevel.Warning, "Link speed is forced", $"Speed and duplex is set to {speed.DisplayFor(sv)} instead of Auto Negotiation. Unless you're working around a faulty cable, set it back to Auto Negotiation (Ethernet page)."));
        else if (a.Kind == ConnectionKind.Ethernet)
            list.Add(new(FindingLevel.Ok, "Link negotiated automatically", $"Connected at {NetAdapterInfo.FormatSpeed(a.LinkSpeedBps)}{(a.FullDuplex == false ? ", half duplex (check the cable and the switch port)" : "")}."));
        if (a.Kind == ConnectionKind.Ethernet && a.LinkSpeedBps is > 0 and < 1_000_000_000 && speed?.ValidDisplayValues.Any(v => v.Contains("Gbps", StringComparison.OrdinalIgnoreCase) || v.Contains("1000", StringComparison.Ordinal)) == true)
            list.Add(new(FindingLevel.Warning, $"Linked at only {NetAdapterInfo.FormatSpeed(a.LinkSpeedBps)}",
                "The adapter supports gigabit or faster. A 100 Mbps link usually means a damaged cable (gigabit needs all four pairs), an old switch port, or a forced speed."));

        var eee = a.Properties.FirstOrDefault(p => NetKnowledge.ForProperty(p)?.Id is "eee" or "greenEthernet" && p.Value == "1");
        if (eee != null && a.Kind == ConnectionKind.Ethernet)
            list.Add(new(FindingLevel.Info, $"{eee.DisplayName} is on", "If the link drops or stutters, try turning it off (Ethernet page)."));
        if (a.PowerOff == "Enabled")
            list.Add(new(FindingLevel.Info, "Windows may turn this adapter off to save power",
                "If the connection fails after sleep or idle, turn this off: Device Manager > " + a.Description + " > Power Management."));

        if (a.Dhcp == true && DateTime.TryParse(a.LeaseExpires, out var expires))
        {
            var left = expires - DateTime.Now;
            list.Add(left < TimeSpan.Zero
                ? new(FindingLevel.Warning, "DHCP lease has expired", "The address lease ran out without renewal. Renew it on the Reset and Recovery page; if it keeps happening, the router's DHCP server may be unreliable.")
                : new(FindingLevel.Ok, "DHCP lease valid", $"From {a.DhcpServer ?? "the router"}, renews automatically; expires {expires:g}."));
        }
        else if (a.Dhcp == false)
            list.Add(new(FindingLevel.Info, "Static IP address", "The address is set manually. It won't change, but it must match the router's network and stay outside its DHCP range."));
        return list;
    }
}

/// <summary>
/// Recovery commands. None of them ever runs automatically; each needs an explicit click and confirmation, and the
/// disruptive ones are recorded with the configuration in place beforehand.
/// </summary>
public static class NetworkCommands
{
    public const string FlushDns = "flushDns", RenewDhcp = "renewDhcp", RestartAdapter = "restartAdapter",
        ResetWinsock = "resetWinsock", ResetIp = "resetIp", ScanDevices = "scanDevices";

    public static readonly string[] Kinds = [FlushDns, RenewDhcp, RestartAdapter, ResetWinsock, ResetIp, ScanDevices];

    public static async Task<(TweakResult Result, string? RunId)> RunAsync(string kind, string? adapterGuid, CancellationToken ct)
    {
        string? runId = null;
        if (kind is ResetIp or ResetWinsock)
        {
            // Keep a record of the configuration these resets clear (static addresses and DNS especially).
            var snap = await WindowsNetworkSystem.Instance.ReadAsync(ct);
            NetworkBackupStore.EnsureBaseline(snap);
            var run = NetworkBackupStore.NewRun(NetRunKind.Reset, kind == ResetIp ? "TCP/IP stack reset" : "Winsock reset");
            foreach (var a in snap.Adapters.Where(a => a.Ipv4Addresses.Count > 0 || a.DnsV4Static))
                run.Notes.Add($"{a.Name} ({a.Description}): {(a.Dhcp == false ? "static" : "DHCP")} {string.Join(", ", a.Ipv4Addresses)}; gateway {string.Join(", ", a.Ipv4Gateways)}; DNS {a.Dns.Describe()}");
            run.Finished = DateTime.Now;
            NetworkBackupStore.Save(run);
            runId = run.Id;
        }

        ProcessResult r;
        switch (kind)
        {
            case FlushDns:
                r = await ProcessRunner.RunAsync("ipconfig.exe", "/flushdns", TimeSpan.FromSeconds(30), ct: ct);
                return (Result(kind, "DNS cache", r, "Cleared"), runId);
            case RenewDhcp:
            {
                var guid = RequireGuid(adapterGuid);
                r = await ProcessRunner.PowerShellAsync(
                    $"$a = Get-NetAdapter -Physical | Where-Object {{ \"$($_.InterfaceGuid)\" -eq '{guid}' }} | Select-Object -First 1; if (-not $a) {{ throw 'The adapter is no longer present.' }}; " +
                    "& ipconfig.exe /renew \"$($a.Name)\" | Out-Null; if ($LASTEXITCODE -ne 0) { throw \"ipconfig /renew failed ($LASTEXITCODE)\" }", TimeSpan.FromSeconds(90), ct);
                return (Result(kind, "DHCP lease", r, "Renewed"), runId);
            }
            case RestartAdapter:
            {
                var guid = RequireGuid(adapterGuid);
                r = await ProcessRunner.PowerShellAsync(
                    $"$ErrorActionPreference='Stop'; $a = Get-NetAdapter -Physical | Where-Object {{ \"$($_.InterfaceGuid)\" -eq '{guid}' }} | Select-Object -First 1; if (-not $a) {{ throw 'The adapter is no longer present.' }}; Restart-NetAdapter -Name $a.Name -Confirm:$false",
                    TimeSpan.FromSeconds(90), ct);
                return (Result(kind, "Adapter", r, "Restarted"), runId);
            }
            case ResetWinsock:
                r = await ProcessRunner.RunAsync("netsh.exe", "winsock reset", TimeSpan.FromSeconds(60), ct: ct);
                return (Result(kind, "Winsock catalog", r, "Reset. Restart the PC to finish."), runId);
            case ResetIp:
                r = await ProcessRunner.RunAsync("netsh.exe", "int ip reset", TimeSpan.FromSeconds(60), ct: ct);
                var r6 = await ProcessRunner.RunAsync("netsh.exe", "int ipv6 reset", TimeSpan.FromSeconds(60), ct: ct);
                return (Result(kind, "TCP/IP stack", r.Ok && r6.Ok ? r : (r.Ok ? r6 : r), "Reset. Restart the PC to finish; re-enter any static IP settings."), runId);
            case ScanDevices:
                r = await ProcessRunner.RunAsync("pnputil.exe", "/scan-devices", TimeSpan.FromSeconds(90), ct: ct);
                return (Result(kind, "Hardware scan", r, "Done. Missing adapters that Windows can see again are reinstalled."), runId);
            default:
                return (new TweakResult(kind, kind, false, "Unknown command"), runId);
        }
    }

    private static string RequireGuid(string? g) =>
        Guid.TryParse(g, out var guid) ? guid.ToString("B").ToUpperInvariant() : throw new ArgumentException("No adapter given.");

    private static TweakResult Result(string id, string name, ProcessResult r, string ok) =>
        new(id, name, r.Ok, r.Ok ? ok : (r.TimedOut ? "Timed out" : r.Combined.Length > 0 ? r.Combined : $"Failed (exit code {r.ExitCode})"));
}
