using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Amethyst.Core.Gpu;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Nvidia;
using Amethyst.Core.SystemInfo;

namespace Amethyst.Core.HardwareInfo;

/// <summary>A graphics card or the graphics part of a processor. Null: nobody reports it.</summary>
public sealed record GpuData
{
    public string Name { get; init; } = "";
    public GpuVendor Vendor { get; init; }
    public string? Architecture { get; init; }
    /// <summary>The architecture comes from the product's name, because the driver didn't say.</summary>
    public bool ArchitectureFromName { get; init; }
    public long? VideoMemory { get; init; }
    /// <summary>What the driver leaves for programs, when that is less than the card has.</summary>
    public long? UsableMemory { get; init; }
    public long? SharedMemory { get; init; }
    public string? DeviceId { get; init; }
    public string? DriverVersion { get; init; }
    public string? WindowsDriverVersion { get; init; }
    public DateTime? DriverDate { get; init; }
    public string? DriverProvider { get; init; }
    public string? VideoBios { get; init; }
    public string? FeatureLevel { get; init; }
    public (int Generation, int Lanes)? Link { get; init; }
    public (int Generation, int Lanes)? MaxLink { get; init; }
    public string? Problem { get; init; }
}

/// <summary>Graphics hardware, from the device registry, DXGI, Direct3D and (for NVIDIA cards) the driver's NVAPI.</summary>
public static unsafe class GpuReader
{
    public static List<GpuData> Read(IReadOnlyList<DeviceInfo> devices)
    {
        var adapters = GpuDetection.Adapters();
        var dxgi = Try(Dxgi, [], "DXGI");
        var nvidia = adapters.Any(a => a.Vendor == GpuVendor.Nvidia) ? Try(Nvapi.GetGpus, [], "NVAPI") : [];
        var summary = SystemInfoService.Collect().Gpus;
        var used = new HashSet<string>();
        var list = new List<GpuData>();
        foreach (var a in adapters)
        {
            var (vendor, device) = PciIds(a.DeviceId);
            var node = devices.FirstOrDefault(d => d.Kind == DeviceKind.Graphics && PciIds(d.InstanceId) == (vendor, device) && vendor != null && used.Add(d.InstanceId));
            var dx = dxgi.FirstOrDefault(x => x.Vendor == vendor && x.Device == device);
            var nv = nvidia.FirstOrDefault(n => n.Device == device);
            var fromDriver = a.Vendor == GpuVendor.Nvidia ? NvidiaArchitecture(nv.Architecture) : null;
            // DXGI counts what programs can use; the driver's own entry is the memory on the card.
            var onCard = summary.FirstOrDefault(g => g.Name == a.Name)?.MemoryBytes is > 0 and var m ? m : (long?)null;
            var usable = dx?.Dedicated > 0 ? dx.Dedicated : (long?)null;
            list.Add(new GpuData
            {
                Name = a.Name, Vendor = a.Vendor, Architecture = fromDriver ?? ArchitectureFromName(a.Name), ArchitectureFromName = fromDriver == null,
                // A processor's graphics borrow main memory; the small carve-out the driver reports isn't video memory of its own.
                VideoMemory = onCard > usable ? onCard : usable ?? onCard, UsableMemory = onCard > usable ? usable : null, SharedMemory = dx?.Shared > 0 ? dx.Shared : null,
                DeviceId = vendor != null ? $"VEN_{vendor:X4} DEV_{device:X4}" : null, DriverVersion = a.DisplayVersion.Length > 0 ? a.DisplayVersion : null, WindowsDriverVersion = a.WindowsDriverVersion.Length > 0 ? a.WindowsDriverVersion : null,
                DriverDate = DeviceInventory.ParseDate(a.DriverDate), DriverProvider = node?.DriverProvider is { Length: > 0 } p ? p : null, VideoBios = nv.VideoBios, FeatureLevel = dx?.FeatureLevel,
                Link = node == null ? null : Link(node.InstanceId, 9, 10), MaxLink = node == null ? null : Link(node.InstanceId, 11, 12), Problem = node?.Problem,
            });
        }
        return list;
    }

    private static T Try<T>(Func<T> read, T fallback, string what)
    {
        try { return read(); }
        catch (Exception ex) { Log.Warn($"Graphics hardware, {what}: {ex.Message}"); return fallback; }
    }

    /// <summary>Vendor and device number in a PCI id such as "PCI\VEN_10DE&amp;DEV_2C05&amp;…".</summary>
    public static (int? Vendor, int? Device) PciIds(string id)
    {
        var m = Regex.Match(id, @"VEN_([0-9A-F]{4})&DEV_([0-9A-F]{4})", RegexOptions.IgnoreCase);
        return m.Success ? (Convert.ToInt32(m.Groups[1].Value, 16), Convert.ToInt32(m.Groups[2].Value, 16)) : (null, null);
    }

