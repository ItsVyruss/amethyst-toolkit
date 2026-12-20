using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Amethyst.Core.Network;

public enum ProbeMethod { Icmp, Tcp }

/// <summary>Round-trip statistics from a series of samples. A null sample is a lost packet or failed connection.</summary>
public sealed record LatencyStats(int Sent, int Received, double? Min, double? Avg, double? Max, double? Median, double? Jitter, ProbeMethod Method)
{
    public double LossPercent => Sent == 0 ? 0 : 100.0 * (Sent - Received) / Sent;
    public bool AnyReply => Received > 0;

    public static LatencyStats From(IReadOnlyList<double?> samples, ProbeMethod method)
    {
        var ok = samples.Where(s => s != null).Select(s => s!.Value).ToList();
        if (ok.Count == 0) return new LatencyStats(samples.Count, 0, null, null, null, null, null, method);
        var sorted = ok.OrderBy(x => x).ToList();
        var median = sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
        // Jitter: mean difference between consecutive successful samples (the RFC 3550 idea without smoothing).
        double? jitter = ok.Count < 2 ? null : ok.Zip(ok.Skip(1), (a, b) => Math.Abs(b - a)).Average();
        return new LatencyStats(samples.Count, ok.Count, sorted[0], ok.Average(), sorted[^1], median, jitter, method);
    }

    public string Describe() => !AnyReply
        ? $"no replies ({Method.ToString().ToUpperInvariant()})"
        : $"avg {Avg:0.0} ms · min {Min:0.0} · max {Max:0.0} · jitter {Jitter ?? 0:0.0} ms · loss {LossPercent:0.#}%";
}

public sealed record BufferbloatResult(LatencyStats Idle, LatencyStats? Download, LatencyStats? Upload, double? DownloadMbps, double? UploadMbps, string Grade, string Summary);

/// <summary>Measures latency with ICMP ping and, where ICMP is blocked, with TCP connection times. Runs only when asked.</summary>
public static class LatencyProbe
{
    public static readonly IPEndPoint[] TcpTargets =
    [
        new(IPAddress.Parse("1.1.1.1"), 443),
        new(IPAddress.Parse("8.8.8.8"), 443),
        new(IPAddress.Parse("9.9.9.9"), 443),
    ];

    /// <summary>One ICMP echo. Null when it timed out or was refused.</summary>
    public static async Task<double?> PingOnceAsync(IPAddress target, int timeoutMs = 1000, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var ping = new Ping();
        try
        {
            var reply = await ping.SendPingAsync(target, TimeSpan.FromMilliseconds(timeoutMs), new byte[32], null, ct);
            return reply.Status == IPStatus.Success ? reply.RoundtripTime : null;
        }
        catch (PingException) { return null; }
    }

