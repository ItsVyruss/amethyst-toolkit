using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace Amethyst.Core.HardwareInfo;

/// <summary>One structure of the firmware's SMBIOS table. Reading past its end gives null, never a made-up zero.</summary>
public sealed class SmbiosStructure(int type, int handle, byte[] data, IReadOnlyList<string> strings)
{
    public int Type { get; } = type;
    public int Handle { get; } = handle;

    public int? Byte(int at) => at < data.Length ? data[at] : null;
    public int? Word(int at) => at + 2 <= data.Length ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)) : null;
    public uint? DWord(int at) => at + 4 <= data.Length ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at)) : null;

    /// <summary>The text a string field points to. Null when it is absent or one of the fillers board makers leave in.</summary>
    public string? Text(int at) => Byte(at) is > 0 and var n && n <= strings.Count ? Clean(strings[n - 1]) : null;

    /// <summary>Firmware is full of "To Be Filled By O.E.M.": that is the same as nothing.</summary>
    public static string? Clean(string? s)
    {
        s = s?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        string[] fillers = ["to be filled by o.e.m.", "default string", "unknown", "undefined", "not specified", "not applicable", "none", "n/a", "o.e.m.", "system manufacturer", "system product name", "system version", "x.x", "empty"];
        return fillers.Contains(s.ToLowerInvariant()) ? null : s;
    }
}

/// <summary>
/// The firmware's own description of the PC, which Windows hands to any program without administrator rights. Serial numbers
/// and the system UUID are in there too; nothing here reads them.
/// </summary>
public static class Smbios
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(uint provider, uint table, byte[]? buffer, uint size);

    private const uint Rsmb = 0x52534D42; // 'RSMB'

    public static List<SmbiosStructure> Read()
    {
        var size = GetSystemFirmwareTable(Rsmb, 0, null, 0);
        if (size == 0) return [];
        var raw = new byte[size];
        return GetSystemFirmwareTable(Rsmb, 0, raw, size) == 0 ? [] : Parse(raw.AsSpan(Math.Min(8, raw.Length)));
    }

    internal static List<SmbiosStructure> Parse(ReadOnlySpan<byte> table)
    {
        var list = new List<SmbiosStructure>();
        var at = 0;
        while (at + 4 <= table.Length)
        {
            int type = table[at], length = table[at + 1];
            if (length < 4 || at + length > table.Length) break; // malformed: stop rather than guess
            var end = at + length;
            while (end + 1 < table.Length && (table[end] != 0 || table[end + 1] != 0)) end++;
            var text = table[(at + length)..Math.Min(end, table.Length)];
            list.Add(new(type, BinaryPrimitives.ReadUInt16LittleEndian(table[(at + 2)..]), table.Slice(at, length).ToArray(), text.Length == 0 ? [] : Encoding.ASCII.GetString(text).Split('\0')));
            if (type == 127) break;
            at = end + 2;
        }
        return list;
    }
}
