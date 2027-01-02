using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Amethyst.Core.Gpu;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.SystemInfo;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.HardwareInfo;

/// <summary>One thing about a component. No value means nobody reports it, and <see cref="Why"/> says why when that is known.</summary>
public sealed record HwFact(string Label, string? Value, string? Why = null)
{
    public bool Known => !string.IsNullOrWhiteSpace(Value);
    public string Text => Known ? Value! : Why ?? "Not reported";
}

/// <summary>A component: what matters in <see cref="Facts"/>, the rest in <see cref="More"/>.</summary>
public sealed record HwCard(string Title, string Summary, IReadOnlyList<HwFact> Facts, IReadOnlyList<HwFact> More)
{
    /// <summary>Something Windows or the device itself says is wrong.</summary>
    public string? Problem { get; init; }
}

public sealed record HwSection(string Key, string Title, IReadOnlyList<HwCard> Cards, string? Error = null);

/// <summary>A network adapter that is really in the PC.</summary>
public sealed record NetAdapterData(string Name, string Connection, string Type, bool Connected, long? BitsPerSecond, string? DriverVersion, DateTime? DriverDate, string? DriverProvider, string? Maker, string? Problem);

public sealed record BoardData
{
    public string? Maker { get; init; }
    public string? Model { get; init; }
    public string? Revision { get; init; }
    public string? System { get; init; }
    public string? Chipset { get; init; }
    public string? ChipsetSource { get; init; }
    public string? BiosMaker { get; init; }
    public string? BiosVersion { get; init; }
    public string? BiosDate { get; init; }
    public bool? Uefi { get; init; }
    public bool? SecureBoot { get; init; }
}

/// <summary>
/// The PC's hardware as sections of labelled facts, shown by the Hardware pages. Every builder takes plain data, so what
/// happens when something isn't reported is tested without the hardware. No serial number, address or computer name is read.
/// </summary>
public sealed class HardwareInventory
{
    public const string Cpu = "cpu", Gpu = "gpu", Memory = "memory", Board = "board", Storage = "storage", Network = "network", Windows = "windows";

    public IReadOnlyList<HwSection> Sections { get; init; } = [];
    public HwSection Section(string key) => Sections.First(s => s.Key == key);

    private static HardwareInventory? _last;
    private static readonly object Gate = new();

    /// <summary>The last reading, or a new one. Kept for the session, like Windows' own summary; Refresh reads again.</summary>
    public static HardwareInventory Get(bool refresh = false)
    {
        lock (Gate) return !refresh && _last != null ? _last : _last = ReadAll();
    }

    private static HardwareInventory ReadAll()
    {
        List<SmbiosStructure> firmware = [];
        List<DeviceInfo> devices = [];
        try { firmware = Smbios.Read(); } catch (Exception ex) { Log.Warn("SMBIOS: " + ex.Message); }
        try { devices = DeviceInventory.List(); } catch (Exception ex) { Log.Warn("Devices: " + ex.Message); }
        return new HardwareInventory
        {
            Sections =
            [
                Read(Cpu, "Processor", () => [CpuCard(CpuReader.Read(firmware))]),
                Read(Gpu, "Graphics", () => [.. GpuReader.Read(devices).Select(GpuCard), .. DisplayReader.Read().Select(DisplayCard)]),
                Read(Memory, "Memory", () => MemoryCards(SystemInfoService.Collect().MemoryBytes, MemoryModules.Read(), MaxMemory(firmware))),
                Read(Board, "Motherboard", () => [BoardCard(ReadBoard(firmware, devices))]),
                Read(Storage, "Storage", () => StorageDevices.List().Select(StorageCard)),
                Read(Network, "Network", () => Adapters(devices).Select(NetworkCard)),
                Read(Windows, "Windows", () => [WindowsCard()]),
            ],
        };
    }

    /// <summary>A part that can't be read says so and leaves the others alone.</summary>
    internal static HwSection Read(string key, string title, Func<IEnumerable<HwCard>> read)
    {
        try { return new(key, title, read().ToList()); }
        catch (Exception ex) { Log.Error("Hardware, " + title, ex); return new(key, title, [], ex.Message); }
    }

