using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Gpu;

public enum BuildPreset { Minimal, Gaming, Full, Custom }

/// <summary>What this PC uses, as far as it decides which parts are worth keeping. Null means it couldn't be read.</summary>
public sealed record BuildHardware
{
    /// <summary>The default playback device is a monitor or TV on the NVIDIA card.</summary>
    public bool? AudioDefault { get; init; }
    /// <summary>A monitor or TV that can play sound is connected to the NVIDIA card.</summary>
    public bool? AudioConnected { get; init; }
    /// <summary>The card has a USB-C port with its own controller.</summary>
    public bool? UsbC { get; init; }
    public bool Laptop { get; init; }
    public int WindowsBuild { get; init; }
    public int? Device { get; init; }
    public string? Subsystem { get; init; }
    public string? GpuName { get; init; }

    public static BuildHardware Detect()
    {
        var gpu = GpuDetection.Adapters().FirstOrDefault(a => a.Vendor == GpuVendor.Nvidia);
        var id = Regex.Match(gpu?.DeviceId ?? "", @"DEV_([0-9A-F]{4})(?:&SUBSYS_([0-9A-F]{8}))?", RegexOptions.IgnoreCase);
        var (isDefault, connected) = Audio();
        return new()
        {
            AudioDefault = isDefault, AudioConnected = connected, UsbC = UsbController(), Laptop = Power.PowerService.HasBattery, WindowsBuild = Environment.OSVersion.Version.Build, GpuName = gpu?.Name,
            Device = id.Success ? Convert.ToInt32(id.Groups[1].Value, 16) : null, Subsystem = id.Groups[2].Success ? id.Groups[2].Value : null,
        };
    }

