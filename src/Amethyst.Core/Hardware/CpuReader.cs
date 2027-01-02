using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text.RegularExpressions;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.SystemInfo;

namespace Amethyst.Core.HardwareInfo;

/// <summary>The processor. Null: Windows and the firmware don't say.</summary>
public sealed record CpuData
{
    public string? Name { get; init; }
    public string? Maker { get; init; }
    public string? Microarchitecture { get; init; }
    public string? InstructionSet { get; init; }
    public string? Identifier { get; init; }
    public int? Cores { get; init; }
    public int? Threads { get; init; }
    /// <summary>Cores per efficiency class, most powerful first. One entry on processors with a single kind of core.</summary>
    public IReadOnlyList<int> CoreGroups { get; init; } = [];
    public int? BaseMhz { get; init; }
    /// <summary>What the firmware states as the processor's maximum. Some boards state a round number instead of the real boost clock.</summary>
    public int? FirmwareMaxMhz { get; init; }
    public string? Socket { get; init; }
    public long? L1 { get; init; }
    public long? L2 { get; init; }
    public long? L3 { get; init; }
    public IReadOnlyList<string> Features { get; init; } = [];
}

public static class CpuReader
{
    public static CpuData Read(IReadOnlyList<SmbiosStructure> firmware)
    {
        var cpu = firmware.FirstOrDefault(s => s.Type == 4 && s.Byte(0x05) == 3); // 3: central processor
        var topology = Topology();
        var vendor = Bios.BiosHardware.VendorName(SystemInfo.Hardware.CpuVendorId);
        return new CpuData
        {
            Name = SmbiosStructure.Clean(Regex.Replace(SystemInfo.Hardware.CpuName, @"\s+", " ")), Maker = SmbiosStructure.Clean(vendor),
            Microarchitecture = Codename(SystemInfo.Hardware.CpuVendorId, SystemInfo.Hardware.CpuIdentifier), Identifier = SmbiosStructure.Clean(SystemInfo.Hardware.CpuIdentifier),
            InstructionSet = RuntimeInformation.OSArchitecture switch { Architecture.X64 => "x86-64", Architecture.Arm64 => "ARM64", var a => a.ToString() },
            Cores = topology?.Cores.Count is > 0 and var c ? c : null, Threads = topology?.Threads is > 0 and var t ? t : null,
            CoreGroups = topology?.Cores.GroupBy(x => x).OrderByDescending(g => g.Key).Select(g => g.Count()).ToList() ?? [],
            BaseMhz = SystemInfo.Hardware.CpuMhz, FirmwareMaxMhz = cpu?.Word(0x14) is > 0 and var m ? m : null, Socket = cpu?.Text(0x04),
            L1 = topology?.Cache(1), L2 = topology?.Cache(2), L3 = topology?.Cache(3), Features = Features(),
        };
    }

    private static List<string> Features()
    {
        var list = new List<string>();
        void Add(bool on, string name) { if (on) list.Add(name); }
        Add(Sse42.IsSupported, "SSE4.2"); Add(Avx.IsSupported, "AVX"); Add(Avx2.IsSupported, "AVX2"); Add(Avx512F.IsSupported, "AVX-512"); Add(Fma.IsSupported, "FMA3"); Add(Aes.IsSupported, "AES");
        return list;
    }

    private sealed class Layout
    {
        public readonly List<byte> Cores = [];
        public int Threads;
        public readonly long[] Bytes = new long[5];
        public long? Cache(int level) => Bytes[level] > 0 ? Bytes[level] : null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(int relationship, byte[]? buffer, ref uint length);

    /// <summary>Cores with their efficiency class, threads, and the caches added up over the whole processor.</summary>
    private static Layout? Topology()
    {
        const int Everything = 0xFFFF;
        uint size = 0;
        GetLogicalProcessorInformationEx(Everything, null, ref size);
        if (size == 0) return null;
        var b = new byte[size];
        if (!GetLogicalProcessorInformationEx(Everything, b, ref size)) { Log.Warn("Processor layout: error " + Marshal.GetLastWin32Error()); return null; }
        var layout = new Layout();
        for (var at = 0; at + 8 <= size;)
        {
            int kind = BitConverter.ToInt32(b, at), length = BitConverter.ToInt32(b, at + 4);
            if (length < 8 || at + length > size) break;
            if (kind == 0) // RelationProcessorCore
            {
                layout.Cores.Add(b[at + 9]);
                var groups = BitConverter.ToUInt16(b, at + 30);
                for (var g = 0; g < groups && 32 + g * 16 + 8 <= length; g++) layout.Threads += System.Numerics.BitOperations.PopCount(BitConverter.ToUInt64(b, at + 32 + g * 16));
            }
            else if (kind == 2 && b[at + 8] is >= 1 and <= 4 and var level) layout.Bytes[level] += BitConverter.ToUInt32(b, at + 12); // RelationCache
            at += length;
        }
        return layout.Cores.Count > 0 ? layout : null;
    }

    /// <summary>
    /// The design behind a processor, from the family and model it identifies itself with. Only numbers that are published for
    /// one design are listed; anything else is null.
    /// </summary>
    public static string? Codename(string vendor, string identifier)
    {
        var m = Regex.Match(identifier, @"Family (\d+) Model (\d+)");
        if (!m.Success) return null;
        int family = int.Parse(m.Groups[1].Value), model = int.Parse(m.Groups[2].Value);
        if (vendor.Contains("AMD", StringComparison.OrdinalIgnoreCase))
            return (family, model) switch
            {
                (0x17, 0x08 or 0x18) => "Zen+", (0x17, <= 0x2F) => "Zen", (0x17, >= 0x30 and <= 0x4F or >= 0x60 and <= 0x7F or 0x90 or 0x91 or 0x98 or >= 0xA0 and <= 0xAF) => "Zen 2",
                (0x19, <= 0x0F or >= 0x20 and <= 0x2F or >= 0x50 and <= 0x5F) => "Zen 3", (0x19, >= 0x40 and <= 0x4F) => "Zen 3+",
                (0x19, >= 0x10 and <= 0x1F or >= 0x60 and <= 0x7F) => "Zen 4", (0x19, >= 0xA0 and <= 0xAF) => "Zen 4c",
                (0x1A, <= 0x2F or >= 0x40 and <= 0x4F or >= 0x60 and <= 0x7F) => "Zen 5", _ => null,
            };
        if (vendor.Contains("Intel", StringComparison.OrdinalIgnoreCase) && family == 6)
            return model switch
            {
                0x2A => "Sandy Bridge", 0x3A => "Ivy Bridge", 0x3C or 0x45 or 0x46 => "Haswell", 0x3D or 0x47 => "Broadwell", 0x4E or 0x5E => "Skylake", 0x8E => "Kaby Lake family", 0x9E => "Kaby Lake or Coffee Lake",
                0xA5 or 0xA6 => "Comet Lake", 0xA7 => "Rocket Lake", 0x7E => "Ice Lake", 0x8C or 0x8D => "Tiger Lake", 0x97 or 0x9A => "Alder Lake", 0xB7 or 0xBA or 0xBF => "Raptor Lake",
                0xAA or 0xAC => "Meteor Lake", 0xBD => "Lunar Lake", 0xC5 or 0xC6 => "Arrow Lake", 0xCC => "Panther Lake", _ => null,
            };
        return null;
    }
}