    private static string Join(string separator, params string?[] parts) => string.Join(separator, parts.Where(p => !string.IsNullOrWhiteSpace(p)));
    private static string? Size(long? bytes) => bytes is > 0 and var b ? Maintenance.FormatBytes(b) : null;
    private static string? Ghz(int? mhz) => mhz is { } m ? $"{m / 1000.0:0.00} GHz" : null;
    private static string? YesNo(bool? b, string yes = "Yes", string no = "No") => b switch { true => yes, false => no, _ => null };

    // ---------- Processor ----------

    public static HwCard CpuCard(CpuData c)
    {
        var groups = c.CoreGroups.Count > 1 ? $" ({string.Join(" + ", c.CoreGroups)} by performance class)" : "";
        return new(c.Name ?? "Processor", Join(", ", c.Cores is { } n ? $"{n} cores" : null, c.Threads is { } t ? $"{t} threads" : null, Ghz(c.BaseMhz) is { } g ? g + " base" : null),
        [
            new("Manufacturer", c.Maker), new("Model", c.Name), new("Architecture", Join(", ", c.Microarchitecture, c.InstructionSet) is { Length: > 0 } a ? a : null),
            new("Cores", c.Cores is { } k ? k + groups : null), new("Threads", c.Threads?.ToString()), new("Base speed", Ghz(c.BaseMhz)),
            new("Maximum speed", Ghz(c.FirmwareMaxMhz) is { } max ? max + " according to the firmware" : null),
        ],
        [
            new("L1 cache", Size(c.L1) is { } l1 ? l1 + ", all cores together" : null), new("L2 cache", Size(c.L2) is { } l2 ? l2 + ", all cores together" : null), new("L3 cache", Size(c.L3)), new("Socket", c.Socket),
            new("Instruction sets", c.Features.Count > 0 ? string.Join(", ", c.Features) : null), new("Identifier", c.Identifier),
            new("Temperature", null, "Not shown: Windows has no reliable source without a kernel driver"),
        ]);
    }

    // ---------- Graphics ----------

    private static string? LinkText((int Generation, int Lanes)? l) => l is { } v ? $"PCIe {v.Generation}.0 x{v.Lanes}" : null;

    public static HwCard GpuCard(GpuData g) => new(g.Name, Join(", ", Size(g.VideoMemory) is { } m ? m + " video memory" : null, g.DriverVersion is { } d ? "driver " + d : null),
    [
        new("Manufacturer", g.Vendor switch { GpuVendor.Nvidia => "NVIDIA", GpuVendor.Amd => "AMD", GpuVendor.Intel => "Intel", _ => null }), new("Model", g.Name),
        new("Architecture", g.Architecture == null ? null : g.ArchitectureFromName ? g.Architecture + " (from the product name)" : g.Architecture), new("Video memory", Size(g.VideoMemory) is { } vm ? vm + (Size(g.UsableMemory) is { } u && u != vm ? $", {u} usable by programs" : "") : null),
        new("Driver", g.DriverVersion == null ? null : g.DriverVersion == g.WindowsDriverVersion ? g.DriverVersion : $"{g.DriverVersion} (Windows: {g.WindowsDriverVersion})"), new("Driver date", g.DriverDate?.ToString("yyyy-MM-dd")),
        new("Direct3D feature level", g.FeatureLevel), new("Connection", LinkText(g.Link) is { } now ? now + (g.MaxLink is { } max && max != g.Link ? $" now, up to {LinkText(max)}. Cards slow the link down when idle" : "") : null),
    ],
    [
        new("Shared memory", Size(g.SharedMemory) is { } s ? $"Up to {s} of main memory" : null), new("Hardware id", g.DeviceId), new("Driver from", g.DriverProvider),
        new("Video BIOS", g.VideoBios, g.Vendor == GpuVendor.Nvidia ? null : "Only read from NVIDIA's driver"),
    ]) { Problem = g.Problem };

