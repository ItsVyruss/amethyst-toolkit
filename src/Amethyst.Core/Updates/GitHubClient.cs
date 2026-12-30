using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Updates;

public sealed class GitHubAsset
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public long Size { get; set; }
    /// <summary>"sha256:..." when GitHub provides it.</summary>
    public string? Digest { get; set; }
}

public sealed class GitHubRelease
{
    public string Tag { get; set; } = "";
    public string Name { get; set; } = "";
    public string Body { get; set; } = "";
    public string HtmlUrl { get; set; } = "";
    public DateTime? Published { get; set; }
    public bool Prerelease { get; set; }
    public List<GitHubAsset> Assets { get; set; } = [];
}

public sealed class GitHubException(string message) : Exception(message);

/// <summary>
/// Reads public release information from GitHub's REST API without a token (60 requests per hour per IP,
/// which is plenty for a check at launch). All traffic is HTTPS; downloads are restricted to GitHub hosts.
/// </summary>
public sealed class GitHubClient
{
    private static readonly HttpClient Http = CreateHttp();
    public static string ApiBase { get; set; } = "https://api.github.com";

    /// <summary>How long a download may go without receiving any data before it's abandoned.</summary>
    internal static TimeSpan StallTimeout { get; set; } = TimeSpan.FromSeconds(60);

