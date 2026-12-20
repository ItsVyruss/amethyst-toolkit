using System.Text.Json;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Network;

/// <summary>
/// The real system: reads through the NetAdapter/NetTCPIP/DnsClient cmdlets, CIM and the WLAN and power APIs, and
/// writes through the same supported interfaces (Set-NetAdapterAdvancedProperty, netsh, Set-DnsClientServerAddress,
/// Set-NetConnectionProfile, the power API). No undocumented registry values are written.
/// Every value placed in a script has been validated against what Windows reported, and is quoted as well.
/// </summary>
public sealed class WindowsNetworkSystem : INetworkSystem
{
    public static readonly WindowsNetworkSystem Instance = new();

    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(60), WriteTimeout = TimeSpan.FromSeconds(90);

    internal const string SnapshotScript = """
        $ErrorActionPreference = 'SilentlyContinue'
        function L($x) { ,[string[]]@($x | Where-Object { $_ -ne $null -and "$_" -ne '' } | ForEach-Object { "$_" }) }
        function D($x) { if ($x) { ([datetime]$x).ToString('o') } else { $null } }
        $warn = @()
        $t = Get-NetTCPSetting -SettingName Internet
        $o = Get-NetOffloadGlobalSetting
        if (-not $t) { $warn += 'TCP settings could not be read.' }
        $pmCmd = Get-Command Set-NetAdapterPowerManagement
        $list = @()
        foreach ($a in @(Get-NetAdapter -Physical)) {
          $i = $a.ifIndex; $g = "$($a.InterfaceGuid)"
          $props = @(Get-NetAdapterAdvancedProperty -Name $a.Name | Where-Object { $_.RegistryKeyword } | ForEach-Object {
            [ordered]@{ k = "$($_.RegistryKeyword)"; n = "$($_.DisplayName)"; dv = $_.DisplayValue; v = (@($_.RegistryValue) -join ',');
              vr = (L $_.ValidRegistryValues); vd = (L $_.ValidDisplayValues); def = "$($_.DefaultRegistryValue)";
              min = $_.NumericParameterMinValue; max = $_.NumericParameterMaxValue; step = $_.NumericParameterStepValue }
          })
          $pm = Get-NetAdapterPowerManagement -Name $a.Name
          $bind = Get-NetAdapterBinding -Name $a.Name -ComponentID ms_tcpip6
          $if4 = Get-NetIPInterface -InterfaceIndex $i -AddressFamily IPv4 -PolicyStore ActiveStore
          $if6 = Get-NetIPInterface -InterfaceIndex $i -AddressFamily IPv6 -PolicyStore ActiveStore
          $addr = @(Get-NetIPAddress -InterfaceIndex $i -PolicyStore ActiveStore)
          $r4 = @(Get-NetRoute -InterfaceIndex $i -DestinationPrefix '0.0.0.0/0' -PolicyStore ActiveStore)
          $r6 = @(Get-NetRoute -InterfaceIndex $i -DestinationPrefix '::/0' -PolicyStore ActiveStore)
          $s4 = (Get-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\$g" -Name NameServer).NameServer
          $s6 = (Get-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces\$g" -Name NameServer).NameServer
          $cp = Get-NetConnectionProfile -InterfaceIndex $i | Select-Object -First 1
          $cfg = Get-CimInstance Win32_NetworkAdapterConfiguration -Filter "InterfaceIndex=$i"
          $st = Get-NetAdapterStatistics -Name $a.Name
          $list += [ordered]@{
            name = $a.Name; description = $a.InterfaceDescription; guid = $g; ifIndex = $i; status = "$($a.Status)";
            ndis = [int]$a.NdisPhysicalMedium; media = "$($a.PhysicalMediaType)"; speed = [long]$a.ReceiveLinkSpeed; fullDuplex = $a.FullDuplex;
            mac = $a.MacAddress; driverVersion = $a.DriverVersion; driverProvider = $a.DriverProvider; driverDate = "$($a.DriverDate)";
            props = $props;
            powerOff = $(if ($pm) { "$($pm.AllowComputerToTurnOffDevice)" } else { 'Unsupported' });
            ipv6 = $(if ($bind) { [bool]$bind.Enabled } else { $null });
            ipv4 = (L ($addr | Where-Object AddressFamily -eq 'IPv4' | ForEach-Object { "$($_.IPAddress)/$($_.PrefixLength)" }));
            ipv6Addr = (L ($addr | Where-Object AddressFamily -eq 'IPv6' | ForEach-Object { "$($_.IPAddress)/$($_.PrefixLength)" }));
            gw4 = (L ($r4 | ForEach-Object NextHop)); gw6 = (L ($r6 | ForEach-Object NextHop));
            dns4 = (L (Get-DnsClientServerAddress -InterfaceIndex $i -AddressFamily IPv4).ServerAddresses);
            dns6 = (L (Get-DnsClientServerAddress -InterfaceIndex $i -AddressFamily IPv6).ServerAddresses);
            dns4Static = "$s4"; dns6Static = "$s6";
            mtu4 = $(if ($if4) { [int]$if4.NlMtu } else { $null }); mtu6 = $(if ($if6) { [int]$if6.NlMtu } else { $null });
            dhcp = $(if ($if4) { "$($if4.Dhcp)" -eq 'Enabled' } else { $null });
            dhcpServer = $(if ($cfg) { $cfg.DHCPServer } else { $null });
            leaseObtained = $(if ($cfg) { D $cfg.DHCPLeaseObtained } else { $null }); leaseExpires = $(if ($cfg) { D $cfg.DHCPLeaseExpires } else { $null });
            category = $(if ($cp) { "$($cp.NetworkCategory)" } else { $null }); profile = $(if ($cp) { $cp.Name } else { $null });
            ip4Conn = $(if ($cp) { "$($cp.IPv4Connectivity)" } else { $null }); ip6Conn = $(if ($cp) { "$($cp.IPv6Connectivity)" } else { $null });
            rxPackets = [long]$st.ReceivedUnicastPackets; txPackets = [long]$st.SentUnicastPackets;
            rxErrors = [long]$st.ReceivedPacketErrors; rxDiscards = [long]$st.ReceivedDiscardedPackets;
            txErrors = [long]$st.OutboundPacketErrors; txDiscards = [long]$st.OutboundDiscardedPackets
          }
        }
        $out = [ordered]@{
          build = [Environment]::OSVersion.Version.Build
          canSetPowerOff = [bool]($pmCmd -and $pmCmd.Parameters.ContainsKey('AllowComputerToTurnOffDevice'))
          tcp = [ordered]@{ autoTuning = "$($t.AutoTuningLevelLocal)"; ecn = "$($t.EcnCapability)"; congestion = "$($t.CongestionProvider)"; rss = "$($o.ReceiveSideScaling)"; rsc = "$($o.ReceiveSegmentCoalescing)" }
          adapters = $list
          warnings = $warn
        }
        ConvertTo-Json -InputObject $out -Depth 6 -Compress
        """;

