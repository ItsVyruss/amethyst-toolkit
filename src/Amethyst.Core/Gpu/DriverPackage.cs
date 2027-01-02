using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Amethyst.Core.Infrastructure;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Readers;

namespace Amethyst.Core.Gpu;

/// <summary>Something in a downloaded driver package that can be left out before installing.</summary>
public sealed class PackageComponent
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Consequence { get; init; } = "";
    public bool Essential { get; init; }
    /// <summary>False when Amethyst doesn't recognise it; such parts are kept unless "Driver only" is chosen.</summary>
    public bool Known { get; init; }
    public PresetLevel Preset { get; init; }
    /// <summary>NVIDIA: folders. AMD: manifest package names or task files.</summary>
    public List<string> Items { get; init; } = [];
    public ComponentKind Kind { get; init; } = ComponentKind.Software;
}

public sealed class DriverPackage
{
    public GpuVendor Vendor { get; init; }
    public string Folder { get; init; } = "";
    public List<PackageComponent> Components { get; init; } = [];
}

public sealed record StripResult(List<string> Removed, List<string> Kept);

/// <summary>
/// A vendor driver package on disk: download, check, unpack, see what's inside, and leave out what the user
/// doesn't want before installing. NVIDIA and AMD both ship their installers as 7-Zip self-extracting archives,
/// which SharpCompress (MIT) reads directly; nothing external is run until the vendor's own signed setup.
/// </summary>
public static class DriverPackages
{
    public static string DownloadsFolder => AppPaths.Sub("gpu", "downloads");
    public static string PackagesFolder => AppPaths.Sub("gpu", "packages");

    // ---------- Download ----------