    private static (bool? Default, bool? Connected) Audio()
    {
        try
        {
            using var render = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render");
            if (render == null) return (null, null);
            var active = new List<string>();
            var any = false;
            foreach (var name in render.GetSubKeyNames())
            {
                using var device = render.OpenSubKey(name);
                using var properties = device?.OpenSubKey("Properties");
                // The id of the sound device an output belongs to. Its name doesn't do: with Windows' own sound driver it
                // says "High Definition Audio Device", whoever made the card.
                if (!OnNvidiaCard(properties?.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},2") as string)) continue;
                any = true;
                if (device?.GetValue("DeviceState") is int state && (state & 0xF) == 1) active.Add(name); // 1: connected and on
            }
            if (!any) return (null, null); // no sound driver on the card at all: nothing to conclude from
            if (active.Count == 0) return (false, false);
            var current = DefaultOutput();
            return (current == null ? null : active.Any(a => current.EndsWith(a, StringComparison.OrdinalIgnoreCase)), true);
        }
        catch (Exception ex) { Log.Warn("NVIDIA sound outputs: " + ex.Message); return (null, null); }
    }

    internal static bool OnNvidiaCard(string? device) => device?.Contains(@"HDAUDIO\", StringComparison.OrdinalIgnoreCase) == true && device.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase);

    private static bool? UsbController()
    {
        try
        {
            using var pci = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI");
            if (pci == null) return null;
            foreach (var name in pci.GetSubKeyNames().Where(n => n.StartsWith("VEN_10DE", StringComparison.OrdinalIgnoreCase)))
            {
                using var device = pci.OpenSubKey(name);
                foreach (var instance in device?.GetSubKeyNames() ?? [])
                {
                    using var k = device!.OpenSubKey(instance);
                    // CC_0C03 is a USB controller, CC_0C80 the USB-C port controller next to it.
                    if (k?.GetValue("CompatibleIDs") is string[] ids && ids.Any(i => i.Contains("CC_0C03", StringComparison.OrdinalIgnoreCase) || i.Contains("CC_0C80", StringComparison.OrdinalIgnoreCase))) return true;
                }
            }
            return false;
        }
        catch (Exception ex) { Log.Warn("NVIDIA USB controller: " + ex.Message); return null; }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class DeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig] int Activate(ref Guid id, int context, IntPtr parameters, out IntPtr result);
        [PreserveSig] int OpenPropertyStore(int access, out IntPtr store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    private static string? DefaultOutput() =>
        ((IDeviceEnumerator)new DeviceEnumerator()).GetDefaultAudioEndpoint(0, 1, out var device) == 0 && device.GetId(out var id) == 0 ? id : null;
}

public sealed record PartDecision(PackagePart Part, bool Keep, string Reason);

/// <summary>Which parts of a package go into a build, with a reason for each.</summary>
public sealed class BuildPlan
{
    public NvidiaPackage Package { get; init; } = new();
    public BuildPreset Preset { get; init; }
    public List<PartDecision> Parts { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
    public HashSet<string> Kept => Parts.Where(p => p.Keep).Select(p => p.Part.Id).ToHashSet();
    public List<PackagePart> Removed => Parts.Where(p => !p.Keep).Select(p => p.Part).ToList();
    /// <summary>Only a build that leaves something out is called reduced.</summary>
    public bool Reduced => Removed.Count > 0;
    public long RemovedBytes => Removed.Sum(p => p.Bytes);

    /// <summary>Companion apps, recorders, telemetry and drivers for discontinued hardware. Games don't use any of them.</summary>
    private static readonly string[] Extras = ["nv.app", "nv.gfe", "nv.shadowplay", "nv.frameview", "nv.telemetry.client", "nv.vad", "nv.3dvision", "nv.ansel", "nv.shield"];

    public static BuildPlan FromPreset(NvidiaPackage package, BuildPreset preset, BuildHardware pc)
    {
        var decisions = new Dictionary<string, (bool Keep, string Reason)>();
        foreach (var p in package.Parts) decisions[p.Id] = Decide(p, preset, pc);
        var locked = NvidiaPackage.Closure(package.Parts, package.Parts.Where(p => !p.Removable).Select(p => p.Id));
        // A part that only works with something this preset leaves out is left out with it, not the other way round.
        foreach (var p in package.Parts.Where(p => decisions[p.Id].Keep && !locked.Contains(p.Id)))
            if (NvidiaPackage.Closure(package.Parts, [p.Id]).FirstOrDefault(n => !decisions[n].Keep && !locked.Contains(n)) is { } missing)
                decisions[p.Id] = (false, $"It only works with {package.Part(missing)!.Name}, which is left out.");
        return Finish(package, preset, pc, decisions);
    }

    /// <summary>A plan from a hand-picked set. Whatever the chosen parts need is added, and says so.</summary>
    public static BuildPlan FromSelection(NvidiaPackage package, IEnumerable<string> keep, BuildHardware pc)
    {
        var chosen = keep.ToHashSet();
        var decisions = package.Parts.ToDictionary(p => p.Id, p => !p.Removable ? (true, p.Locked!) : chosen.Contains(p.Id) ? (true, "You chose to keep it.") : (false, "You chose to leave it out."));
        foreach (var id in NvidiaPackage.Closure(package.Parts, decisions.Where(d => d.Value.Item1).Select(d => d.Key)).Where(id => !decisions[id].Item1))
            decisions[id] = (true, "Needed by " + string.Join(", ", package.Parts.Where(p => p.Needs.ContainsKey(id) && decisions[p.Id].Item1).Select(p => p.Name).DefaultIfEmpty("another part")) + ".");
        return Finish(package, BuildPreset.Custom, pc, decisions);
    }

    /// <summary>The plan after one part is switched. Switching a part off also switches off what only works with it.</summary>
    public BuildPlan With(string id, bool keep, BuildHardware pc)
    {
        var kept = Kept;
        if (keep) kept.UnionWith(NvidiaPackage.Closure(Package.Parts, [id]));
        else if (Package.Part(id) is { Removable: true }) kept.RemoveWhere(k => NvidiaPackage.Closure(Package.Parts, [k]).Contains(id));
        return FromSelection(Package, kept, pc);
    }

    private static (bool, string) Decide(PackagePart p, BuildPreset preset, BuildHardware pc)
    {
        if (!p.Removable) return (true, p.Locked!);
        if (preset == BuildPreset.Full) return (true, "Full keeps everything NVIDIA put in the package.");
        var minimal = preset == BuildPreset.Minimal;
        switch (p.Id)
        {
            case "nv.hdaudio":
                if (pc.AudioDefault == true) return (true, "Your sound plays through a monitor or TV on this graphics card.");
                if (pc.AudioConnected == null) return (true, "Amethyst couldn't tell whether you use it, so it stays.");
                if (pc.AudioConnected == true) return minimal ? (false, "A monitor with speakers is connected, but your sound plays through another device.") : (true, "A monitor or TV that can play sound is connected to this graphics card.");
                return (false, "No sound output on this graphics card is connected and turned on.");
            case "nv.usbc":
                return pc.UsbC switch { true => (true, "This graphics card has a USB-C controller."), false => (false, "This graphics card has no USB-C controller."), _ => (true, "Amethyst couldn't tell whether your card has USB-C, so it stays.") };
            case "nv.physx": return minimal ? (false, "The display driver works without it. Some older games need it.") : (true, "Some games need it.");
            case "nv.controlpanel": return minimal ? (false, "The display driver works without it. It is also in the Microsoft Store.") : (true, "For changing 3D and display settings.");
        }
        if (Extras.Contains(p.Id)) return (false, "Optional software. Games and the driver work without it.");
        return minimal ? (false, "Not one of the parts the display driver requires.") : (true, "Amethyst doesn't know this part, so it stays.");
    }

    private static BuildPlan Finish(NvidiaPackage package, BuildPreset preset, BuildHardware pc, Dictionary<string, (bool Keep, string Reason)> decisions)
    {
        var plan = new BuildPlan { Package = package, Preset = preset, Parts = package.Parts.Select(p => new PartDecision(p, decisions[p.Id].Keep, decisions[p.Id].Reason)).ToList() };
        bool Dropped(string id) => plan.Parts.Any(p => p.Part.Id == id && !p.Keep);
        if (package.NotCustomizable is { } why) plan.Warnings.Add(why + " Nothing can be left out of it.");
        if (Compatibility(package, pc) is { Compatible: false } c) plan.Warnings.Add(c.Message);
        if (Dropped("nv.hdaudio") && pc.AudioDefault == true) plan.Warnings.Add("Your sound plays through this graphics card right now. Without NVIDIA's HD Audio driver, Windows falls back to its own, or there is no sound until you install it.");
        else if (Dropped("nv.hdaudio") && pc.AudioConnected == true) plan.Warnings.Add("A connected monitor or TV can play sound from this graphics card. Without NVIDIA's HD Audio driver, that depends on Windows' own sound driver.");
        if (Dropped("nv.usbc") && pc.UsbC == true) plan.Warnings.Add("Your graphics card has a USB-C port. Devices on it may not work without the USB-C driver.");
        if (Dropped("nv.physx")) plan.Warnings.Add("Some older games that use PhysX don't start, or run slowly, without it.");
        if (pc.Laptop && (Dropped("nv.app") || Dropped("nv.gfe"))) plan.Warnings.Add("On a laptop, Battery Boost and WhisperMode are set in NVIDIA's app.");
        var unknown = plan.Parts.Where(p => !p.Keep && !p.Part.Known).Select(p => p.Part.Name).ToList();
        if (unknown.Count > 0) plan.Warnings.Add($"Left out without Amethyst knowing what {(unknown.Count == 1 ? "it does" : "they do")}: {string.Join(", ", unknown)}. NVIDIA's manifests name nothing that needs {(unknown.Count == 1 ? "it" : "them")}.");
        return plan;
    }

    /// <summary>Whether the package's driver lists this graphics card and Windows build. Null: it can't be told.</summary>
    public static (bool? Compatible, string Message) Compatibility(NvidiaPackage package, BuildHardware pc)
    {
        if (pc.Device is not { } device) return (null, "There is no NVIDIA graphics card in this PC to check the package against.");
        return package.Support.Supports(device, pc.Subsystem, pc.WindowsBuild) switch
        {
            true => (true, $"The driver lists your {pc.GpuName ?? "graphics card"} for this Windows version."),
            null => (null, "The package doesn't say which graphics cards it supports."),
            false when package.Support.MinBuild is { } min && min > pc.WindowsBuild => (false, $"This driver needs Windows build {min} or newer; this PC has {pc.WindowsBuild}."),
            _ => (false, $"This driver doesn't list your {pc.GpuName ?? "graphics card"}. It won't install here."),
        };
    }
}

/// <summary>An NVIDIA installer that was checked and unpacked. The unpacked files are only read from.</summary>
public sealed class DriverSource
{
    public string Id { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Origin { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Bytes { get; set; }
    public string Signer { get; set; } = "";
    public string? Version { get; set; }
    public DateTime Prepared { get; set; }
    public string Folder => Path.Combine(NvidiaBuilder.SourcesFolder, Id);
}

public sealed record BuildFile(string Path, long Bytes, string Sha256);
public sealed record BuildPart(string Id, string Name, bool Kept, string Reason, long Bytes, List<string> Folders, string? Version);

/// <summary>Everything about a build, saved next to its files as amethyst-manifest.json.</summary>
public sealed class BuildManifest
{
    public string Id { get; set; } = "";
    public DateTime Created { get; set; }
    public string Tool { get; set; } = "";
    public string? Version { get; set; }
    public BuildPreset Preset { get; set; }
    public bool Reduced { get; set; }
    public string Generation { get; set; } = "";
    public string SourceFile { get; set; } = "";
    public string SourceOrigin { get; set; } = "";
    public string SourceSha256 { get; set; } = "";
    public string SourceSigner { get; set; } = "";
    public List<BuildPart> Parts { get; set; } = [];
    /// <summary>Changes made to text settings. No program, driver or catalog is ever changed.</summary>
    public List<string> Edits { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
    public List<BuildFile> Files { get; set; } = [];
    public List<string> Log { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore] public long Bytes => Files.Sum(f => f.Bytes);
    [System.Text.Json.Serialization.JsonIgnore] public string Folder => Path.Combine(NvidiaBuilder.BuildsFolder, Id);
}

/// <summary>
/// NVIDIA Driver Builder: takes one of NVIDIA's own installers, checks it, unpacks it, and copies the chosen parts to a new
/// package with NVIDIA's own setup. The download and the unpacked original are never changed, signed files are copied as they
/// are, and nothing is started.
/// </summary>
public sealed class NvidiaBuilder(Func<string, string?, Authenticode.Result>? verify = null)
{
    public const string ManifestName = "amethyst-manifest.json";
    public static string Root => AppPaths.Sub("gpu", "builder");
    public static string SourcesFolder => AppPaths.Sub("gpu", "builder", "source");
    public static string BuildsFolder => AppPaths.Sub("gpu", "builder", "builds");

    public const string SignatureNote = "Leaving parts out changes the package, so NVIDIA's signature on the original download doesn't cover the new one as a whole. Setup, the driver and its catalog keep their own signatures, which are checked here and by Windows during installation.";

    /// <summary>Signer null: any valid signature.</summary>
    private readonly Func<string, string?, Authenticode.Result> _verify = verify ?? ((file, signer) => signer == null ? Authenticode.VerifyAny(file) : Authenticode.Verify(file, signer));

    // ---------- Step 1 to 4: check and unpack ----------

    /// <summary>
    /// Checks an installer's signature and unpacks it. A file that was unpacked before is recognised by its hash. If anything
    /// fails, what was unpacked so far is deleted and the installer is left alone.
    /// </summary>
    public DriverSource Prepare(string installer, string origin, IProgress<JobProgress>? progress = null, CancellationToken ct = default)
    {
        if (!File.Exists(installer)) throw new FileNotFoundException("The installer isn't there any more.", installer);
        progress?.Report(new(0, 100, "Checking NVIDIA's signature…"));
        using var guard = new FileGuard([installer]); // what is unpacked is what was checked
        var signature = _verify(installer, Authenticode.ExpectedSigner(GpuVendor.Nvidia));
        if (!signature.Valid) throw new InvalidDataException("This installer wasn't used. " + signature.Message);
        progress?.Report(new(0, 100, "Reading the installer…"));
        var hash = Hash(installer, ct);
        if (Sources().FirstOrDefault(s => s.Sha256 == hash) is { } known) return known;

        var temp = Path.Combine(SourcesFolder, "unpacking-" + hash[..12]);
        try
        {
            DriverPackages.Extract(installer, GpuVendor.Nvidia, "", new Direct(p => progress?.Report(new((int)(p * 95), 100, $"Unpacking… {p * 100:0}%"))), ct, temp);
            var package = NvidiaPackage.Analyse(temp); // throws when it isn't a graphics driver
            progress?.Report(new(96, 100, "Checking the unpacked files…"));
            CheckSignatures(temp);
            var source = new DriverSource
            {
                Id = $"{Safe(package.Version ?? "unknown")}-{hash[..8]}", FileName = Path.GetFileName(installer), Origin = origin, Sha256 = hash, Bytes = new FileInfo(installer).Length, Signer = signature.Signer ?? "", Version = package.Version, Prepared = DateTime.Now,
            };
            if (Directory.Exists(source.Folder)) DriverPackages.DeleteDirectory(source.Folder); // left without its record: incomplete
            Directory.Move(temp, source.Folder);
            Json.Save(source.Folder + ".json", source);
            Log.Info($"Driver Builder: unpacked {source.FileName} ({hash}) to {source.Folder}");
            return source;
        }
        catch { TryDelete(temp); throw; }
    }

    private void CheckSignatures(string folder)
    {
        var setup = _verify(Path.Combine(folder, "setup.exe"), Authenticode.ExpectedSigner(GpuVendor.Nvidia));
        if (!setup.Valid) throw new InvalidDataException("NVIDIA's setup in the package failed its signature check. " + setup.Message);
        var catalogs = Directory.GetFiles(Path.Combine(folder, "Display.Driver"), "*.cat");
        if (catalogs.Length == 0) throw new InvalidDataException("The display driver has no signature catalog, so Windows wouldn't accept it.");
        foreach (var c in catalogs)
            if (_verify(c, null) is { Valid: false } bad) throw new InvalidDataException($"The driver's signature catalog {Path.GetFileName(c)} failed its check. {bad.Message}");
    }

    public static List<DriverSource> Sources() => Directory.EnumerateFiles(SourcesFolder, "*.json").Select(f => Json.Load<DriverSource>(f)).Where(s => s is { Id.Length: > 0 } && Safe(s.Id) == s.Id && Directory.Exists(s.Folder)).Select(s => s!).OrderByDescending(s => s.Prepared).ToList();

    // ---------- Step 7 and 8: build ----------

    public BuildManifest Build(DriverSource source, BuildPlan plan, string toolVersion, IProgress<JobProgress>? progress = null, CancellationToken ct = default)
    {
        var package = plan.Package;
        if (!Path.GetFullPath(package.Folder).Equals(Path.GetFullPath(source.Folder), StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("The plan belongs to another package.");
        // The plan may be older than the files. Nothing required may be missing, whoever made it.
        foreach (var d in plan.Parts.Where(d => !d.Keep))
        {
            if (!d.Part.Removable) throw new InvalidOperationException($"{d.Part.Name} can't be left out: {d.Part.Locked}");
            if (package.Parts.FirstOrDefault(p => plan.Kept.Contains(p.Id) && p.Needs.ContainsKey(d.Part.Id)) is { } needs) throw new InvalidOperationException($"{d.Part.Name} can't be left out while {needs.Name} is kept: {needs.Needs[d.Part.Id]}.");
        }
        var dropped = plan.Removed.SelectMany(p => p.Folders).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = Directory.EnumerateFiles(package.Folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(package.Folder, f)).Where(f => !dropped.Contains(TopFolder(f))).ToList();
        var total = files.Sum(f => new FileInfo(Path.Combine(package.Folder, f)).Length);
        var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(BuildsFolder))!).AvailableFreeSpace;
        if (total > free - (512L << 20)) throw new IOException($"The new package needs {Maintenance.FormatBytes(total)}, and {Maintenance.FormatBytes(free)} is free.");

        var id = $"{Safe(package.Version ?? "unknown")}-{plan.Preset.ToString().ToLowerInvariant()}-{DateTime.Now:yyyyMMdd-HHmmss}";
        var manifest = new BuildManifest
        {
            Id = id, Created = DateTime.Now, Tool = "Amethyst Toolkit " + toolVersion, Version = package.Version, Preset = plan.Preset, Reduced = plan.Reduced, Generation = package.Generation,
            SourceFile = source.FileName, SourceOrigin = source.Origin, SourceSha256 = source.Sha256, SourceSigner = source.Signer, Warnings = [.. plan.Warnings, .. plan.Reduced ? new[] { SignatureNote } : []],
            Parts = plan.Parts.Select(d => new BuildPart(d.Part.Id, d.Part.Name, d.Keep, d.Reason, d.Part.Bytes, d.Part.Folders, d.Part.Version)).ToList(),
        };
        void Note(string text) { manifest.Log.Add($"{DateTime.Now:HH:mm:ss} {text}"); Log.Info("Driver Builder: " + text); }
        Note($"Source {source.FileName}, SHA-256 {source.Sha256}, signed by {source.Signer}");
        foreach (var d in plan.Parts) Note($"{(d.Keep ? "Keep" : "Leave out")} {d.Part.Name} [{string.Join(", ", d.Part.Folders)}]: {d.Reason}");

        var temp = Path.Combine(BuildsFolder, "building-" + id);
        try
        {
            Directory.CreateDirectory(temp);
            long done = 0;
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                var target = Path.Combine(temp, f);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var (bytes, hash) = f.Equals("setup.cfg", StringComparison.OrdinalIgnoreCase) && dropped.Count > 0
                    ? WriteConfig(Path.Combine(package.Folder, f), target, dropped, e => { manifest.Edits.Add(e); Note(e); })
                    : Copy(Path.Combine(package.Folder, f), target, ct);
                manifest.Files.Add(new(f, bytes, hash));
                done += bytes;
                progress?.Report(new((int)(done * 90 / Math.Max(1, total)), 100, $"Copying {TopFolder(f)}…"));
            }
            Note($"Copied {manifest.Files.Count} files, {Maintenance.FormatBytes(manifest.Bytes)}");
            progress?.Report(new(92, 100, "Checking signatures in the new package…"));
            CheckSignatures(temp);
            _ = NvidiaPackage.Analyse(temp);
            Note("Setup and driver catalog signatures are valid");
            Json.Save(Path.Combine(temp, ManifestName), manifest);
            Directory.Move(temp, manifest.Folder);
            progress?.Report(new(100, 100, "Done"));
            return manifest;
        }
        catch { TryDelete(temp); throw; }
    }

    private static string TopFolder(string relative) => relative.IndexOfAny(['\\', '/']) is > 0 and var i ? relative[..i] : "";

    private static (long, string) Copy(string from, string to, CancellationToken ct)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        using var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1);
        var buffer = new byte[1 << 20];
        long bytes = 0;
        for (int n; (n = input.Read(buffer)) > 0; bytes += n) { ct.ThrowIfCancellationRequested(); sha.AppendData(buffer, 0, n); output.Write(buffer, 0, n); }
        return (bytes, Convert.ToHexStringLower(sha.GetHashAndReset()));
    }

    private static (long, string) WriteConfig(string from, string to, ISet<string> dropped, Action<string> edited)
    {
        var raw = File.ReadAllBytes(from);
        var bom = raw.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        if (!bom && (raw.AsSpan().StartsWith(Encoding.Unicode.Preamble) || raw.AsSpan().StartsWith(Encoding.BigEndianUnicode.Preamble))) throw new InvalidDataException("setup.cfg uses an encoding Amethyst doesn't edit.");
        var text = Encoding.UTF8.GetString(raw.AsSpan(bom ? 3 : 0));
        byte[] bytes = [.. bom ? Encoding.UTF8.Preamble : [], .. Encoding.UTF8.GetBytes(EditConfig(text, dropped, edited))];
        File.WriteAllBytes(to, bytes);
        return (bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    /// <summary>
    /// Setup stops when a file on its own list is missing. Takes the files in the left-out folders off that list, and nothing
    /// else: the text settings with the same names are still read.
    /// </summary>
    internal static string EditConfig(string text, ISet<string> dropped, Action<string> edited)
    {
        var strings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(text, @"<string\b[^>]*?\bname\s*=\s*""([^""]+)""[^>]*?\bvalue\s*=\s*""([^""]*)""")) strings.TryAdd(m.Groups[1].Value, m.Groups[2].Value);
        return Regex.Replace(text, @"[ \t]*<file\b[^>]*?\bname\s*=\s*""([^""]+)""[^>]*?/>[ \t]*(\r?\n)?", m =>
        {
            var name = m.Groups[1].Value;
            for (var i = 0; i < 5 && name.Contains("${{"); i++) name = Regex.Replace(name, @"\$\{\{(\w+)\}\}", s => strings.GetValueOrDefault(s.Groups[1].Value, ""));
            if (!dropped.Contains(TopFolder(name.TrimStart('.', '\\', '/')))) return m.Value;
            edited($"setup.cfg: took {name} off the list of files setup looks for");
            return "";
        });
    }

    // ---------- Checking, saving, cleaning up ----------

    public static List<BuildManifest> Builds() => Directory.EnumerateDirectories(BuildsFolder).Where(d => !Path.GetFileName(d).StartsWith("building-", StringComparison.Ordinal)).Select(LoadManifest).Where(m => m != null).Select(m => m!).OrderByDescending(m => m.Created).ToList();

    /// <summary>A build's manifest. Null when it has none, or when it belongs to another folder.</summary>
    public static BuildManifest? LoadManifest(string folder) => Json.Load<BuildManifest>(Path.Combine(folder, ManifestName)) is { } m && m.Id == Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) ? m : null;

    /// <summary>
    /// Compares a build with its manifest: every file present and unchanged, nothing added, signatures valid. Returns what is
    /// wrong, or an empty list.
    /// </summary>
    public List<string> Verify(string folder, IProgress<JobProgress>? progress = null, CancellationToken ct = default)
    {
        if (LoadManifest(folder) is not { } manifest) return ["The package's manifest is missing or can't be read."];
        var problems = new List<string>();
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.Combine(root, ManifestName) };
        long done = 0, total = Math.Max(1, manifest.Bytes);
        foreach (var f in manifest.Files)
        {
            var path = Path.GetFullPath(Path.Combine(root, f.Path));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { problems.Add($"The manifest names a file outside the package: {f.Path}"); continue; }
            listed.Add(path);
            if (!File.Exists(path)) problems.Add($"Missing: {f.Path}");
            else if (new FileInfo(path).Length != f.Bytes || Hash(path, ct) != f.Sha256) problems.Add($"Changed: {f.Path}");
            done += f.Bytes;
            progress?.Report(new((int)(done * 100 / total), 100, "Checking the package…"));
        }
        problems.AddRange(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(f => !listed.Contains(f)).Select(f => $"Added later: {Path.GetRelativePath(root, f)}"));
        if (problems.Count == 0)
            try { CheckSignatures(folder); }
            catch (Exception ex) when (ex is InvalidDataException or IOException) { problems.Add(ex.Message); }
        return problems;
    }

    /// <summary>Saves a build as one ZIP file. The file appears under its name only once it is complete.</summary>
    public static void ExportZip(BuildManifest build, string target, IProgress<JobProgress>? progress = null, CancellationToken ct = default)
    {
        var partial = target + ".partial";
        try
        {
            using (var zip = new ZipArchive(new FileStream(partial, FileMode.Create), ZipArchiveMode.Create))
            {
                long done = 0;
                foreach (var f in build.Files.Select(f => f.Path).Append(ManifestName))
                {
                    ct.ThrowIfCancellationRequested();
                    var path = Path.Combine(build.Folder, f);
                    zip.CreateEntryFromFile(path, $"{build.Id}/{f.Replace('\\', '/')}", CompressionLevel.Fastest);
                    done += new FileInfo(path).Length;
                    progress?.Report(new((int)Math.Min(100, done * 100 / Math.Max(1, build.Bytes)), 100, "Saving…"));
                }
            }
            File.Move(partial, target, overwrite: true);
        }
        catch { try { File.Delete(partial); } catch (IOException ex) { Log.Warn(ex.Message); } throw; }
    }

    public static void Delete(BuildManifest build) => DriverPackages.DeleteDirectory(Inside(BuildsFolder, build.Folder));

    /// <summary>Deletes unpacked originals, and anything an interrupted run left. Finished builds and downloads stay. Returns the bytes freed.</summary>
    public static long CleanTemporary()
    {
        long freed = 0;
        foreach (var d in Temporary())
        {
            var size = Size(d);
            if (File.Exists(d + ".json")) File.Delete(d + ".json"); // first, so that a half-deleted folder isn't taken for a whole one
            DriverPackages.DeleteDirectory(d);
            freed += size;
        }
        Log.Info($"Driver Builder: cleaned up {Maintenance.FormatBytes(freed)}");
        return freed;
    }

    public static long TemporaryBytes() => Temporary().Sum(Size);

    /// <summary>Unpacked originals, builds that were never finished, and packages unpacked to be installed.</summary>
    private static IEnumerable<string> Temporary() => [.. Directory.GetDirectories(SourcesFolder), .. Directory.GetDirectories(BuildsFolder, "building-*"), .. Directory.Exists(DriverPackages.PackagesFolder) ? Directory.GetDirectories(DriverPackages.PackagesFolder, "nvidia-*") : []];

    private static long Size(string folder) => new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);

    internal static string Inside(string root, string path)
    {
        var full = Path.GetFullPath(path);
        return full.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : throw new InvalidOperationException("That folder isn't Amethyst's.");
    }

    internal static string Safe(string s) => string.Concat(s.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-')).Trim('.') is { Length: > 0 } r ? r : "unknown";

    internal static string Hash(string file, CancellationToken ct = default)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 20];
        for (int n; (n = s.Read(buffer)) > 0;) { ct.ThrowIfCancellationRequested(); sha.AppendData(buffer, 0, n); }
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    private static void TryDelete(string folder)
    {
        try { DriverPackages.DeleteDirectory(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Removing {folder}: {ex.Message}"); }
    }

    private sealed class Direct(Action<double> report) : IProgress<double> { public void Report(double value) => report(value); }
}