    public async Task<NetworkSnapshot> ReadAsync(CancellationToken ct)
    {
        var r = await ProcessRunner.PowerShellAsync(SnapshotScript, ReadTimeout, ct);
        if (r.TimedOut) throw new TimeoutException("Reading the network configuration took too long.");
        if (!r.Ok && string.IsNullOrWhiteSpace(r.Output)) throw new InvalidOperationException("Could not read the network configuration: " + r.Combined);
        var s = NetSnapshotParser.Parse(r.Output);
        foreach (var t in new[] { s.Tcp.AutoTuning, s.Tcp.Ecn, s.Tcp.CongestionProvider, s.Tcp.Rss, s.Tcp.Rsc })
            if (string.IsNullOrEmpty(t)) { s.Warnings.Add("Some TCP/IP settings could not be read."); break; }
        if (s.Tcp.AutoTuning == "") s.Tcp.AutoTuning = null;
        if (s.Tcp.Ecn == "") s.Tcp.Ecn = null;
        if (s.Tcp.CongestionProvider == "") s.Tcp.CongestionProvider = null;
        if (s.Tcp.Rss == "") s.Tcp.Rss = null;
        if (s.Tcp.Rsc == "") s.Tcp.Rsc = null;
        var (ac, dc) = NetNative.ReadWifiPower();
        s.WifiPowerAc = ac;
        s.WifiPowerDc = dc;
        return s;
    }

    /// <summary>A PowerShell single-quoted string literal.</summary>
    internal static string Q(string s) => "'" + s.Replace("'", "''") + "'";

    private static string FindAdapter(NetAdapterInfo a) =>
        $"$a = Get-NetAdapter -Physical | Where-Object {{ \"$($_.InterfaceGuid)\" -eq {Q(a.Guid)} }} | Select-Object -First 1\n" +
        "if (-not $a) { throw 'The adapter is no longer present.' }\n";

    private static async Task<ProcessResult> RunAsync(string script, CancellationToken ct)
    {
        var wrapped = "$ErrorActionPreference = 'Stop'\ntry {\n" + script + "\n} catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }";
        var r = await ProcessRunner.PowerShellAsync(wrapped, WriteTimeout, ct);
        if (r.TimedOut) throw new TimeoutException("Windows took too long to apply the change.");
        if (!r.Ok) throw new InvalidOperationException(string.IsNullOrWhiteSpace(r.Error) ? r.Combined : r.Error.Trim());
        return r;
    }

