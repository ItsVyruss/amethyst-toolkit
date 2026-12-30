using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Gpu;

/// <summary>A driver release offered by NVIDIA or AMD for a GPU.</summary>
public sealed record DriverRelease(GpuVendor Vendor, string Version, string Name, DateTime? Released, string? SizeText, string Url, string? DetailsUrl, bool Whql)
{
    public string FileName => Path.GetFileName(new Uri(Url).AbsolutePath);
}

public sealed class DriverSourceException(string message) : Exception(message);

/// <summary>
/// Finds drivers on the vendors' own sites, nowhere else. NVIDIA: the lookup service behind nvidia.com/drivers
/// (product list, then the driver list for the product and Windows version). AMD has no public API, so its
/// official driver pages are read: the product's page on amd.com lists the full offline installer. Nothing is
/// hard-coded except those entry pages; when a vendor changes its site, the lookup fails with a clear message and
/// a link to the vendor's page instead of guessing.
/// </summary>
public static class DriverSources
{
    public const string NvidiaDriversPage = "https://www.nvidia.com/en-us/drivers/";
    public const string AmdDriversPage = "https://www.amd.com/en/support/download/drivers.html";
    private const string NvidiaProducts = "https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=3";
    private const string NvidiaLookup = "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php";

    internal static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, AllowAutoRedirect = true, MaxAutomaticRedirections = 5 };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        // Both sites refuse requests without a browser-like user agent.
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AmethystToolkit/{AppInfo.Version}");
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        return http;
    }

    public static string VendorPage(GpuVendor v) => v == GpuVendor.Nvidia ? NvidiaDriversPage : AmdDriversPage;

    /// <summary>Downloads are taken only over HTTPS from the vendors' own download hosts.</summary>
    public static bool IsOfficialDownload(GpuVendor vendor, Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps) return false;
        var host = uri.Host.ToLowerInvariant();
        return vendor switch
        {
            GpuVendor.Nvidia => host == "nvidia.com" || host.EndsWith(".nvidia.com", StringComparison.Ordinal),
            GpuVendor.Amd => host == "drivers.amd.com" || host == "amd.com" || host.EndsWith(".amd.com", StringComparison.Ordinal),
            _ => false,
        };
    }

    public static Task<List<DriverRelease>> FindAsync(GpuAdapter adapter, CancellationToken ct = default) => adapter.Vendor switch
    {
        GpuVendor.Nvidia => FindNvidiaAsync(adapter.Name, ct),
        GpuVendor.Amd => FindAmdAsync(adapter.Name, ct),
        _ => throw new DriverSourceException("Only NVIDIA and AMD drivers can be downloaded here."),
    };

    /// <summary>A page or answer as text. No connection, an error status and no answer in time all become one clear message.</summary>
    private static async Task<string> ReadAsync(string url, string failed, CancellationToken ct)
    {
        try { return await Http.GetStringAsync(url, ct); }
        catch (HttpRequestException ex) { throw new DriverSourceException($"{failed} ({ex.Message})."); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new DriverSourceException($"{failed} (no answer within {Http.Timeout.TotalSeconds:0} seconds)."); }
    }

    /// <summary>Vendors sometimes answer with a web page (maintenance, a block) where data is expected.</summary>
    internal static T Understand<T>(Func<T> parse, string what)
    {
        try { return parse(); }
        catch (Exception ex) when (ex is JsonException or System.Xml.XmlException)
        {
            Log.Warn($"{what}: {ex.Message}");
            throw new DriverSourceException($"{what} answered with something Amethyst doesn't understand. The site may be down or have changed; download from the vendor's page instead.");
        }
    }

    // ---------- NVIDIA ----------

    public static async Task<List<DriverRelease>> FindNvidiaAsync(string gpuName, CancellationToken ct)
    {
        var products = await ReadAsync(NvidiaProducts, "NVIDIA's product list couldn't be read", ct);
        var product = Understand(() => FindNvidiaProduct(products, gpuName), "NVIDIA's product list")
            ?? throw new DriverSourceException($"NVIDIA's driver lookup doesn't list \"{gpuName}\". Pick your driver on nvidia.com instead.");
        var os = WindowsVersion.Build >= 22000 ? 135 : 57; // NVIDIA's ids for Windows 11 and Windows 10 64-bit
        var url = $"{NvidiaLookup}?func=DriverManualLookup&psid={product.SeriesId}&pfid={product.ProductId}&osID={os}&languageCode=1033&beta=0&isWHQL=0&dch=1&upCRD=0&qnf=0&sort1=0&numberOfResults=10";
        var json = await ReadAsync(url, "NVIDIA's driver lookup didn't answer", ct);
        var list = Understand(() => ParseNvidiaDrivers(json), "NVIDIA's driver lookup");
        if (list.Count == 0) throw new DriverSourceException($"NVIDIA lists no Windows {(os == 135 ? "11" : "10")} driver for {product.Name}.");
        return list;
    }

    public sealed record NvidiaProduct(string Name, int ProductId, int SeriesId);

    /// <summary>
    /// Finds the GPU in NVIDIA's product list (lookupValueSearch TypeID=3): Name, Value = product id, ParentID =
    /// series id. Names are compared without the "NVIDIA " prefix, which the list uses for some products only.
    /// </summary>
    public static NvidiaProduct? FindNvidiaProduct(string xml, string gpuName)
    {
        var want = NormaliseNvidia(gpuName);
        var all = XDocument.Parse(xml).Descendants("LookupValue")
            .Select(e => new NvidiaProduct((string?)e.Element("Name") ?? "", int.TryParse((string?)e.Element("Value"), out var v) ? v : 0, int.TryParse((string?)e.Attribute("ParentID"), out var p) ? p : 0))
            .Where(p => p.ProductId > 0 && p.SeriesId > 0).ToList();
        return all.FirstOrDefault(p => NormaliseNvidia(p.Name) == want)
            // "Laptop GPU" in the list, plain name (or "Max-Q") in some driver keys
            ?? all.FirstOrDefault(p => NormaliseNvidia(p.Name) == want + " laptop gpu")
            ?? all.FirstOrDefault(p => NormaliseNvidia(p.Name) == want.Replace(" with max-q design", "").Replace(" max-q", "") + " laptop gpu");
    }

    private static string NormaliseNvidia(string s)
    {
        s = Regex.Replace(s.ToLowerInvariant(), @"\s+", " ").Trim();
        return s.StartsWith("nvidia ", StringComparison.Ordinal) ? s[7..] : s;
    }

    public static List<DriverRelease> ParseNvidiaDrivers(string json)
    {
        var list = new List<DriverRelease>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("IDS", out var ids) || ids.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in ids.EnumerateArray())
        {
            if (!item.TryGetProperty("downloadInfo", out var d)) continue;
            string S(string name) => d.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            if (S("IsBeta") == "1") continue;
            var url = S("DownloadURL");
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsOfficialDownload(GpuVendor.Nvidia, uri)) continue;
            DateTime? released = DateTime.TryParseExact(S("ReleaseDateTime"), "ddd MMM dd, yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ? dt : null;
            list.Add(new DriverRelease(GpuVendor.Nvidia, S("Version"), Uri.UnescapeDataString(S("Name")), released, S("DownloadURLFileSize"), url,
                S("DetailsURL") is { Length: > 0 } details ? details : null, S("IsWHQL") == "1"));
        }
        return list;
    }

    // ---------- AMD ----------

    public static async Task<List<DriverRelease>> FindAmdAsync(string gpuName, CancellationToken ct)
    {
        var index = await ReadAsync(AmdDriversPage, "AMD's driver page couldn't be read", ct);
        var page = FindAmdProductPage(index, gpuName)
            ?? throw new DriverSourceException($"AMD's driver page doesn't list \"{gpuName}\" (integrated graphics are listed under the processor). Pick your driver on amd.com instead.");
        var html = await ReadAsync(page, "AMD's page for this GPU couldn't be read", ct);
        var list = ParseAmdDrivers(html);
        if (list.Count == 0) throw new DriverSourceException("AMD's page for this GPU lists no full offline installer. AMD may have changed its site; download from amd.com instead.");
        return list.Select(r => r with { DetailsUrl = page }).ToList();
    }

    /// <summary>Product pages are listed on the drivers page as …/drivers.html/graphics/&lt;family&gt;/&lt;series&gt;/&lt;product&gt;.html.</summary>
    public static string? FindAmdProductPage(string html, string gpuName)
    {
        var slug = Regex.Replace(Regex.Replace(gpuName.ToLowerInvariant().Replace("(tm)", "").Replace("™", ""), @"[^a-z0-9]+", "-"), "-+", "-").Trim('-');
        if (!slug.StartsWith("amd-", StringComparison.Ordinal)) slug = "amd-" + slug;
        var links = Regex.Matches(html, @"/en/support/downloads/drivers\.html/graphics/[a-z0-9/._-]+\.html", RegexOptions.IgnoreCase)
            .Select(m => m.Value).Distinct().ToList();
        var match = links.FirstOrDefault(l => l.EndsWith("/" + slug + ".html", StringComparison.OrdinalIgnoreCase))
                    ?? links.FirstOrDefault(l => l.EndsWith("/" + slug[4..] + ".html", StringComparison.OrdinalIgnoreCase));
        return match == null ? null : "https://www.amd.com" + match;
    }

    /// <summary>Full offline Adrenalin installers on a product page; the web "minimal setup" is skipped (it downloads during setup, so nothing can be removed first).</summary>
    public static List<DriverRelease> ParseAmdDrivers(string html)
    {
        var list = new List<DriverRelease>();
        foreach (var url in Regex.Matches(html, @"https://drivers\.amd\.com/drivers/[a-z0-9._/-]*adrenalin-edition-[a-z0-9._-]+\.exe", RegexOptions.IgnoreCase).Select(m => m.Value).Distinct())
        {
            if (url.Contains("minimalsetup", StringComparison.OrdinalIgnoreCase) || url.Contains("_web", StringComparison.OrdinalIgnoreCase)) continue;
            var version = Regex.Match(url, @"adrenalin-edition-(\d+\.\d+(\.\d+)?)", RegexOptions.IgnoreCase).Groups[1].Value;
            if (version.Length == 0) continue;
            var whql = url.Contains("whql", StringComparison.OrdinalIgnoreCase);
            var name = "AMD Software: Adrenalin Edition " + version + (whql ? " (WHQL)" : " (optional)");
            list.Add(new DriverRelease(GpuVendor.Amd, version, name, null, null, url, null, whql));
        }
        // WHQL first, then newest.
        return list.OrderByDescending(r => r.Whql).ThenByDescending(r => r.Version, Comparer<string>.Create(GpuDetection.CompareVersions)).ToList();
    }
}
