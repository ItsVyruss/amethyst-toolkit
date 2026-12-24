using System.Net;
using System.Net.Sockets;

namespace Amethyst.Core.Network;

/// <param name="Name">The name that finally holds the addresses, or the name found for an address.</param>
public sealed record HostAnswer(string Asked, string Name, IReadOnlyList<IPAddress> Addresses, double Milliseconds);

/// <summary>Name to address and back, through Windows' own resolver (its cache, the hosts file, then the DNS servers).</summary>
public static class HostLookup
{
    public static async Task<HostAnswer> RunAsync(string host, CancellationToken ct = default)
    {
        if (RouteTrace.Validate(host) is { } problem) throw new ArgumentException(problem);
        host = host.Trim();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var entry = await Dns.GetHostEntryAsync(host, ct);
        return new(host, entry.HostName, entry.AddressList, sw.Elapsed.TotalMilliseconds);
    }

    /// <summary>The address to test, IPv4 first, as other tools do.</summary>
    public static async Task<IPAddress> AddressAsync(string host, CancellationToken ct = default)
    {
        var all = await Dns.GetHostAddressesAsync(host.Trim(), ct);
        return all.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? all.FirstOrDefault() ?? throw new SocketException((int)SocketError.NoData);
    }

    public static string Describe(HostAnswer a)
    {
        if (IPAddress.TryParse(a.Asked, out _)) return a.Name == a.Asked ? $"{a.Asked} has no name." : $"{a.Asked} is {a.Name}.";
        string Of(AddressFamily f, string label) => string.Join(", ", a.Addresses.Where(x => x.AddressFamily == f)) is { Length: > 0 } s ? $"\n{label}: {s}" : "";
        var alias = a.Name.TrimEnd('.').Equals(a.Asked.TrimEnd('.'), StringComparison.OrdinalIgnoreCase) ? "" : $"\nPoints to: {a.Name}";
        return $"Answered in {a.Milliseconds:0} ms. An answer Windows still had cached comes back almost at once.{alias}{Of(AddressFamily.InterNetwork, "IPv4")}{Of(AddressFamily.InterNetworkV6, "IPv6")}";
    }

    public static string Explain(SocketException ex, string host) => ex.SocketErrorCode switch
    {
        SocketError.HostNotFound => $"{host} doesn't exist, or this PC has no working DNS server. If a well-known name fails too, check the DNS page.",
        SocketError.NoData => $"{host} exists but has no address.",
        SocketError.TryAgain => "The DNS server didn't answer. Check the connection, or try another server on the DNS page.",
        _ => $"The lookup failed: {ex.Message}",
    };
}