    /// <summary>
    /// Downloads a release, resuming a previous partial download when the server allows it. Only the vendor's own
    /// HTTPS download hosts are accepted, redirects included. Returns the file path.
    /// </summary>
    public static async Task<string> DownloadAsync(DriverRelease release, IProgress<(long Done, long? Total)>? progress = null, CancellationToken ct = default)
    {
        var uri = new Uri(release.Url);
        if (!DriverSources.IsOfficialDownload(release.Vendor, uri)) throw new DriverSourceException($"Refusing to download from {uri.Host}: not an official {release.Vendor} download host.");
        Directory.CreateDirectory(DownloadsFolder);
        var name = string.Concat(release.FileName.Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
        var target = Path.Combine(DownloadsFolder, name);
        if (File.Exists(target) && Authenticode.Verify(target, Authenticode.ExpectedSigner(release.Vendor)).Valid)
        {
            progress?.Report((new FileInfo(target).Length, new FileInfo(target).Length));
            return target;
        }
        var partial = target + ".partial";
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await DownloadOnceAsync(release, uri, partial, progress, ct);
                break;
            }
            catch (Exception ex) when (attempt < 3 && ex is IOException or HttpRequestException && !ct.IsCancellationRequested)
            {
                Log.Warn($"Driver download interrupted ({ex.Message}); resuming, attempt {attempt + 1}");
                await Task.Delay(TimeSpan.FromSeconds(3 * attempt), ct);
            }
        }
        File.Move(partial, target, overwrite: true);
        return target;
    }

    private static async Task DownloadOnceAsync(DriverRelease release, Uri uri, string partial, IProgress<(long, long?)>? progress, CancellationToken ct)
    {
        var have = File.Exists(partial) ? new FileInfo(partial).Length : 0;
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        // AMD's download server only serves files to requests coming from its own site.
        if (release.Vendor == GpuVendor.Amd) request.Headers.Referrer = new Uri("https://www.amd.com/");
        if (have > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
        using var response = await DriverSources.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var final = response.RequestMessage?.RequestUri;
        if (final == null || !DriverSources.IsOfficialDownload(release.Vendor, final)) throw new DriverSourceException("The download was redirected away from the vendor's site. Nothing was installed.");
        if (response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable && have > 0)
        {
            // The partial file is as long as the download, or longer: an earlier attempt stopped right at its end, or the
            // vendor replaced the file. Asking for the rest would fail for ever, so start over.
            File.Delete(partial);
            throw new IOException("The partial download didn't match the vendor's file.");
        }
        if (!response.IsSuccessStatusCode) throw new DriverSourceException($"The vendor's server answered {(int)response.StatusCode} {response.ReasonPhrase}.");
        var resumed = response.StatusCode == System.Net.HttpStatusCode.PartialContent;
        if (!resumed) have = 0;
        var total = response.Content.Headers.ContentLength is { } len ? len + have : (long?)null;
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        await using var output = new FileStream(partial, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
        var buffer = new byte[1 << 16];
        var done = have;
        var lastReport = 0L;
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        while (true)
        {
            stall.CancelAfter(TimeSpan.FromSeconds(60));
            int n;
            try { n = await input.ReadAsync(buffer, stall.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("No data for 60 seconds."); }
            if (n == 0) break;
            await output.WriteAsync(buffer.AsMemory(0, n), ct);
            done += n;
            if (done - lastReport > 1 << 20) { progress?.Report((done, total)); lastReport = done; }
        }
        progress?.Report((done, total));
        if (total is { } t && done != t) throw new IOException($"The download ended early ({done} of {t} bytes).");
    }

    // ---------- Unpack ----------

    /// <summary>
    /// Unpacks a vendor self-extracting installer into a fresh folder under the data folder. The 7-Zip archive is
    /// found after the setup stub by its signature, checked by its header CRC, and read in place (no copy).
    /// </summary>
    public static string Extract(string installer, GpuVendor vendor, string version, IProgress<double>? progress = null, CancellationToken ct = default, string? destination = null)
    {
        var dest = destination ?? Path.Combine(PackagesFolder, $"{(vendor == GpuVendor.Nvidia ? "nvidia" : "amd")}-{string.Concat(version.Where(c => char.IsLetterOrDigit(c) || c == '.'))}");
        if (Directory.Exists(dest)) Directory.Delete(dest, true);
        Directory.CreateDirectory(dest);
        try { Unpack(installer, dest, progress, ct); }
        catch
        {
            // Half a package is worse than none: a later step could take it for a whole one.
            try { Directory.Delete(dest, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Removing {dest}: {ex.Message}"); }
            throw;
        }
        progress?.Report(1);
        return dest;
    }

    private static void Unpack(string installer, string dest, IProgress<double>? progress, CancellationToken ct)
    {
        var root = Path.GetFullPath(dest) + Path.DirectorySeparatorChar;
        using var file = new FileStream(installer, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        var offset = FindSevenZip(file) ?? throw new NotSupportedException("This installer isn't a 7-Zip self-extracting package, so its parts can't be removed before installing.");
        using var slice = new OffsetStream(file, offset);
        using var archive = SevenZipArchive.OpenArchive(slice, new SharpCompress.Readers.ReaderOptions { LeaveStreamOpen = true });
        var free = new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace;
        if (archive.TotalUncompressedSize is > 0 and var needed && needed > free - (512L << 20))
            throw new IOException($"Unpacking needs {Tweaks.Maintenance.FormatBytes(needed)}, and {Tweaks.Maintenance.FormatBytes(free)} is free on drive {root[..1]}.");
        using var reader = archive.ExtractAllEntries();
        while (reader.MoveToNextEntry())
        {
            ct.ThrowIfCancellationRequested();
            var entry = reader.Entry;
            if (entry.IsDirectory) continue;
            var target = Path.GetFullPath(Path.Combine(dest, entry.Key ?? ""));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"The package contains an unsafe path: {entry.Key}");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var input = reader.OpenEntryStream())
            using (var output = File.Create(target))
                input.CopyTo(output);
            progress?.Report((double)slice.Position / slice.Length);
        }
    }

    private static readonly byte[] Signature = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];

    /// <summary>Offset of the first 7-Zip header whose start-header CRC checks out, within the first 64 MB.</summary>
    public static long? FindSevenZip(Stream s)
    {
        const int Chunk = 1 << 20;
        var buffer = new byte[Chunk + 32];
        var limit = Math.Min(s.Length, 64L << 20);
        for (long pos = 0; pos < limit; pos += Chunk)
        {
            s.Position = pos;
            var read = s.ReadAtLeast(buffer, Math.Min(buffer.Length, (int)Math.Min(buffer.Length, s.Length - pos)), throwOnEndOfStream: false);
            for (var i = 0; i + 32 <= read && i < Chunk; i++)
            {
                if (buffer[i] != 0x37 || !buffer.AsSpan(i, 6).SequenceEqual(Signature)) continue;
                var crc = BitConverter.ToUInt32(buffer, i + 8);
                if (Crc32(buffer.AsSpan(i + 12, 20)) == crc) return pos + i;
            }
        }
        return null;
    }

    internal static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    // ---------- What's inside ----------

    public static DriverPackage Analyse(string folder, GpuVendor vendor) => vendor == GpuVendor.Nvidia ? AnalyseNvidia(folder) : AnalyseAmd(folder);

    private static DriverPackage AnalyseNvidia(string folder)
    {
        if (!File.Exists(Path.Combine(folder, "setup.exe")) || !Directory.Exists(Path.Combine(folder, "Display.Driver")))
            throw new InvalidDataException("This doesn't look like an NVIDIA driver package (no setup.exe or Display.Driver).");
        var dirs = Directory.GetDirectories(folder).Select(Path.GetFileName).Where(d => d != null).Select(d => d!).ToList();
        var components = new List<PackageComponent>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in NvidiaCatalog.Rules.Where(r => r.PackageFolders.Length > 0))
        {
            var items = dirs.Where(d => rule.PackageFolders.Contains(d, StringComparer.OrdinalIgnoreCase) && used.Add(d)).ToList();
            if (items.Count == 0) continue;
            components.Add(FromRule(rule, items));
        }
        foreach (var d in dirs.Where(d => !used.Contains(d)))
            components.Add(new PackageComponent
            {
                Id = "nv.pkg:" + d, Name = d, Items = [d], Known = false,
                Description = "A part of the package Amethyst doesn't have information about.",
                Consequence = "Kept, unless you choose \"Driver only\", which installs just the display driver, PhysX and HD Audio (if kept).",
            });
        return new DriverPackage { Vendor = GpuVendor.Nvidia, Folder = folder, Components = components };
    }

    private static readonly string[] AmdManifests = [Path.Combine("Config", "InstallManifest.json"), Path.Combine("Bin64", "cccmanifest_64.json")];

    private static DriverPackage AnalyseAmd(string folder)
    {
        if (!File.Exists(Path.Combine(folder, "Setup.exe")) || !Directory.Exists(Path.Combine(folder, "Config")))
            throw new InvalidDataException("This doesn't look like an AMD Adrenalin package (no Setup.exe or Config folder).");
        var names = new List<string>();
        foreach (var m in AmdManifests.Select(m => Path.Combine(folder, m)).Where(File.Exists))
            names.AddRange(ManifestPackages(File.ReadAllText(m)));
        names = names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var components = new List<PackageComponent>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in AmdCatalog.Rules.Where(r => r.ManifestPackage != null))
        {
            var items = names.Where(n => rule.ManifestPackage!.IsMatch(n) && used.Add(n)).ToList();
            if (items.Count > 0) components.Add(FromRule(rule, items));
        }
        foreach (var n in names.Where(n => !used.Contains(n)))
            components.Add(new PackageComponent
            {
                Id = "amd.pkg:" + n, Name = n, Items = [n], Known = false,
                Description = "A package in AMD's installer Amethyst doesn't have information about.",
                Consequence = "Kept, unless you choose \"Driver only\".",
            });
        // Scheduled tasks AMD's installer creates, defined as XML files in Config.
        foreach (var (file, taskName) in AmdTaskFiles(folder))
        {
            var rule = AmdCatalog.Rules.FirstOrDefault(r => r.Kind == ComponentKind.Task && r.TaskName!.IsMatch(taskName));
            if (rule == null) continue;
            var existing = components.FirstOrDefault(c => c.Id == rule.Id);
            if (existing != null) { existing.Items.Add(file); continue; }
            components.Add(new PackageComponent
            {
                Id = rule.Id, Name = rule.Name, Description = rule.Description + " Left out by creating the task disabled.", Consequence = rule.Consequence,
                Known = true, Preset = rule.Preset, Items = [file], Kind = ComponentKind.Task,
            });
        }
        return new DriverPackage { Vendor = GpuVendor.Amd, Folder = folder, Components = components };
    }

    private static PackageComponent FromRule(ComponentRule rule, List<string> items) => new()
    {
        Id = rule.Id, Name = rule.Name, Description = rule.Description, Consequence = rule.Consequence,
        Essential = rule.Category == ComponentCategory.Essential, Known = true, Preset = rule.Preset, Items = items, Kind = rule.Kind,
    };

    /// <summary>Package names in an AMD installer manifest: Packages.Package[].Info.productName.</summary>
    public static List<string> ManifestPackages(string json)
    {
        var node = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        return (node?["Packages"]?["Package"] as JsonArray ?? [])
            .Select(p => p?["Info"]?["productName"]?.GetValue<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!).ToList();
    }

    /// <summary>Removes packages by productName from an AMD manifest, returning the new JSON.</summary>
    public static string RemoveManifestPackages(string json, ISet<string> names)
    {
        var node = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })!;
        if (node["Packages"]?["Package"] is JsonArray packages)
            for (var i = packages.Count - 1; i >= 0; i--)
                if (packages[i]?["Info"]?["productName"]?.GetValue<string>() is { } n && names.Contains(n)) packages.RemoveAt(i);
        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static IEnumerable<(string File, string Name)> AmdTaskFiles(string folder)
    {
        var config = Path.Combine(folder, "Config");
        if (!Directory.Exists(config)) yield break;
        foreach (var f in Directory.EnumerateFiles(config, "*.xml"))
        {
            string? name = null;
            try
            {
                var doc = LoadXml(f);
                if (doc.Root?.Name.LocalName != "Task") continue;
                XNamespace ns = doc.Root.GetDefaultNamespace();
                var uri = doc.Root.Element(ns + "RegistrationInfo")?.Element(ns + "URI")?.Value;
                name = uri != null ? uri[(uri.LastIndexOf('\\') + 1)..] : Path.GetFileNameWithoutExtension(f);
            }
            catch (Exception ex) { Log.Warn($"AMD task file {f}: {ex.Message}"); }
            if (name != null) yield return (Path.GetRelativePath(folder, f), name);
        }
    }

    // ---------- Leaving parts out ----------

    /// <summary>
    /// Removes the excluded parts from an unpacked package. Essential parts are never removed. "Driver only" also
    /// removes everything Amethyst doesn't recognise, keeping just what the display driver needs (the documented
    /// minimal NVIDIA install: Display.Driver, NVI2, PhysX, and HDAudio unless excluded).
    /// </summary>
    /// <summary>
    /// What gets left out. Essential parts never are, with one exception the user opts into: "Driver only" on AMD
    /// leaves out AMD Software itself. "Driver only" on NVIDIA keeps the display driver, its installer, PhysX and
    /// HD Audio (unless HD Audio is excluded too).
    /// </summary>
    public static List<PackageComponent> WillDrop(DriverPackage pkg, ISet<string> exclude, bool driverOnly) =>
        pkg.Components.Where(c =>
            c.Essential ? driverOnly && c.Id == "amd.software"
                        : exclude.Contains(c.Id) || (driverOnly && c.Id != "nv.hdaudio")).ToList();

    public static StripResult Strip(DriverPackage pkg, ISet<string> exclude, bool driverOnly)
    {
        var removed = new List<string>();
        var kept = new List<string>();
        var drop = WillDrop(pkg, exclude, driverOnly);
        foreach (var c in pkg.Components.Except(drop)) kept.Add(c.Name);
        if (pkg.Vendor == GpuVendor.Nvidia)
        {
            if (!Directory.Exists(Path.Combine(pkg.Folder, "Display.Driver"))) throw new InvalidDataException("Display.Driver is missing from the package; nothing was removed.");
            foreach (var c in drop)
            {
                foreach (var folder in c.Items) DeleteDirectory(Path.Combine(pkg.Folder, folder));
                removed.Add(c.Name);
            }
            if (drop.Count > 0) EditNvidiaSetupConfig(Path.Combine(pkg.Folder, "setup.cfg"));
        }
        else
        {
            var driverPresent = pkg.Components.Any(c => c.Id == "amd.driver");
            if (driverOnly && !driverPresent) throw new InvalidDataException("Amethyst couldn't identify the display driver package in this AMD installer, so \"Driver only\" can't be done safely. Nothing was removed.");
            var names = drop.Where(c => c.Kind != ComponentKind.Task).SelectMany(c => c.Items).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (names.Count > 0)
                foreach (var m in AmdManifests.Select(m => Path.Combine(pkg.Folder, m)).Where(File.Exists))
                {
                    var backup = m + ".amethyst-original";
                    if (!File.Exists(backup)) File.Copy(m, backup);
                    File.WriteAllText(m, RemoveManifestPackages(File.ReadAllText(m), names));
                }
            foreach (var c in drop.Where(c => c.Kind == ComponentKind.Task))
                foreach (var file in c.Items) DisableTaskXml(Path.Combine(pkg.Folder, file));
            removed.AddRange(drop.Select(c => c.Name));
        }
        return new StripResult(removed, kept);
    }

    /// <summary>
    /// NVIDIA's setup.cfg lists the EULA, privacy and consent pages, which live in the companion app's folders.
    /// With those folders gone setup stops on the missing files, so the three references are removed: the change
    /// community tools such as NVCleanstall make.
    /// </summary>
    public static void EditNvidiaSetupConfig(string path)
    {
        if (!File.Exists(path)) return;
        var lines = File.ReadAllLines(path);
        // Only the file list. The same names appear in text settings that setup still reads, which have to stay.
        var kept = lines.Where(l => !ConsentFile.IsMatch(l)).ToArray();
        if (kept.Length != lines.Length) File.WriteAllLines(path, kept);
    }

    private static readonly System.Text.RegularExpressions.Regex ConsentFile = new(@"<file\b[^>]*\bname\s*=\s*""\$\{\{(EulaHtmlFile|FunctionalConsentFile|PrivacyPolicyFile)\}\}""");

    /// <summary>
    /// Reads XML by the file's actual encoding (byte-order mark or UTF-8). Task files often declare UTF-16 whatever
    /// they're saved as, which XDocument.Load refuses.
    /// </summary>
    internal static XDocument LoadXml(string path) => XDocument.Parse(File.ReadAllText(path));

    private static void DisableTaskXml(string path)
    {
        var doc = LoadXml(path);
        XNamespace ns = doc.Root!.GetDefaultNamespace();
        var settings = doc.Root.Element(ns + "Settings") ?? new XElement(ns + "Settings");
        if (settings.Parent == null) doc.Root.Add(settings);
        var enabled = settings.Element(ns + "Enabled");
        if (enabled == null) settings.Add(new XElement(ns + "Enabled", "false")); else enabled.Value = "false";
        doc.Save(path);
    }

    internal static void DeleteDirectory(string path)
    {
        if (!Directory.Exists(path)) return;
        foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(path, true);
    }

    /// <summary>A read-only view of a stream starting at an offset (the archive after the setup stub).</summary>
    private sealed class OffsetStream(Stream inner, long offset) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => inner.Length - offset;
        public override long Position { get => inner.Position - offset; set => inner.Position = value + offset; }
        public override int Read(byte[] buffer, int o, int count) => inner.Read(buffer, o, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override long Seek(long o, SeekOrigin origin) => origin switch
        {
            SeekOrigin.Begin => inner.Seek(o + offset, SeekOrigin.Begin) - offset,
            SeekOrigin.Current => inner.Seek(o, SeekOrigin.Current) - offset,
            _ => inner.Seek(o, SeekOrigin.End) - offset,
        };
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int o, int count) => throw new NotSupportedException();
    }
}
