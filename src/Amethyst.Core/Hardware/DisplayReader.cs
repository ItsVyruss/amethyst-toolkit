using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.HardwareInfo;

/// <summary>A screen in use.</summary>
public sealed record DisplayData
{
    public string? Name { get; init; }
    public string? Connector { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public double? Hz { get; init; }
    /// <summary>The highest rate the driver offers at this resolution.</summary>
    public int? MaxHz { get; init; }
    public bool? HdrSupported { get; init; }
    public bool? HdrOn { get; init; }
    public int? BitsPerChannel { get; init; }
    public EdidInfo? Edid { get; init; }
}

/// <summary>Active screens, from Windows' display configuration and each screen's own EDID.</summary>
public static class DisplayReader
{
    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint paths, byte[] pathInfo, ref uint modes, byte[] modeInfo, IntPtr topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(byte[] request);

    private const int PathSize = 72, ModeSize = 64, Active = 2;

    public static List<DisplayData> Read()
    {
        var list = new List<DisplayData>();
        byte[] paths = [], modes = [];
        uint count = 0, modeCount = 0;
        // The set of screens can change between asking for the size and asking for the data.
        for (var attempt = 0; ; attempt++)
        {
            if (GetDisplayConfigBufferSizes(Active, out count, out modeCount) != 0 || count == 0) return list;
            (paths, modes) = (new byte[count * PathSize], new byte[modeCount * ModeSize]);
            var result = QueryDisplayConfig(Active, ref count, paths, ref modeCount, modes, IntPtr.Zero);
            if (result == 0) break;
            if (result != 122 || attempt > 3) { Log.Warn("Display configuration: error " + result); return list; }
        }
        var rates = Checkup.SystemChecks.Displays();
        for (var i = 0; i < count; i++)
        {
            var p = paths.AsSpan(i * PathSize, PathSize);
            var (source, target) = (p[..8].ToArray(), p[20..28].ToArray());
            int I(ReadOnlySpan<byte> s, int at) => BinaryPrimitives.ReadInt32LittleEndian(s[at..]);
            int? width = null, height = null;
            if (I(p, 12) is >= 0 and var mode && mode < modeCount && I(modes.AsSpan(mode * ModeSize), 0) == 1)
                (width, height) = (I(modes.AsSpan(mode * ModeSize), 16), I(modes.AsSpan(mode * ModeSize), 20));
            double? hz = I(p, 52) > 0 && I(p, 48) > 0 ? (double)(uint)I(p, 48) / (uint)I(p, 52) : null;
            var name = Ask(2, 420, target, I(p, 28));
            var color = Ask(15, 36, target, I(p, 28));
            bool? supported = null, on = null;
            int? bits = null;
            if (color != null) (supported, on, bits) = ((I(color, 20) & 0x10) != 0, I(color, 32) == 2, I(color, 28));
            else if ((color = Ask(9, 32, target, I(p, 28))) != null) (supported, on, bits) = ((I(color, 20) & 1) != 0, (I(color, 20) & 2) != 0, I(color, 28)); // before Windows 11 24H2
            var gdi = Ask(1, 84, source, I(p, 8)) is { } g ? Text(g, 20, 32) : null;
            var edid = name == null ? null : EdidInfo.Parse(ReadEdid(Text(name, 164, 128)));
            list.Add(new DisplayData
            {
                Name = SmbiosStructure.Clean(name == null ? null : Text(name, 36, 64)) ?? edid?.Name, Connector = ConnectorName(I(p, 36)), Width = width > 0 ? width : null, Height = height > 0 ? height : null, Hz = hz,
                MaxHz = rates.FirstOrDefault(r => r.Device == gdi)?.MaxHz, HdrSupported = supported, HdrOn = on, BitsPerChannel = bits > 0 ? bits : null, Edid = edid,
            });
        }
        return list;
    }

    private static byte[]? Ask(int type, int size, byte[] adapter, int id)
    {
        var b = new byte[size];
        BinaryPrimitives.WriteInt32LittleEndian(b, type);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4), size);
        adapter.CopyTo(b, 8);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(16), id);
        return DisplayConfigGetDeviceInfo(b) == 0 ? b : null;
    }

    private static string Text(byte[] b, int at, int chars) => Encoding.Unicode.GetString(b, at, Math.Min(chars * 2, b.Length - at)).Split('\0')[0];

    /// <summary>"\\?\DISPLAY#GSM5B7F#5&amp;…#{…}" names the key Windows keeps the screen's EDID under.</summary>
    private static byte[]? ReadEdid(string devicePath)
    {
        var parts = devicePath.Split('#');
        if (parts.Length < 3 || parts[1].Contains('\\') || parts[2].Contains('\\')) return null;
        using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{parts[1]}\{parts[2]}\Device Parameters");
        return k?.GetValue("EDID") as byte[];
    }

    private static string? ConnectorName(int technology) => technology switch
    {
        0 => "VGA", 4 => "DVI", 5 => "HDMI", 6 => "Internal (LVDS)", 10 => "DisplayPort", 11 => "Internal (DisplayPort)", 15 => "Miracast", 16 or 17 => "Virtual or USB", 18 => "USB-C (DisplayPort)", unchecked((int)0x80000000) => "Internal", _ => null,
    };
}