    public static string? NvidiaArchitecture(uint id) => (id & 0xFFFFFFF0) switch
    {
        0xE0 or 0xF0 or 0x100 => "Kepler", 0x110 or 0x120 => "Maxwell", 0x130 => "Pascal", 0x140 => "Volta", 0x160 => "Turing", 0x170 => "Ampere", 0x190 => "Ada Lovelace", 0x1B0 => "Blackwell", _ => null,
    };

    /// <summary>The design a product line is sold with. Lines that mixed designs are left out.</summary>
    public static string? ArchitectureFromName(string name)
    {
        bool Is(string pattern) => Regex.IsMatch(name, pattern, RegexOptions.IgnoreCase);
        if (Is(@"RTX 50\d0")) return "Blackwell";
        if (Is(@"RTX 40\d0")) return "Ada Lovelace";
        if (Is(@"RTX 30\d0")) return "Ampere";
        if (Is(@"RTX 20[678]0|GTX 16\d0")) return "Turing";
        if (Is(@"GTX 10\d0")) return "Pascal";
        if (Is(@"GTX 9[5678]0")) return "Maxwell";
        if (Is(@"Radeon.* RX 90\d0")) return "RDNA 4";
        if (Is(@"Radeon.* RX 7[6789]\d0")) return "RDNA 3";
        if (Is(@"Radeon.* RX 6[456789]\d0")) return "RDNA 2";
        if (Is(@"Radeon.* RX 5[3567]00")) return "RDNA";
        if (Is(@"Arc.* B\d{3}")) return "Xe2 (Battlemage)";
        if (Is(@"Arc.* A\d{3}")) return "Xe-HPG (Alchemist)";
        return null;
    }

    // ---------- DXGI and Direct3D ----------

    private sealed record Dx(int Vendor, int Device, long Dedicated, long Shared, string? FeatureLevel);

    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(in Guid iid, out IntPtr factory);
    [DllImport("d3d12.dll")] private static extern int D3D12CreateDevice(IntPtr adapter, int level, in Guid iid, IntPtr nothing);

    private static List<Dx> Dxgi()
    {
        var list = new List<Dx>();
        Marshal.ThrowExceptionForHR(CreateDXGIFactory1(new Guid("770aae78-f26f-4dba-a829-253c83d1b387"), out var factory));
        try
        {
            var table = *(IntPtr**)factory;
            var desc = stackalloc byte[312]; // DXGI_ADAPTER_DESC1
            for (uint i = 0; i < 32; i++)
            {
                IntPtr adapter;
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)table[12])(factory, i, &adapter) != 0) break;
                try
                {
                    if (((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)(*(IntPtr**)adapter)[10])(adapter, desc) != 0 || (*(uint*)(desc + 304) & 2) != 0) continue; // 2: software
                    list.Add(new(*(int*)(desc + 256), *(int*)(desc + 260), *(long*)(desc + 272), *(long*)(desc + 288), FeatureLevel(adapter)));
                }
                finally { Marshal.Release(adapter); }
            }
        }
        finally { Marshal.Release(factory); }
        return list;
    }

    /// <summary>Asked without creating a device: Direct3D only answers whether it could.</summary>
    private static string? FeatureLevel(IntPtr adapter)
    {
        try
        {
            foreach (var (level, name) in new[] { (0xc200, "12_2 (DirectX 12 Ultimate)"), (0xc100, "12_1"), (0xc000, "12_0"), (0xb100, "11_1"), (0xb000, "11_0") })
                if (D3D12CreateDevice(adapter, level, new Guid("189819f1-1db6-4b57-be54-1821339b85f7"), IntPtr.Zero) >= 0) return name;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { Log.Warn("Direct3D 12: " + ex.Message); }
        return null;
    }

    // ---------- PCI Express ----------

    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Set; public uint Id; }
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll")] private static extern int CM_Get_DevNode_PropertyW(uint node, in PropertyKey key, out uint type, out uint value, ref uint size, uint flags);

    private static (int, int)? Link(string instanceId, uint speed, uint width)
    {
        if (CM_Locate_DevNodeW(out var node, instanceId, 0) != 0) return null;
        int? Value(uint id)
        {
            uint size = 4;
            return CM_Get_DevNode_PropertyW(node, new PropertyKey { Set = new("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62"), Id = id }, out _, out var v, ref size, 0) == 0 && v is > 0 and < 64 ? (int)v : null;
        }
        return Value(speed) is { } s && Value(width) is { } w ? (s, w) : null;
    }
}