    public static HwCard DisplayCard(DisplayData d)
    {
        var e = d.Edid;
        var mode = d.Width is { } w && d.Height is { } h ? $"{w} × {h}" : null;
        var hz = d.Hz is { } r ? $"{Math.Round(r, 2):0.##} Hz" : null;
        var vrr = e?.Vrr is { } v ? v.How + (v.Min is { } lo && v.Max is { } hi ? $", {lo} to {hi} Hz" : "") : null;
        return new(d.Name ?? "Screen", Join(", ", mode, hz, d.HdrOn == true ? "HDR on" : null),
        [
            new("Model", Join(" ", e?.Maker, d.Name) is { Length: > 0 } n ? n : null), new("Resolution", mode), new("Refresh rate", hz == null ? null : d.MaxHz is { } max && d.Hz is { } now && max > now + 1 ? $"{hz}, can show {max} Hz at this resolution" : hz),
            new("HDR", d.HdrSupported switch { true => d.HdrOn == true ? "Supported, on" : "Supported, off", false => "Not supported on this connection", _ => null }),
            new("Variable refresh", vrr, e == null ? "The screen's description couldn't be read" : "The screen doesn't announce it in the data Windows keeps"), new("Connection", d.Connector),
        ],
        [
            new("Colour depth", d.BitsPerChannel is { } b ? $"{b} bits per channel" : null), new("Size", e?.DiagonalInches is { } i ? $"{i:0.#} inches" : null), new("Year made", e?.Year?.ToString()),
            new("Accepted refresh range", e?.Range is { } range ? $"{range.Min} to {range.Max} Hz" : null), new("HDR10 input", YesNo(e?.Hdr10, "Announced by the screen", "Not announced by the screen")),
        ]);
    }

    // ---------- Memory ----------

    /// <summary>The most memory the firmware says the board takes.</summary>
    private static long? MaxMemory(IReadOnlyList<SmbiosStructure> firmware)
    {
        var arrays = firmware.Where(s => s.Type == 16 && s.Byte(0x05) == 3).ToList(); // 3: system memory
        long total = 0;
        foreach (var a in arrays) total += a.DWord(0x07) is { } kb && kb != 0x80000000 ? (long)kb << 10 : a.DWord(0x0F) is { } low && a.DWord(0x13) is { } high ? (long)((ulong)high << 32 | low) : 0;
        return total > 0 ? total : null;
    }

    public static IEnumerable<HwCard> MemoryCards(long installed, (List<MemoryModule> Modules, int Slots) m, long? max)
    {
        var speeds = m.Modules.Select(x => x.SpeedMts).Distinct().ToList();
        var types = string.Join(" and ", m.Modules.Select(x => x.Type).Where(t => t.Length > 0).Distinct());
        yield return new($"{Size(installed) ?? "Unknown amount"} {types}".Trim(), Join(", ", m.Modules.Count > 0 ? $"{m.Modules.Count} module{(m.Modules.Count == 1 ? "" : "s")}" : null, speeds is [{ } only] ? $"{only} MT/s" : null),
        [
            new("Installed", Size(installed)), new("Type", types.Length > 0 ? types : null), new("Modules", m.Modules.Count > 0 ? string.Join(" + ", m.Modules.Select(x => Size(x.Bytes))) : null), new("Slots", m.Slots > 0 ? $"{m.Modules.Count} of {m.Slots} used" : null),
            new("Speed", speeds.Count == 0 || speeds.Contains(null) ? null : string.Join(" and ", speeds.Select(s => s + " MT/s"))), new("Timings", null, "Not available: Windows and the firmware table don't give them. Reading them takes a kernel driver, which Amethyst doesn't install"),
        ],
        [new("Most the board takes", Size(max) is { } x ? x + " according to the firmware" : null)]);
        foreach (var d in m.Modules)
            yield return new(d.Slot.Length > 0 ? d.Slot : "Module", Join(", ", Size(d.Bytes), SmbiosStructure.Clean(d.Maker), SmbiosStructure.Clean(d.Part)),
            [
                new("Capacity", Size(d.Bytes)), new("Type", Join(" ", d.Type, d.FormFactor) is { Length: > 0 } t ? t : null), new("Speed now", d.SpeedMts is { } v ? v + " MT/s" : null),
                new("Speed without a profile", d.StandardMts is { } s ? s + " MT/s" : null), new("Manufacturer", SmbiosStructure.Clean(d.Maker)), new("Part number", SmbiosStructure.Clean(d.Part)),
            ],
            [new("Ranks", d.Ranks?.ToString()), new("Voltage", d.Millivolts is { } mv ? $"{mv / 1000.0:0.00} V" : null), new("ECC on the bus", YesNo(d.Ecc))]);
    }

