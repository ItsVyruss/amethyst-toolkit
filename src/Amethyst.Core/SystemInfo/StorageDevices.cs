using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Amethyst.Core.Infrastructure;
using Microsoft.Win32.SafeHandles;

namespace Amethyst.Core.SystemInfo;

public enum DiskHealth { Good, Warning, Failing, Unknown }

/// <summary>What an NVMe drive says about itself (health log page 2). Figures it doesn't report are null.</summary>
public sealed record NvmeHealth(int CriticalWarning, int? TemperatureC, int SparePercent, int SpareThreshold, int WearPercent, long BytesWritten, long PowerOnHours, long MediaErrors);

/// <param name="Kind">"NVMe SSD", "SSD", "Hard drive", "USB drive" or "Drive".</param>
/// <param name="Letters">Drive letters on this disk, e.g. "C: D:".</param>
public sealed record StorageDevice(int Number, string Model, string Kind, string Bus, long Bytes, string Letters, DiskHealth Health, string HealthDetail, NvmeHealth? Nvme)
{
    /// <summary>The drive's firmware version. Empty when it doesn't say.</summary>
    public string Firmware { get; init; } = "";
}

/// <summary>
/// Physical disks and what they report about their own health. Opened with no access rights at all, which is enough for
/// these queries and can't read or write data, so no administrator prompt is needed. Serial numbers are not read.
/// </summary>
public static class StorageDevices
{
    private const uint QueryProperty = 0x2D1400, PredictFailure = 0x2D1100, GeometryEx = 0x700A0, VolumeExtents = 0x560000;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[]? input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);

    private static SafeFileHandle Open(string path) => CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);

    /// <summary>The answer, or null when the device doesn't support the question.</summary>
    private static byte[]? Ask(SafeFileHandle h, uint code, byte[]? input, int size)
    {
        var buffer = new byte[size];
        return DeviceIoControl(h, code, input, input?.Length ?? 0, buffer, size, out var n, IntPtr.Zero) ? buffer[..n] : null;
    }

    public static List<StorageDevice> List()
    {
        var letters = Letters();
        var list = new List<StorageDevice>();
        for (var i = 0; i < 64; i++)
            if (Read(i, letters) is { } d) list.Add(d);
        return list;
    }

    /// <summary>The disk Windows is on, or null if it can't be told (e.g. a storage pool).</summary>
    public static StorageDevice? SystemDisk()
    {
        var drive = Path.GetPathRoot(Environment.SystemDirectory)![..1];
        return DiskOf(drive) is { } n ? Read(n, Letters()) : null;
    }

    private static StorageDevice? Read(int number, ILookup<int, string> letters)
    {
        using var h = Open($@"\\.\PhysicalDrive{number}");
        if (h.IsInvalid || Ask(h, QueryProperty, new byte[12], 1024) is not { Length: >= 32 } d) return null;
        var bus = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(28));
        var model = $"{Text(d, 12)} {Text(d, 16)}".Trim();
        var bytes = Ask(h, GeometryEx, null, 256) is { Length: >= 32 } g ? BinaryPrimitives.ReadInt64LittleEndian(g.AsSpan(24)) : 0;
        if (bytes <= 0) return null; // an empty card reader
        var seek = new byte[12];
        seek[0] = 7; // StorageDeviceSeekPenaltyProperty
        bool? spins = Ask(h, QueryProperty, seek, 16) is { Length: >= 9 } s ? s[8] != 0 : null;
        var nvme = bus == 17 ? Nvme(h) : null;
        bool? failing = Ask(h, PredictFailure, null, 516) is { Length: >= 4 } p ? BinaryPrimitives.ReadInt32LittleEndian(p) != 0 : null;
        var (health, detail) = Judge(nvme, failing);
        return new(number, model.Length > 0 ? model : $"Disk {number}", Kind(bus, spins), Bus(bus), bytes, string.Join(" ", letters[number].Order()), health, detail, nvme) { Firmware = Text(d, 20) };
    }

    private static NvmeHealth? Nvme(SafeFileHandle h)
    {
        // STORAGE_PROPERTY_QUERY for the protocol-specific property, asking for NVMe log page 2 (512 bytes).
        var q = new byte[8 + 40 + 512];
        void Put(int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(q.AsSpan(at), value);
        Put(0, 50); Put(8, 3); Put(12, 2); Put(16, 2); Put(24, 40); Put(28, 512);
        if (Ask(h, QueryProperty, q, q.Length) is not { Length: >= 48 + 512 } a) return null;
        var offset = 8 + BinaryPrimitives.ReadInt32LittleEndian(a.AsSpan(24));
        return offset >= 8 && offset + 512 <= a.Length ? ParseNvme(a.AsSpan(offset, 512)) : null;
    }

    internal static NvmeHealth ParseNvme(ReadOnlySpan<byte> log)
    {
        static long Low(ReadOnlySpan<byte> s) => (long)Math.Min(BinaryPrimitives.ReadUInt64LittleEndian(s), long.MaxValue);
        int kelvin = BinaryPrimitives.ReadUInt16LittleEndian(log[1..]);
        var units = Low(log[48..]);
        return new(log[0], kelvin > 0 ? kelvin - 273 : null, log[3], log[4], log[5], units > long.MaxValue / 512_000 ? long.MaxValue : units * 512_000, Low(log[128..]), Low(log[160..]));
    }

    /// <summary>
    /// Only what the drive itself reports counts. "Good" needs an answer from the drive; no answer is "Unknown", never good.
    /// </summary>
    internal static (DiskHealth Health, string Detail) Judge(NvmeHealth? n, bool? predictsFailure)
    {
        if (predictsFailure == true) return (DiskHealth.Failing, "The drive predicts its own failure. Back up your files now and replace it.");
        if (n != null)
        {
            if ((n.CriticalWarning & 0b1000) != 0) return (DiskHealth.Failing, "The drive has gone read-only to protect its data. Back up your files now and replace it.");
            if ((n.CriticalWarning & 0b10101) != 0) return (DiskHealth.Failing, "The drive reports a reliability problem. Back up your files now and plan to replace it.");
            if ((n.CriticalWarning & 0b10) != 0) return (DiskHealth.Warning, "The drive reports that its temperature is outside its limits. Check its cooling.");
            if (n.WearPercent >= 100) return (DiskHealth.Warning, "It has passed the amount of writing it was rated for. It may work for a long time yet, but keep backups.");
            if (n.WearPercent >= 90) return (DiskHealth.Warning, "Close to the amount of writing it was rated for. Keep backups.");
            return (DiskHealth.Good, "The drive reports no problems.");
        }
        return predictsFailure == false ? (DiskHealth.Good, "The drive doesn't predict a failure.") : (DiskHealth.Unknown, "This drive or its connection doesn't report its health to Windows without administrator rights.");
    }

    private static ILookup<int, string> Letters() => DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable)
        .Select(d => (Letter: d.Name[..2], Disk: DiskOf(d.Name[..1]))).Where(x => x.Disk != null).ToLookup(x => x.Disk!.Value, x => x.Letter);

    private static int? DiskOf(string letter)
    {
        using var h = Open($@"\\.\{letter}:");
        return !h.IsInvalid && Ask(h, VolumeExtents, null, 512) is { Length: >= 12 } e && BinaryPrimitives.ReadInt32LittleEndian(e) > 0 ? BinaryPrimitives.ReadInt32LittleEndian(e.AsSpan(8)) : null;
    }

    private static string Text(byte[] descriptor, int offsetAt)
    {
        var at = BinaryPrimitives.ReadInt32LittleEndian(descriptor.AsSpan(offsetAt));
        if (at <= 0 || at >= descriptor.Length) return "";
        var s = descriptor.AsSpan(at);
        var nul = s.IndexOf((byte)0);
        return Encoding.ASCII.GetString(nul < 0 ? s : s[..nul]).Trim();
    }

    private static string Kind(int bus, bool? spins) => bus switch
    {
        17 => "NVMe SSD", 7 => "USB drive", _ => spins switch { true => "Hard drive", false => "SSD", _ => "Drive" },
    };

    private static string Bus(int bus) => bus switch
    {
        1 => "SCSI", 3 => "ATA", 7 => "USB", 8 => "RAID", 10 => "SAS", 11 => "SATA", 12 => "SD card", 13 => "MMC", 14 or 15 => "Virtual", 16 => "Storage Spaces", 17 => "NVMe", _ => "",
    };
}
