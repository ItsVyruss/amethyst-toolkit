using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace Amethyst.Core.SystemInfo;

/// <summary>One installed memory module. <see cref="SpeedMts"/> is what it runs at now, null when the firmware doesn't say.</summary>
/// <param name="StandardMts">The fastest standard speed the module reports, without an XMP or EXPO profile. Null when it isn't given.</param>
public sealed record MemoryModule(string Slot, long Bytes, string Type, int? SpeedMts, string Maker, string Part, int? StandardMts = null)
{
    /// <summary>Sides of chips the memory controller addresses separately.</summary>
    public int? Ranks { get; init; }
    public int? Millivolts { get; init; }
    public string FormFactor { get; init; } = "";
    /// <summary>It has extra bits for error correction on the bus. DDR5's on-die correction isn't this.</summary>
    public bool? Ecc { get; init; }
}

/// <summary>
/// The memory slots, from the firmware's SMBIOS table (type 17), which Windows hands to any program without
/// administrator rights. Serial numbers are in there too and are deliberately not read.
/// </summary>
public static class MemoryModules
{
    private const uint Rsmb = 0x52534D42; // 'RSMB'

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(uint provider, uint table, byte[]? buffer, uint size);

    /// <summary>Installed modules, and how many slots the firmware reports in total.</summary>
    public static (List<MemoryModule> Modules, int Slots) Read() => Parse(Table());

    /// <summary>The whole table, without Windows' header.</summary>
    internal static byte[] Table()
    {
        var size = GetSystemFirmwareTable(Rsmb, 0, null, 0);
        if (size == 0) throw new InvalidOperationException("The firmware offers no SMBIOS table.");
        var raw = new byte[size];
        if (GetSystemFirmwareTable(Rsmb, 0, raw, size) == 0) throw new InvalidOperationException("The SMBIOS table couldn't be read.");
        return raw[Math.Min(8, raw.Length)..]; // RawSMBIOSData has an 8-byte header
    }

    /// <summary>Steps through the table. False at its end, or where it is malformed: stop rather than guess.</summary>
    internal static bool Next(ReadOnlySpan<byte> table, ref int at, out int type, out ReadOnlySpan<byte> structure, out ReadOnlySpan<byte> strings)
    {
        type = 127; structure = default; strings = default;
        if (at + 4 > table.Length) return false;
        int length = table[at + 1];
        if (length < 4 || at + length > table.Length) return false;
        type = table[at];
        structure = table.Slice(at, length);
        // Strings follow the structure, each ending in NUL, with an extra NUL after the last.
        var end = at + length;
        while (end + 1 < table.Length && (table[end] != 0 || table[end + 1] != 0)) end++;
        strings = table[(at + length)..Math.Min(end, table.Length)];
        at = end + 2;
        return type != 127;
    }

    internal static (List<MemoryModule> Modules, int Slots) Parse(ReadOnlySpan<byte> table)
    {
        var modules = new List<MemoryModule>();
        int slots = 0, at = 0;
        while (Next(table, ref at, out var type, out var s, out var strings))
        {
            var length = s.Length;
            if (type == 17 && length >= 0x15)
            {
                slots++;
                if (SizeOf(s) is > 0 and var bytes)
                    modules.Add(new(Slot(Text(strings, s[0x10]), Text(strings, s[0x11])), bytes, TypeName(s[0x12]), Speed(s),
                        length > 0x17 ? Text(strings, s[0x17]) : "", length > 0x1A ? Text(strings, s[0x1A]) : "",
                        length >= 0x17 && BinaryPrimitives.ReadUInt16LittleEndian(s[0x15..]) is > 0 and < 0xFFFF and var std ? std : null)
                    {
                        Ranks = length > 0x1B && (s[0x1B] & 15) is > 0 and var ranks ? ranks : null,
                        Millivolts = length >= 0x28 && BinaryPrimitives.ReadUInt16LittleEndian(s[0x26..]) is > 0 and < 0xFFFF and var mv ? mv : null,
                        FormFactor = s[0x0E] switch { 0x09 => "DIMM", 0x0D => "SO-DIMM", 0x10 => "CAMM", 0x0B => "Soldered (row of chips)", _ => "" },
                        Ecc = BinaryPrimitives.ReadUInt16LittleEndian(s[0x08..]) is var total && BinaryPrimitives.ReadUInt16LittleEndian(s[0x0A..]) is var data && total is > 0 and < 0xFFFF && data is > 0 and < 0xFFFF ? total > data : null,
                    });
            }
        }
        return (modules, slots);
    }

    /// <summary>Boards that name every slot "DIMM 1" tell them apart by bank, e.g. "P0 CHANNEL A".</summary>
    private static string Slot(string slot, string bank) => bank.Length == 0 || slot.Contains(bank, StringComparison.OrdinalIgnoreCase) ? slot : $"{slot} ({bank})";

    private static long SizeOf(ReadOnlySpan<byte> s)
    {
        var size = BinaryPrimitives.ReadUInt16LittleEndian(s[0x0C..]);
        if (size is 0 or 0xFFFF) return 0;
        if (size == 0x7FFF) return s.Length >= 0x20 ? (long)(BinaryPrimitives.ReadUInt32LittleEndian(s[0x1C..]) & 0x7FFFFFFF) << 20 : 0;
        return (size & 0x8000) != 0 ? (long)(size & 0x7FFF) << 10 : (long)size << 20;
    }

    private static int? Speed(ReadOnlySpan<byte> s)
    {
        var configured = s.Length >= 0x22 ? BinaryPrimitives.ReadUInt16LittleEndian(s[0x20..]) : 0;
        return configured is > 0 and < 0xFFFF ? configured : null;
    }

    private static string TypeName(byte t) => t switch
    {
        0x14 => "DDR", 0x15 => "DDR2", 0x18 => "DDR3", 0x1A => "DDR4", 0x22 => "DDR5", 0x1B => "LPDDR", 0x1C => "LPDDR2", 0x1D => "LPDDR3", 0x1E => "LPDDR4", 0x23 => "LPDDR5", _ => "",
    };

    internal static string Text(ReadOnlySpan<byte> strings, byte index)
    {
        if (index == 0) return "";
        for (var i = 1; strings.Length > 0; i++)
        {
            var nul = strings.IndexOf((byte)0);
            var one = nul < 0 ? strings : strings[..nul];
            if (i == index) return Encoding.ASCII.GetString(one).Trim() is var t && t is "Unknown" or "Undefined" or "Not Specified" ? "" : Encoding.ASCII.GetString(one).Trim();
            if (nul < 0) break;
            strings = strings[(nul + 1)..];
        }
        return "";
    }
}
