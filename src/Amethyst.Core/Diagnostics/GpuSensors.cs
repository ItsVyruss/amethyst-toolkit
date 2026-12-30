using System.Runtime.InteropServices;

namespace Amethyst.Core.Diagnostics;

/// <summary>What a graphics card reports about itself. Null: the card or its driver doesn't report it.</summary>
public sealed record GpuReading(double? TemperatureC, int? FanRpm);

/// <summary>
/// Temperature and fan speed of the graphics card, from the interface Task Manager uses (D3DKMTQueryAdapterInfo with
/// KMTQAITYPE_ADAPTERPERFDATA, Windows 10 1803 and later, in the Windows SDK's d3dkmthk.h). It works for every vendor,
/// needs no extra driver and no administrator rights. There is no such source for processors: reading their
/// temperature takes a kernel driver, which Amethyst doesn't install.
/// </summary>
public static class GpuSensors
{
    private const int AdapterType = 15, PerfData = 62;
    private const uint Software = 1 << 2, Indirect = 1 << 6;

    /// <summary>With several cards, the hottest one. Null when none reports anything.</summary>
    public static GpuReading? Read()
    {
        var list = new EnumAdapters();
        if (D3DKMTEnumAdapters2(ref list) != 0 || list.Count is 0 or > 64) return null;
        var size = Marshal.SizeOf<AdapterInfo>();
        list.Adapters = Marshal.AllocHGlobal((int)list.Count * size);
        try
        {
            if (D3DKMTEnumAdapters2(ref list) != 0) return null;
            GpuReading? best = null;
            for (var i = 0; i < list.Count; i++)
            {
                var a = Marshal.PtrToStructure<AdapterInfo>(list.Adapters + i * size);
                try
                {
                    if (!Query(a.Handle, AdapterType, 0u, out var type) || (type & (Software | Indirect)) != 0) continue;
                    if (Query(a.Handle, PerfData, new Perf(), out var p) && From(p.Temperature, p.FanRpm) is { } r && (best == null || (r.TemperatureC ?? 0) > (best.TemperatureC ?? 0))) best = r;
                }
                finally { var close = a.Handle; _ = D3DKMTCloseAdapter(ref close); }
            }
            return best;
        }
        finally { Marshal.FreeHGlobal(list.Adapters); }
    }

    /// <summary>
    /// A driver that doesn't support a value leaves it at 0, and one that answers with nonsense must not be shown. A fan at
    /// 0 is real (many cards stop it when cool) but looks the same as "not reported", so it is left out too.
    /// </summary>
    internal static GpuReading? From(uint deciCelsius, uint fanRpm)
    {
        double? t = deciCelsius is > 0 and < 1500 ? deciCelsius / 10.0 : null;
        int? fan = fanRpm is > 0 and < 20000 ? (int)fanRpm : null;
        return t == null && fan == null ? null : new(t, fan);
    }

    private static bool Query<T>(uint adapter, int type, T value, out T result) where T : unmanaged
    {
        unsafe
        {
            var q = new QueryInfo { Adapter = adapter, Type = type, Data = (IntPtr)(&value), Size = (uint)sizeof(T) };
            var ok = D3DKMTQueryAdapterInfo(ref q) == 0;
            result = value;
            return ok;
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct EnumAdapters { public uint Count; public IntPtr Adapters; }
    [StructLayout(LayoutKind.Sequential)] private struct AdapterInfo { public uint Handle, LuidLow; public int LuidHigh; public uint Sources; public int Precise; }
    [StructLayout(LayoutKind.Sequential)] private struct QueryInfo { public uint Adapter; public int Type; public IntPtr Data; public uint Size; }
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct Perf { public uint Index; public ulong MemoryFrequency, MaxMemoryFrequency, MaxMemoryFrequencyOC, MemoryBandwidth, PcieBandwidth; public uint FanRpm, Power, Temperature; public byte PowerStateOverride; }

    [DllImport("gdi32.dll")] private static extern int D3DKMTEnumAdapters2(ref EnumAdapters list);
    [DllImport("gdi32.dll")] private static extern int D3DKMTQueryAdapterInfo(ref QueryInfo query);
    [DllImport("gdi32.dll")] private static extern int D3DKMTCloseAdapter(ref uint adapter);
}
