using System.Text.Json;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Network;

public sealed record DnsCacheEntry(string Name, string Type, string Data, int SecondsLeft, bool Found);

/// <summary>Windows' cache of recent name lookups, read with its own Get-DnsClientCache command. Read-only and never stored.</summary>
public static class DnsCache
{
    public static async Task<List<DnsCacheEntry>> ReadAsync(CancellationToken ct = default)
    {
        var r = await ProcessRunner.PowerShellAsync(
            "ConvertTo-Json -Compress -InputObject @(Get-DnsClientCache | ForEach-Object { [pscustomobject]@{ n = $_.Entry; t = [int]$_.Type; d = [string]$_.Data; l = [long]$_.TimeToLive; s = [int]$_.Status } })",
            TimeSpan.FromSeconds(30), ct);
        if (!r.Ok) throw new InvalidOperationException("Windows couldn't list the DNS cache. " + r.Error.Trim());
        return Parse(r.Output);
    }

    public static List<DnsCacheEntry> Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray().Select(e => new DnsCacheEntry(
                e.GetProperty("n").GetString() ?? "", TypeName(e.GetProperty("t").GetInt32()), e.GetProperty("d").GetString() ?? "",
                (int)Math.Clamp(e.GetProperty("l").GetInt64(), 0, int.MaxValue), e.GetProperty("s").GetInt32() == 0))
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Type, StringComparer.Ordinal).ToList();
    }

    private static string TypeName(int t) => t switch { 1 => "A", 2 => "NS", 5 => "CNAME", 12 => "PTR", 15 => "MX", 16 => "TXT", 28 => "AAAA", 33 => "SRV", 65 => "HTTPS", _ => "Type " + t };
}