    private static HttpClient CreateHttp()
    {
        var handler = new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(5) };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AmethystToolkit", AppInfo.Version));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return http;
    }

    /// <summary>Accepts "owner/repo" or any https://github.com/owner/repo URL.</summary>
    public static (string Owner, string Repo)? ParseRepository(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        if (Uri.TryCreate(t, UriKind.Absolute, out var uri))
        {
            if (!uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && !uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase)) return null;
            var parts = uri.AbsolutePath.Trim('/').Split('/');
            if (parts.Length < 2) return null;
            return (parts[0], parts[1].EndsWith(".git", StringComparison.Ordinal) ? parts[1][..^4] : parts[1]);
        }
        var bits = t.Split('/');
        return bits.Length == 2 && bits.All(b => b.Length > 0) ? (bits[0], bits[1]) : null;
    }

    /// <summary>Wait before the one retry of a release check that hit a transient failure. Tests shorten it.</summary>
    internal static TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    public async Task<GitHubRelease> LatestReleaseAsync(string owner, string repo, CancellationToken ct = default)
    {
        var url = $"{ApiBase}/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repo)}/releases/latest";
        HttpResponseMessage response;
        try
        {
            response = await SendAsync(url, ct);
        }
        catch (GitHubException ex)
        {
            // A dropped connection or a slow answer is often gone a moment later; try once more before reporting it.
            Log.Info($"Release check for {owner}/{repo} failed ({ex.Message}); retrying once");
            await Task.Delay(RetryDelay, ct);
            response = await SendAsync(url, ct);
        }
        if ((int)response.StatusCode is 500 or 502 or 503 or 504)
        {
            Log.Info($"Release check for {owner}/{repo}: GitHub returned {(int)response.StatusCode}; retrying once");
            response.Dispose();
            await Task.Delay(RetryDelay, ct);
            response = await SendAsync(url, ct);
        }
        using var _ = response;
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new GitHubException($"No published release was found for {owner}/{repo}.");
        await ThrowIfFailed(response);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return ParseRelease(doc.RootElement);
    }

    public static GitHubRelease ParseRelease(JsonElement e)
    {
        string S(JsonElement o, string p) => o.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        var release = new GitHubRelease
        {
            Tag = S(e, "tag_name"), Name = S(e, "name"), Body = S(e, "body"), HtmlUrl = S(e, "html_url"),
            Prerelease = e.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True,
            Published = DateTime.TryParse(S(e, "published_at"), out var d) ? d : null,
        };
        if (e.TryGetProperty("assets", out var assets))
            foreach (var a in assets.EnumerateArray())
                release.Assets.Add(new GitHubAsset
                {
                    Name = S(a, "name"), Url = S(a, "browser_download_url"),
                    Size = a.TryGetProperty("size", out var size) ? size.GetInt64() : 0,
                    Digest = S(a, "digest") is { Length: > 0 } dg ? dg : null,
                });
        return release;
    }

    /// <summary>Downloads to a file, returning its SHA-256 (lowercase hex). Only GitHub download hosts are allowed.</summary>
    public async Task<string> DownloadAsync(string url, string destination, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var uri = new Uri(url);
        if (uri.Scheme != Uri.UriSchemeHttps) throw new GitHubException("Refusing to download over an insecure connection.");
        if (!IsGitHubHost(uri.Host)) throw new GitHubException($"Refusing to download from {uri.Host}: only GitHub is trusted.");
        using var response = await SendAsync(url, ct, HttpCompletionOption.ResponseHeadersRead, accept: "application/octet-stream");
        if (!IsGitHubHost(response.RequestMessage!.RequestUri!.Host)) throw new GitHubException("The download was redirected away from GitHub.");
        await ThrowIfFailed(response);
        var total = response.Content.Headers.ContentLength;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        await using var output = File.Create(destination);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long read = 0;
        int n;
        // HttpClient's timeout stops at the headers; a connection that goes quiet mid-download would otherwise
        // wait forever. Each read gets StallTimeout to deliver something.
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        while (true)
        {
            stall.CancelAfter(StallTimeout);
            try { n = await input.ReadAsync(buffer, stall.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new GitHubException($"The download stopped (no data for {StallTimeout.TotalSeconds:0} seconds). Check your connection and try again.");
            }
            catch (IOException ex)
            {
                throw new GitHubException("The download was interrupted. Check your connection and try again. (" + ex.Message + ")");
            }
            if (n == 0) break;
            await output.WriteAsync(buffer.AsMemory(0, n), ct);
            sha.AppendData(buffer, 0, n);
            read += n;
            if (total > 0) progress?.Report((double)read / total.Value);
        }
        if (total > 0 && read != total.Value)
            throw new GitHubException($"The download ended early ({read} of {total.Value} bytes). Try again.");
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    public async Task<string> DownloadStringAsync(string url, CancellationToken ct = default)
    {
        var tmp = Path.Combine(AppPaths.UpdateStaging, Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            await DownloadAsync(url, tmp, null, ct);
            return await File.ReadAllTextAsync(tmp, ct);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    public static bool IsGitHubHost(string host) =>
        host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        || host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase)
        || host.Equals("localhost", StringComparison.OrdinalIgnoreCase) && AllowLocalhostForTests;

    /// <summary>Only the test suite turns this on, to serve fake releases from a local listener.</summary>
    internal static bool AllowLocalhostForTests { get; set; }

    private static async Task<HttpResponseMessage> SendAsync(string url, CancellationToken ct, HttpCompletionOption option = HttpCompletionOption.ResponseContentRead, string? accept = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (accept != null) { request.Headers.Accept.Clear(); request.Headers.Accept.ParseAdd(accept); }
        try
        {
            return await Http.SendAsync(request, option, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new GitHubException("Could not reach GitHub. Check your internet connection. (" + ex.Message + ")");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new GitHubException("GitHub did not respond in time.");
        }
    }

    private static async Task ThrowIfFailed(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests
            && response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.FirstOrDefault() == "0")
        {
            var reset = response.Headers.TryGetValues("X-RateLimit-Reset", out var r) && long.TryParse(r.FirstOrDefault(), out var epoch)
                ? DateTimeOffset.FromUnixTimeSeconds(epoch).LocalDateTime.ToString("t") : "later";
            throw new GitHubException($"GitHub's hourly limit for update checks was reached. Try again after {reset}.");
        }
        var body = await response.Content.ReadAsStringAsync();
        throw new GitHubException($"GitHub returned {(int)response.StatusCode} {response.ReasonPhrase}. {(body.Length > 200 ? body[..200] : body)}");
    }
}