    // ---------- Motherboard ----------

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetFirmwareType(out int type);

    private static BoardData ReadBoard(IReadOnlyList<SmbiosStructure> firmware, IReadOnlyList<DeviceInfo> devices)
    {
        static string? Key(string name) => SmbiosStructure.Clean(SystemInfo.Hardware.Bios(name));
        var board = firmware.FirstOrDefault(s => s.Type == 2);
        var model = board?.Text(0x05) ?? Key("BaseBoardProduct");
        var (chipset, source) = FindChipset(model, devices.Where(d => d.InstanceId.StartsWith("PCI", StringComparison.OrdinalIgnoreCase)).Select(d => d.Name));
        return new BoardData
        {
            Maker = board?.Text(0x04) ?? Key("BaseBoardManufacturer"), Model = model, Revision = board?.Text(0x06) ?? Key("BaseBoardVersion"), System = Join(" ", Key("SystemManufacturer"), Key("SystemProductName")) is { Length: > 0 } s ? s : null,
            Chipset = chipset, ChipsetSource = source, BiosMaker = Key("BIOSVendor"), BiosVersion = Key("BIOSVersion"), BiosDate = Key("BIOSReleaseDate") is { } d ? Bios.BiosHardware.IsoDate(d) : null,
            Uefi = GetFirmwareType(out var type) && type is 1 or 2 ? type == 2 : null, SecureBoot = SystemInfo.Hardware.SecureBoot,
        };
    }

    /// <summary>
    /// Intel names its chipset in the devices it puts on the PCI bus. AMD doesn't, but board makers put it in the model name.
    /// The answer says which of the two it came from.
    /// </summary>
    public static (string? Chipset, string? Source) FindChipset(string? board, IEnumerable<string> pciDevices)
    {
        const string Chip = @"\b([ZBHXWQCAM]\d{2,3}[A-Z]?)\b";
        foreach (var name in pciDevices.Where(n => Regex.IsMatch(n, "chipset|LPC|eSPI", RegexOptions.IgnoreCase) && n.Contains("Intel", StringComparison.OrdinalIgnoreCase)))
            if (Regex.Match(name, Chip) is { Success: true } m) return ("Intel " + m.Groups[1].Value, "from its PCI devices");
        if (board != null && Regex.Match(board, @"(?<![A-Z0-9])((?:TRX|WRX)\d{2}|[ZBHXWQA]\d{3}E?)(?![0-9])", RegexOptions.IgnoreCase) is { Success: true } b) return (b.Groups[1].Value.ToUpperInvariant(), "from the board's name");
        return (null, null);
    }

    public static HwCard BoardCard(BoardData b) => new(Join(" ", b.Maker, b.Model) is { Length: > 0 } name ? name : "Motherboard", Join(", ", b.Chipset is { } c ? c + " chipset" : null, b.BiosVersion is { } v ? "BIOS " + v : null),
    [
        new("Manufacturer", b.Maker), new("Model", b.Model), new("Chipset", b.Chipset == null ? null : $"{b.Chipset} ({b.ChipsetSource})"), new("BIOS version", b.BiosVersion), new("BIOS date", b.BiosDate), new("Secure Boot", YesNo(b.SecureBoot, "On", "Off")),
    ],
    [new("Revision", b.Revision), new("BIOS maker", b.BiosMaker), new("Starts in", b.Uefi switch { true => "UEFI mode", false => "Legacy BIOS mode", _ => null }), new("System", b.System)]);

    // ---------- Storage ----------

    public static HwCard StorageCard(StorageDevice d) => new(d.Model, Join(", ", Size(d.Bytes), d.Kind, d.Letters),
    [
        new("Model", d.Model), new("Capacity", Size(d.Bytes)), new("Interface", d.Bus.Length > 0 ? d.Bus : null), new("Type", d.Kind == "Drive" ? null : d.Kind), new("Health", d.Health == DiskHealth.Unknown ? null : d.Health.ToString(), d.HealthDetail),
        new("Firmware", d.Firmware.Length > 0 ? d.Firmware : null),
    ],
    [
        new("Drive letters", d.Letters.Length > 0 ? d.Letters : null, "None"), new("Health detail", d.Health == DiskHealth.Unknown ? null : d.HealthDetail), new("Temperature", d.Nvme?.TemperatureC is { } t ? $"{t} °C when this was read" : null),
        new("Rated writes used", d.Nvme is { } n ? n.WearPercent + "%" : null), new("Written so far", Size(d.Nvme?.BytesWritten)), new("Time powered on", d.Nvme is { } p ? $"{p.PowerOnHours:N0} hours" : null), new("Media errors", d.Nvme?.MediaErrors.ToString("N0")),
    ]) { Problem = d.Health is DiskHealth.Failing or DiskHealth.Warning ? d.HealthDetail : null };