    public async Task<Dictionary<string, string?>> SetAdapterPropertiesAsync(NetAdapterInfo adapter, IReadOnlyList<(string Keyword, string Value)> values, CancellationToken ct)
    {
        var sb = new System.Text.StringBuilder(FindAdapter(adapter));
        sb.AppendLine("$r = [ordered]@{}");
        foreach (var (k, v) in values)
            sb.AppendLine($"try {{ Set-NetAdapterAdvancedProperty -Name $a.Name -RegistryKeyword {Q(k)} -RegistryValue {Q(v)} -NoRestart -ErrorAction Stop; $r[{Q(k)}] = $null }} catch {{ $r[{Q(k)}] = \"$($_.Exception.Message)\" }}");
        // One restart per adapter applies everything. A disabled adapter is left disabled: it picks the values up when enabled.
        sb.AppendLine("if (\"$($a.Status)\" -ne 'Disabled') { Restart-NetAdapter -Name $a.Name -Confirm:$false }");
        sb.AppendLine("ConvertTo-Json -InputObject $r -Compress");
        var r = await RunAsync(sb.ToString(), ct);
        var result = values.ToDictionary(v => v.Keyword, _ => (string?)null, StringComparer.OrdinalIgnoreCase);
        try
        {
            using var doc = JsonDocument.Parse(r.Output.Trim());
            foreach (var p in doc.RootElement.EnumerateObject())
                result[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null;
        }
        catch (JsonException)
        {
            Log.Warn("Unexpected output from Set-NetAdapterAdvancedProperty: " + r.Output);
        }
        return result;
    }

    public async Task SetTcpGlobalAsync(string key, string value, CancellationToken ct)
    {
        // netsh is Microsoft's documented interface for these globals on client Windows; values were checked against fixed lists.
        var args = key switch
        {
            "autotuning" when NetValues.AutoTuningLevels.Contains(value) => $"interface tcp set global autotuninglevel={value.ToLowerInvariant()}",
            "ecn" when NetValues.EcnValues.Contains(value) => $"interface tcp set global ecncapability={value.ToLowerInvariant()}",
            "congestion" when NetValues.CongestionProviders.Contains(value) => $"interface tcp set supplemental template=internet congestionprovider={value.ToLowerInvariant()}",
            _ => throw new ArgumentException("Unknown TCP setting."),
        };
        var r = await ProcessRunner.RunAsync("netsh.exe", args, WriteTimeout, ct: ct);
        if (!r.Ok) throw new InvalidOperationException("netsh: " + r.Combined);
    }

    public Task SetOffloadGlobalAsync(string key, string value, CancellationToken ct)
    {
        if (!NetValues.OnOff.Contains(value)) throw new ArgumentException("Unknown value.");
        var param = key switch { "rss" => "ReceiveSideScaling", "rsc" => "ReceiveSegmentCoalescing", _ => throw new ArgumentException("Unknown offload setting.") };
        return RunAsync($"Set-NetOffloadGlobalSetting -{param} {value}", ct);
    }

    public Task SetDnsAsync(NetAdapterInfo a, DnsConfig c, CancellationToken ct)
    {
        // Start from automatic for both families, then set whichever family has fixed servers. Set-DnsClientServerAddress
        // with only IPv4 or only IPv6 addresses changes just that family.
        var fixedList = (c.V4Auto ? [] : c.V4).Concat(c.V6Auto ? [] : c.V6).ToList();
        foreach (var s in c.V4) if (DnsConfig.Validate(s, System.Net.Sockets.AddressFamily.InterNetwork) is { } e) throw new ArgumentException(e);
        foreach (var s in c.V6) if (DnsConfig.Validate(s, System.Net.Sockets.AddressFamily.InterNetworkV6) is { } e) throw new ArgumentException(e);
        var script = FindAdapter(a) + "Set-DnsClientServerAddress -InterfaceIndex $a.ifIndex -ResetServerAddresses\n";
        if (fixedList.Count > 0) script += $"Set-DnsClientServerAddress -InterfaceIndex $a.ifIndex -ServerAddresses @({string.Join(",", fixedList.Select(Q))})\n";
        script += "Clear-DnsClientCache";
        return RunAsync(script, ct);
    }

    public Task SetConnectionCategoryAsync(NetAdapterInfo a, string category, CancellationToken ct)
    {
        if (!NetValues.Categories.Contains(category)) throw new ArgumentException("The profile must be Private or Public.");
        return RunAsync(FindAdapter(a) + $"Set-NetConnectionProfile -InterfaceIndex $a.ifIndex -NetworkCategory {category}", ct);
    }

    public Task SetIpv6BindingAsync(NetAdapterInfo a, bool enabled, CancellationToken ct) =>
        RunAsync(FindAdapter(a) + $"{(enabled ? "Enable" : "Disable")}-NetAdapterBinding -Name $a.Name -ComponentID ms_tcpip6", ct);

    public Task SetWifiPowerSavingAsync(bool ac, uint value, CancellationToken ct)
    {
        if (value > 3) throw new ArgumentOutOfRangeException(nameof(value));
        NetNative.WriteWifiPower(ac, value);
        return Task.CompletedTask;
    }

    public Task SetPowerOffAsync(NetAdapterInfo a, bool allowed, CancellationToken ct) =>
        RunAsync(FindAdapter(a) + $"Set-NetAdapterPowerManagement -Name $a.Name -AllowComputerToTurnOffDevice {(allowed ? "Enabled" : "Disabled")}", ct);
}
