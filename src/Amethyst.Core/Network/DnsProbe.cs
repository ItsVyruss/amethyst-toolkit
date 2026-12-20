using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Amethyst.Core.Network;

public sealed record DnsQueryResult(bool Answered, int ResponseCode, int Answers, double? Milliseconds, string? Error)
{
    /// <summary>NOERROR or NXDOMAIN: the server answered properly, whatever the answer.</summary>
    public bool Ok => Answered && ResponseCode is 0 or 3;
}

public sealed record DnsServerTiming(string Server, string Label, LatencyStats Stats, int Failures);

/// <summary>
/// Sends standard DNS queries straight to a server over UDP and times the answer, bypassing Windows' cache, so
/// resolvers can be compared fairly. Read-only: nothing is configured.
/// </summary>
public static class DnsProbe
{
    public static readonly string[] TestNames = ["www.microsoft.com", "www.google.com", "www.cloudflare.com", "www.amazon.com"];

    /// <summary>Builds a recursive query for <paramref name="name"/> (type A = 1, AAAA = 28).</summary>
    public static byte[] BuildQuery(ushort id, string name, ushort type = 1)
    {
        var labels = name.TrimEnd('.').Split('.');
        if (labels.Any(l => l.Length is 0 or > 63) || name.Length > 253) throw new ArgumentException($"'{name}' is not a valid host name.");
        var buffer = new List<byte>(32 + name.Length);
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(header, id);
        BinaryPrimitives.WriteUInt16BigEndian(header[2..], 0x0100); // standard query, recursion desired
        BinaryPrimitives.WriteUInt16BigEndian(header[4..], 1);      // one question
        buffer.AddRange(header.ToArray());
        foreach (var label in labels)
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            buffer.Add((byte)bytes.Length);
            buffer.AddRange(bytes);
        }
        buffer.Add(0);
        buffer.Add((byte)(type >> 8)); buffer.Add((byte)type);
        buffer.Add(0); buffer.Add(1); // class IN
        return buffer.ToArray();
    }

    /// <summary>Reads the header of a response. Returns null when it isn't a response to query <paramref name="id"/>.</summary>
    public static (int ResponseCode, int Answers)? ParseResponse(ReadOnlySpan<byte> data, ushort id)
    {
        if (data.Length < 12) return null;
        if (BinaryPrimitives.ReadUInt16BigEndian(data) != id) return null;
        var flags = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
        if ((flags & 0x8000) == 0) return null; // not a response
        return (flags & 0x000F, BinaryPrimitives.ReadUInt16BigEndian(data[6..]));
    }

    public static async Task<DnsQueryResult> QueryAsync(IPAddress server, string name, int timeoutMs = 2000, CancellationToken ct = default)
    {
        var id = (ushort)Random.Shared.Next(1, 65535);
        var query = BuildQuery(id, name);
        using var udp = new UdpClient(server.AddressFamily);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        var sw = Stopwatch.StartNew();
        try
        {
            udp.Connect(server, 53);
            await udp.SendAsync(query, cts.Token);
            while (true)
            {
                var r = await udp.ReceiveAsync(cts.Token);
                if (ParseResponse(r.Buffer, id) is { } parsed)
                    return new DnsQueryResult(true, parsed.ResponseCode, parsed.Answers, sw.Elapsed.TotalMilliseconds, null);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new DnsQueryResult(false, -1, 0, null, "No answer in time");
        }
        catch (SocketException ex)
        {
            return new DnsQueryResult(false, -1, 0, null, ex.Message);
        }
    }

    /// <summary>Times a server over several names and rounds. The first round warms the resolver's own cache, so it's discarded.</summary>
    public static async Task<DnsServerTiming> TimeServerAsync(string server, string label, int rounds = 3, CancellationToken ct = default)
    {
        if (!IPAddress.TryParse(server, out var ip)) return new DnsServerTiming(server, label, LatencyStats.From([], ProbeMethod.Tcp), 1);
        var samples = new List<double?>();
        var failures = 0;
        for (var round = 0; round <= rounds; round++)
            foreach (var name in TestNames)
            {
                var r = await QueryAsync(ip, name, 2000, ct);
                if (round == 0) continue;
                samples.Add(r.Ok ? r.Milliseconds : null);
                if (!r.Ok) failures++;
            }
        return new DnsServerTiming(server, label, LatencyStats.From(samples, ProbeMethod.Tcp), failures);
    }

    /// <summary>Resolves names through Windows' own resolver (cache, hosts file and configured servers), timing each.</summary>
    public static async Task<List<(string Name, bool Ok, double Ms, string Detail)>> SystemResolveAsync(IEnumerable<string> names, CancellationToken ct = default)
    {
        var list = new List<(string, bool, double, string)>();
        foreach (var name in names)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var addresses = await Dns.GetHostAddressesAsync(name, ct);
                list.Add((name, addresses.Length > 0, sw.Elapsed.TotalMilliseconds, string.Join(", ", addresses.Take(2).Select(a => a.ToString()))));
            }
            catch (SocketException ex)
            {
                list.Add((name, false, sw.Elapsed.TotalMilliseconds, ex.Message));
            }
        }
        return list;
    }
}