    // ---------- Network ----------

    private static List<NetAdapterData> Adapters(IReadOnlyList<DeviceInfo> devices)
    {
        // Windows lists VPNs, virtual switches and its own miniports as adapters too. Real ones sit on a bus.
        var real = devices.Where(d => d.Kind == DeviceKind.Network && Regex.IsMatch(d.InstanceId, @"^(PCI|USB|SD|PCMCIA)\\", RegexOptions.IgnoreCase)).ToList();
        var live = NetworkInterface.GetAllNetworkInterfaces();
        return real.Select(d =>
        {
            var n = live.FirstOrDefault(x => x.Description.Equals(d.Name, StringComparison.OrdinalIgnoreCase));
            var up = n?.OperationalStatus == OperationalStatus.Up;
            return new NetAdapterData(d.Name, n?.Name ?? "", n?.NetworkInterfaceType switch { NetworkInterfaceType.Wireless80211 => "Wi-Fi", NetworkInterfaceType.Ethernet => "Ethernet", null => "", var t => t.ToString()! }, up, up && n!.Speed > 0 ? n.Speed : null,
                SmbiosStructure.Clean(d.DriverVersion), d.DriverDate, SmbiosStructure.Clean(d.DriverProvider), SmbiosStructure.Clean(d.Maker), d.Problem);
        }).OrderByDescending(a => a.Connected).ToList();
    }

    private static string? Speed(long? bits) => bits switch { null => null, >= 1_000_000_000 and var b => $"{b / 1e9:0.##} Gbit/s", var b => $"{b / 1e6:0.#} Mbit/s" };

    public static HwCard NetworkCard(NetAdapterData n) => new(n.Name, Join(", ", n.Type, n.Connected ? "connected" : "not connected", Speed(n.BitsPerSecond)),
    [
        new("Type", n.Type.Length > 0 ? n.Type : null), new("Status", n.Connected ? "Connected" : "Not connected"), new("Link speed", Speed(n.BitsPerSecond), n.Connected ? null : "Not connected"), new("Driver version", n.DriverVersion),
        new("Driver date", n.DriverDate?.ToString("yyyy-MM-dd")), new("Driver from", n.DriverProvider),
    ],
    [new("Maker", n.Maker), new("Connection name", n.Connection.Length > 0 ? n.Connection : null)]) { Problem = n.Problem };

    // ---------- Windows ----------

    private static HwCard WindowsCard() => new(WindowsVersion.ProductName, Join(", ", WindowsVersion.DisplayVersion, "build " + WindowsVersion.Build),
    [
        new("Version", Join(" ", WindowsVersion.ProductName, WindowsVersion.DisplayVersion)), new("Build", $"{WindowsVersion.Build}.{WindowsVersion.Ubr}"), new("Architecture", RuntimeInformation.OSArchitecture switch { Architecture.X64 => "64-bit (x64)", Architecture.Arm64 => "64-bit (ARM64)", var a => a.ToString() }),
        new("Edition", SmbiosStructure.Clean(WindowsVersion.Edition)),
    ], []);

    public string ToText()
    {
        var sb = new System.Text.StringBuilder($"Amethyst Toolkit hardware report, {DateTime.Now:yyyy-MM-dd HH:mm}\n");
        foreach (var s in Sections)
        {
            sb.Append($"\n{s.Title}\n");
            if (s.Error != null) sb.Append($"  Couldn't be read: {s.Error}\n");
            foreach (var c in s.Cards)
            {
                sb.Append($"  {c.Title}\n");
                foreach (var f in c.Facts.Concat(c.More)) sb.Append($"    {f.Label}: {f.Text}\n");
            }
        }
        return sb.ToString().ReplaceLineEndings();
    }
}