    /// <summary>Time to complete a TCP handshake, in ms. Null on failure. A fallback for networks that block ICMP.</summary>
    public static async Task<double?> TcpConnectAsync(IPEndPoint target, int timeoutMs = 1500, CancellationToken ct = default)
    {
        using var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        var sw = Stopwatch.StartNew();
        try
        {
            await socket.ConnectAsync(target, cts.Token);
            return sw.Elapsed.TotalMilliseconds;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>
    /// <paramref name="count"/> samples to one target. ICMP first; if the first few pings all fail but a TCP connection
    /// works, switches to TCP so a firewall that drops ping isn't mistaken for a dead connection.
    /// </summary>
    public static async Task<LatencyStats> MeasureAsync(IPAddress target, int count, int intervalMs = 250, IPEndPoint? tcpFallback = null,
        IProgress<int>? progress = null, CancellationToken ct = default)
    {
        var samples = new List<double?>();
        var method = ProbeMethod.Icmp;
        for (var i = 0; i < count; i++)
        {
            var started = Stopwatch.StartNew();
            double? s;
            if (method == ProbeMethod.Icmp)
            {
                s = await PingOnceAsync(target, 1000, ct);
                if (i == 2 && samples.All(x => x == null) && s == null && tcpFallback != null && await TcpConnectAsync(tcpFallback, 1500, ct) != null)
                {
                    method = ProbeMethod.Tcp;
                    samples.Clear();
                    i = -1;
                    continue;
                }
            }
            else s = await TcpConnectAsync(tcpFallback!, 1500, ct);
            samples.Add(s);
            progress?.Report(i + 1);
            var wait = intervalMs - (int)started.ElapsedMilliseconds;
            if (wait > 0 && i < count - 1) await Task.Delay(wait, ct);
        }
        return LatencyStats.From(samples, method);
    }

    /// <summary>Bufferbloat grade from how much average latency rises under load (thresholds as used by common bufferbloat tests).</summary>
    public static string Grade(double? idleAvg, double? loadedAvg)
    {
        if (idleAvg == null || loadedAvg == null) return "?";
        var rise = loadedAvg.Value - idleAvg.Value;
        return rise switch
        {
            < 5 => "A+",
            < 30 => "A",
            < 60 => "B",
            < 200 => "C",
            < 400 => "D",
            _ => "F",
        };
    }

    public static string GradeMeaning(string grade) => grade switch
    {
        "A+" or "A" => "Latency barely rises under load. Gaming and calls stay smooth while someone downloads.",
        "B" => "Latency rises somewhat under load. Usually fine; heavy downloads may cause some lag.",
        "C" or "D" => "Latency rises a lot under load (bufferbloat). Games and calls lag while the connection is busy. Enable SQM / Smart Queue Management (fq_codel or cake) on your router, set a little below your measured speed, to fix it. Windows settings can't fix this: the queue is in the router or modem.",
        "F" => "Severe bufferbloat: the connection is barely usable for real-time traffic while busy. Enable SQM on the router (see above).",
        _ => "The test could not measure latency.",
    };

    // ---------- Bufferbloat (latency under load) ----------

    /// <summary>Cloudflare's public speed-test endpoints. Used only for the explicit "latency under load" test.</summary>
    public const string DownloadUrl = "https://speed.cloudflare.com/__down?bytes=50000000";
    public const string UploadUrl = "https://speed.cloudflare.com/__up";

    public static async Task<BufferbloatResult> BufferbloatAsync(IPAddress target, int seconds = 8, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var fallback = TcpTargets[0];
        progress?.Report("Measuring idle latency…");
        var idle = await MeasureAsync(target, 12, 250, fallback, ct: ct);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(seconds + 20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AmethystToolkit/" + AppInfo.Version);

        progress?.Report("Measuring latency while downloading…");
        var (down, downMbps) = await UnderLoadAsync(target, idle.Method, fallback, seconds, (n, c) => LoadDownloadAsync(http, n, c), ct);
        progress?.Report("Measuring latency while uploading…");
        var (up, upMbps) = await UnderLoadAsync(target, idle.Method, fallback, seconds, (n, c) => LoadUploadAsync(http, n, c), ct);

        var worst = new[] { down?.Avg, up?.Avg }.Where(x => x != null).DefaultIfEmpty(null).Max();
        var grade = Grade(idle.Avg, worst);
        string summary;
        if (!idle.AnyReply) summary = "No latency replies, so bufferbloat could not be measured.";
        else if (downMbps == null && upMbps == null) summary = "The load test could not reach the speed-test server, so latency under load wasn't measured.";
        else summary = $"Idle {idle.Avg:0} ms; during download {Fmt(down)}; during upload {Fmt(up)}. " + GradeMeaning(grade);
        return new BufferbloatResult(idle, down, up, downMbps, upMbps, grade, summary);

        static string Fmt(LatencyStats? s) => s?.AnyReply == true ? $"{s.Avg:0} ms" : "not measured";
    }

    private static async Task<(LatencyStats? Stats, double? Mbps)> UnderLoadAsync(IPAddress target, ProbeMethod method, IPEndPoint fallback, int seconds,
        Func<Counter, CancellationToken, Task> load, CancellationToken ct)
    {
        using var loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var counter = new Counter();
        var sw = Stopwatch.StartNew();
        // Four parallel streams, as speed tests use, so the link is actually saturated.
        var streams = Enumerable.Range(0, 4).Select(_ => SafeLoad(load, counter, loadCts.Token)).ToList();
        try
        {
            await Task.Delay(1500, ct); // let the streams ramp up before sampling
            var samples = new List<double?>();
            while (sw.Elapsed.TotalSeconds < seconds && !ct.IsCancellationRequested)
            {
                var t = Stopwatch.StartNew();
                samples.Add(method == ProbeMethod.Icmp ? await PingOnceAsync(target, 1500, ct) : await TcpConnectAsync(fallback, 2000, ct));
                var wait = 250 - (int)t.ElapsedMilliseconds;
                if (wait > 0) await Task.Delay(wait, ct);
            }
            var elapsed = sw.Elapsed.TotalSeconds;
            var bytes = counter.Bytes;
            return bytes <= 0 ? (null, null) : (LatencyStats.From(samples, method), bytes * 8 / elapsed / 1_000_000);
        }
        finally
        {
            loadCts.Cancel();
            await Task.WhenAll(streams);
        }
    }

    /// <summary>Bytes moved during one load phase, shared by its parallel streams.</summary>
    private sealed class Counter
    {
        private long _bytes;
        public long Bytes => Interlocked.Read(ref _bytes);
        public void Add(long n) => Interlocked.Add(ref _bytes, n);
    }

    private static async Task SafeLoad(Func<Counter, CancellationToken, Task> load, Counter counter, CancellationToken ct)
    {
        try { await load(counter, ct); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            // Cancelling is how a load phase ends; a failed request just means less load.
        }
    }

    private static async Task LoadDownloadAsync(HttpClient http, Counter counter, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        while (!ct.IsCancellationRequested)
        {
            using var response = await http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            int n;
            while ((n = await stream.ReadAsync(buffer, ct)) > 0) counter.Add(n);
        }
    }

    private static async Task LoadUploadAsync(HttpClient http, Counter counter, CancellationToken ct)
    {
        var chunk = new byte[4 * 1024 * 1024];
        Random.Shared.NextBytes(chunk);
        while (!ct.IsCancellationRequested)
        {
            using var content = new ByteArrayContent(chunk);
            using var response = await http.PostAsync(UploadUrl, content, ct);
            response.EnsureSuccessStatusCode();
            counter.Add(chunk.Length);
        }
    }
}
