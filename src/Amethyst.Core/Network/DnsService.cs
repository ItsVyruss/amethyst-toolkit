using System.Net;
using System.Text.Json;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Network;

public sealed record NetworkAdapter(int InterfaceIndex, string Name, string Description, string Status, List<string> DnsServers, bool DhcpDns);

public sealed record DnsPreset(string Id, string Name, string[] Servers, string Note);

public static class DnsService
{
    public static readonly DnsPreset[] Presets =
    [
        new("auto", "Automatic (DHCP)", [], "Use the DNS servers your router or ISP provides."),
        new("cloudflare", "Cloudflare", ["1.1.1.1", "1.0.0.1"], "Fast, privacy-focused. No filtering."),
        new("quad9", "Quad9", ["9.9.9.9", "149.112.112.112"], "Blocks known malicious domains."),
        new("google", "Google", ["8.8.8.8", "8.8.4.4"], "Widely used public resolver."),
    ];

    public static async Task<List<NetworkAdapter>> ListAsync()
    {
        const string script = """
            $out = foreach ($a in Get-NetAdapter -Physical -ErrorAction SilentlyContinue) {
              $dns = (Get-DnsClientServerAddress -InterfaceIndex $a.ifIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue).ServerAddresses
              $static = (Get-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\$($a.InterfaceGuid)" -Name NameServer -ErrorAction SilentlyContinue).NameServer
              [pscustomobject]@{ Index = $a.ifIndex; Name = $a.Name; Description = $a.InterfaceDescription; Status = "$($a.Status)"; Dns = @($dns); Dhcp = [string]::IsNullOrWhiteSpace($static) }
            }
            ConvertTo-Json -InputObject @($out) -Compress
            """;
        var r = await ProcessRunner.PowerShellAsync(script, TimeSpan.FromSeconds(30));
        if (!r.Ok) throw new InvalidOperationException("Could not read network adapters: " + r.Combined);
        var list = new List<NetworkAdapter>();
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(r.Output) ? "[]" : r.Output);
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var dns = e.GetProperty("Dns").ValueKind == JsonValueKind.Array
                ? e.GetProperty("Dns").EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
                : [];
            list.Add(new(e.GetProperty("Index").GetInt32(), e.GetProperty("Name").GetString() ?? "",
                e.GetProperty("Description").GetString() ?? "", e.GetProperty("Status").GetString() ?? "", dns, e.GetProperty("Dhcp").GetBoolean()));
        }
        return list;
    }

    /// <summary>Sets IPv4 DNS servers for one adapter (administrator). An empty list resets to DHCP.</summary>
    public static async Task SetAsync(int interfaceIndex, IReadOnlyList<string> servers)
    {
        foreach (var s in servers)
            if (!IPAddress.TryParse(s, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                throw new ArgumentException($"'{s}' is not a valid IPv4 address.");
        var script = servers.Count == 0
            ? $"Set-DnsClientServerAddress -InterfaceIndex {interfaceIndex} -ResetServerAddresses -ErrorAction Stop"
            : $"Set-DnsClientServerAddress -InterfaceIndex {interfaceIndex} -ServerAddresses {string.Join(",", servers.Select(s => $"'{s}'"))} -ErrorAction Stop";
        var r = await ProcessRunner.PowerShellAsync(script + "; Clear-DnsClientCache", TimeSpan.FromSeconds(30));
        if (!r.Ok) throw new InvalidOperationException("Windows rejected the DNS change: " + r.Combined);
    }
}
