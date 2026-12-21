using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Amethyst.Core.Network;

/// <param name="Address">Null when nothing answered at this distance.</param>
public sealed record RouteHop(int Number, IPAddress? Address, double? BestMs, int Sent, int Answered, bool IsTarget);

/// <summary>Finds the routers between this PC and a host, like tracert: pings with a growing hop limit.</summary>
public static class RouteTrace
{
    public const int MaxHops = 30;

    /// <summary>Accepts a host name or address and nothing else (no URL, port or options).</summary>
    public static string? Validate(string host)
    {
        host = host.Trim();
        if (host.Length is 0 or > 253) return "Enter a host name or IP address.";
        return Uri.CheckHostName(host) == UriHostNameType.Unknown ? "That isn't a valid host name or IP address." : null;
    }

    public static async Task<List<RouteHop>> RunAsync(string host, IProgress<RouteHop>? progress = null, int probes = 3, int timeoutMs = 1000, CancellationToken ct = default)
    {
        if (Validate(host) is { } problem) throw new ArgumentException(problem);
        var addresses = await Dns.GetHostAddressesAsync(host.Trim(), ct);
        var target = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses.FirstOrDefault()
            ?? throw new InvalidOperationException("The name has no address.");
        var hops = new List<RouteHop>();
        var silent = 0;
        using var ping = new Ping();
        for (var ttl = 1; ttl <= MaxHops; ttl++)
        {
            IPAddress? from = null;
            double? best = null;
            int answered = 0;
            var reached = false;
            for (var i = 0; i < probes; i++)
            {
                ct.ThrowIfCancellationRequested();
                // RoundtripTime is only filled in for the target itself, so time every probe.
                var sw = Stopwatch.StartNew();
                var reply = await ping.SendPingAsync(target, TimeSpan.FromMilliseconds(timeoutMs), new byte[32], new PingOptions(ttl, true), ct);
                if (reply.Status is not (IPStatus.Success or IPStatus.TtlExpired or IPStatus.TimeExceeded)) continue;
                var ms = sw.Elapsed.TotalMilliseconds;
                answered++;
                from ??= reply.Address;
                best = best is { } b ? Math.Min(b, ms) : ms;
                reached |= reply.Status == IPStatus.Success;
            }
            var hop = new RouteHop(ttl, from, best, probes, answered, reached);
            hops.Add(hop);
            progress?.Report(hop);
            if (reached) break;
            // Many hosts drop pings: stop after a run of silence instead of waiting out all 30 hops.
            silent = answered == 0 ? silent + 1 : 0;
            if (silent == 6) break;
        }
        return hops;
    }

    public static string Summary(IReadOnlyList<RouteHop> hops, string host)
    {
        var last = hops.LastOrDefault(h => h.Address != null);
        if (hops.Count > 0 && hops[^1].IsTarget) return $"Reached {host} in {hops.Count} hops, {hops[^1].BestMs:0} ms.";
        return last == null ? "No router answered. Pings may be blocked on this network."
            : $"The last answer came from hop {last.Number} ({last.Address}). {host} or something before it ignores pings; that alone doesn't mean the connection is broken.";
    }
}
