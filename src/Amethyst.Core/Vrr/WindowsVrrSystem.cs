using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Nvidia;
using Amethyst.Core.Registry;
using Microsoft.Win32;

namespace Amethyst.Core.Vrr;

/// <summary>The real PC: Windows' device manager and display configuration, NVIDIA's public NVAPI, and the registry.</summary>
public sealed class WindowsVrrSystem : IVrrSystem
{
    public static readonly WindowsVrrSystem Instance = new();

    private readonly RegistryAccess _registry = new();

    private WindowsVrrSystem() { }

    // ---- Graphics cards ----

    private const string DisplayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}";
    private const uint ByClass = 0x200, PresentOnly = 0x100; // CM_GETIDLIST_FILTER_*
    private const uint PropName = 0x01, PropDriver = 0x0A, PropBus = 0x16, PropAddress = 0x1D; // CM_DRP_*
    private const uint Started = 0x8; // DN_STARTED

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern uint CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern uint CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint length, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll")] private static extern uint CM_Get_DevNode_Registry_PropertyW(uint node, uint property, out uint type, [Out] byte[] buffer, ref uint length, uint flags);
    [DllImport("cfgmgr32.dll")] private static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);

    public IReadOnlyList<PnpAdapter> Adapters()
    {
        if (CM_Get_Device_ID_List_SizeW(out var size, DisplayClass, ByClass | PresentOnly) != 0 || size < 2) return [];
        var buffer = new char[size];
        if (CM_Get_Device_ID_ListW(DisplayClass, buffer, size, ByClass | PresentOnly) != 0) return [];
        var list = new List<PnpAdapter>();
        foreach (var id in new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (CM_Locate_DevNodeW(out var node, id, 0) != 0) continue;
            // The address of a PCI device is its device number in the high half and its function in the low half.
            list.Add(new(id, Text(node, PropName), Text(node, PropDriver), Number(node, PropBus) ?? uint.MaxValue, Number(node, PropAddress) is { } a ? a >> 16 : uint.MaxValue, IsRunning(node)));
        }
        return list;
    }

    private static byte[]? Property(uint node, uint property)
    {
        var buffer = new byte[1024];
        var length = (uint)buffer.Length;
        return CM_Get_DevNode_Registry_PropertyW(node, property, out _, buffer, ref length, 0) == 0 ? buffer[..(int)length] : null;
    }

    private static string Text(uint node, uint property) => Property(node, property) is { } b ? Encoding.Unicode.GetString(b).TrimEnd('\0') : "";
    private static uint? Number(uint node, uint property) => Property(node, property) is { Length: 4 } b ? BitConverter.ToUInt32(b) : null;
    private static bool IsRunning(uint node) => CM_Get_DevNode_Status(out var status, out var problem, node, 0) == 0 && (status & Started) != 0 && problem == 0;

    public bool IsRunning(string instanceId) => CM_Locate_DevNodeW(out var node, instanceId, 0) == 0 && IsRunning(node);

    public IReadOnlyList<NvapiGpu> NvapiGpus() => Nvidia("graphics cards", () => Nvapi.EnumGpus().Select(g => new NvapiGpu(g.Name ?? "NVIDIA graphics card", g.Bus, g.Device)).ToList()) ?? [];

    public string? NvapiDriverVersion() => Nvidia("driver version", Nvapi.GetDriverVersion);

    /// <summary>After a driver restart the connection to the old driver is dead.</summary>
    public static void ForgetDriver() => Nvidia("unload", () => { Nvapi.Unload(); return ""; });

    private static T? Nvidia<T>(string what, Func<T> ask) where T : class
    {
        try { return Nvapi.IsAvailable(out _) ? ask() : null; }
        catch (Exception ex) when (ex is NvapiException or EntryPointNotFoundException or DllNotFoundException) { Log.Warn($"NVAPI {what}: {ex.Message}"); return null; }
    }

    // ---- Displays ----

    private const int PathSize = 72, ModeSize = 64;
    private const uint ActivePaths = 2;

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] byte[] paths, ref uint modeCount, [Out] byte[] modes, IntPtr topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo([In, Out] byte[] packet);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsW(string device, int mode, [In, Out] byte[] devMode);

    public IReadOnlyList<VrrDisplay> Displays()
    {
        try { return ReadDisplays(); }
        catch (Exception ex) { Log.Warn("Displays: " + ex.Message); return []; }
    }

    private static List<VrrDisplay> ReadDisplays()
    {
        byte[] paths = [];
        uint count = 0;
        for (var attempt = 0; ; attempt++)
        {
            if (GetDisplayConfigBufferSizes(ActivePaths, out count, out var modeCount) != 0) return [];
            paths = new byte[count * PathSize];
            var error = QueryDisplayConfig(ActivePaths, ref count, paths, ref modeCount, new byte[modeCount * ModeSize], IntPtr.Zero);
            if (error == 0) break;
            if (error != 122 || attempt == 3) return []; // 122: a display was added between the two calls
        }
        var list = new List<VrrDisplay>();
        for (var i = 0; i < count; i++)
        {
            // DISPLAYCONFIG_PATH_INFO: source (adapter, id), then target (adapter, id, …, connection, …, refresh rate).
            var p = paths.AsSpan(i * PathSize, PathSize);
            var source = Info(1, 84, p[..8], p.Slice(8, 4));
            var target = Info(2, 420, p.Slice(20, 8), p.Slice(28, 4));
            var adapter = Info(4, 276, p.Slice(20, 8), p.Slice(28, 4));
            if (source == null) continue;
            var gdi = Wide(source, 20, 64);
            var connection = BitConverter.ToUInt32(p.Slice(36, 4));
            double numerator = BitConverter.ToUInt32(p.Slice(48, 4)), denominator = BitConverter.ToUInt32(p.Slice(52, 4));
            var (width, height, primary, fastest) = Modes(gdi);
            var edid = target == null ? null : ReadEdid(InstanceOf(Wide(target, 164, 256)));
            var range = edid == null ? null : (IsHdmi(connection) ? Edid.HdmiVrr(edid) : null) ?? Edid.RangeLimits(edid);
            var flags = Nvidia("VRR state", () => Nvapi.VrrFlags(gdi) is { } f ? new NvapiVrr((f & 2) != 0, (f & 1) != 0, (f & 4) != 0, (f & 16) != 0) : null!);
            var name = target == null ? "" : Wide(target, 36, 128);
            list.Add(new(name.Length > 0 ? name : gdi.Replace(@"\\.\", ""), adapter == null ? null : InstanceOf(Wide(adapter, 20, 256)), Connection(connection),
                denominator > 0 ? numerator / denominator : 0, fastest)
            {
                Width = width, Height = height, Primary = primary, MinHz = range?.Min,
                MinHzSource = range == null ? "" : range.IsHdmiVrr ? "the display's HDMI VRR range" : "the display's refresh range (EDID)", Nvidia = flags,
            });
        }
        return list;
    }

    /// <summary>DisplayConfigGetDeviceInfo: type, size, adapter, id, then the answer.</summary>
    private static byte[]? Info(int type, int size, ReadOnlySpan<byte> adapter, ReadOnlySpan<byte> id)
    {
        var packet = new byte[size];
        BitConverter.TryWriteBytes(packet, type);
        BitConverter.TryWriteBytes(packet.AsSpan(4), size);
        adapter.CopyTo(packet.AsSpan(8));
        id.CopyTo(packet.AsSpan(16));
        return DisplayConfigGetDeviceInfo(packet) == 0 ? packet : null;
    }

    private static string Wide(byte[] packet, int at, int bytes)
    {
        var text = Encoding.Unicode.GetString(packet, at, bytes);
        var end = text.IndexOf('\0');
        return end < 0 ? text : text[..end];
    }

    /// <summary>"\\?\PCI#VEN_10DE&amp;…#4&amp;…#{guid}" → "PCI\VEN_10DE&amp;…\4&amp;…".</summary>
    internal static string InstanceOf(string devicePath)
    {
        var s = devicePath.StartsWith(@"\\?\", StringComparison.Ordinal) ? devicePath[4..] : devicePath;
        var guid = s.LastIndexOf("#{", StringComparison.Ordinal);
        return (guid < 0 ? s : s[..guid]).Replace('#', '\\');
    }

    /// <summary>The current resolution, and the highest refresh rate Windows offers at it. Offsets are DEVMODEW's.</summary>
    private static (int Width, int Height, bool Primary, int Fastest) Modes(string gdi)
    {
        static byte[] New() { var b = new byte[220]; BitConverter.TryWriteBytes(b.AsSpan(68), (ushort)220); return b; }
        var now = New();
        if (!EnumDisplaySettingsW(gdi, -1, now)) return (0, 0, false, 0);
        int At(byte[] m, int offset) => BitConverter.ToInt32(m, offset);
        int width = At(now, 172), height = At(now, 176), fastest = At(now, 184);
        var mode = New();
        for (var i = 0; EnumDisplaySettingsW(gdi, i, mode); i++)
            if (At(mode, 172) == width && At(mode, 176) == height) fastest = Math.Max(fastest, At(mode, 184));
        return (width, height, At(now, 76) == 0 && At(now, 80) == 0, fastest); // the primary display is the one at 0,0
    }

    private static byte[]? ReadEdid(string instance)
    {
        if (!instance.StartsWith(@"DISPLAY\", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{instance}\Device Parameters");
            return key?.GetValue("EDID") as byte[];
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { return null; }
    }

    private static bool IsHdmi(uint connection) => connection == 5;

    /// <summary>DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.</summary>
    private static string Connection(uint t) => t switch
    {
        0 => "VGA", 4 => "DVI", 5 => "HDMI", 6 => "Built-in (LVDS)", 10 => "DisplayPort", 11 => "Built-in (eDP)",
        15 => "Miracast", 16 or 17 => "Indirect display", 18 => "DisplayPort over USB-C", 0x8000_0000 => "Built-in",
        _ => "Other",
    };

    // ---- Registry ----

    public bool KeyExists(string path) => _registry.KeyExists(path);
    public RegistrySnapshot Read(string path, string name) => _registry.Read(path, name);

    /// <summary>The last gate before the registry, whatever called it: a display adapter's own key and a name from the list.</summary>
    internal static void Guard(string path, string name)
    {
        if (!VrrAdapters.IsAdapterKey(path) || !VrrCatalog.IsManaged(name)) throw new InvalidOperationException($"{path}\\{name} is not a graphics driver setting Amethyst manages.");
    }

    public void WriteNumber(string path, string name, uint value)
    {
        Guard(path, name);
        _registry.Write(path, name, "dword", value.ToString(CultureInfo.InvariantCulture));
    }

    public void Delete(string path, string name)
    {
        Guard(path, name);
        _registry.Delete(path, name);
    }

    public void Restore(RegistrySnapshot before)
    {
        Guard(before.Path, before.Name);
        _registry.Restore(before);
    }

    // ---- Driver ----

    private static readonly Dictionary<string, HashSet<string>> Scanned = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlySet<string>? DriverContains(IReadOnlyCollection<string> names, string driverVersion, out string? problem)
    {
        problem = null;
        try
        {
            var image = _registry.Read(@"HKLM\SYSTEM\CurrentControlSet\Services\nvlddmkm", "ImagePath").Data;
            if (string.IsNullOrWhiteSpace(image)) { problem = "Windows has no record of the driver's file."; return null; }
            var file = DriverFile(image);
            var info = new FileInfo(file);
            if (!info.Exists) { problem = "The driver's file wasn't found."; return null; }
            var version = SystemInfo.SystemInfoService.NvidiaVersionFromWindows(FileVersionInfo.GetVersionInfo(file) is var v ? $"{v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}.{v.FilePrivatePart:0000}" : "");
            if (version != driverVersion) { problem = $"The driver's file is version {version ?? "unknown"}."; return null; }
            var key = $"{file}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
            lock (Scanned)
            {
                if (Scanned.TryGetValue(key, out var known)) return known;
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
                return Scanned[key] = DriverNames.Find(stream, names);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            Log.Warn("Checking the NVIDIA driver file: " + ex.Message);
            problem = "The driver's file couldn't be read.";
            return null;
        }
    }

    /// <summary>"\SystemRoot\System32\…" and the other forms a service's path can have, as a full path.</summary>
    internal static string DriverFile(string imagePath)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var p = Environment.ExpandEnvironmentVariables(imagePath.Trim().Trim('"'));
        if (p.StartsWith(@"\??\", StringComparison.Ordinal)) p = p[4..];
        if (p.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) p = Path.Combine(windows, p[12..]);
        return Path.IsPathFullyQualified(p) ? p : Path.Combine(windows, p.TrimStart('\\'));
    }

    /// <summary>
    /// Windows' own tool, rather than turning the device off and on ourselves: if that stopped halfway the card would
    /// stay off. 3010 means it worked and Windows wants a restart.
    /// </summary>
    public async Task<AdapterRestart> RestartAdapterAsync(string instanceId, CancellationToken ct)
    {
        if (!Adapters().Any(a => a.InstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase) && a.InstanceId.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase)))
            return new(false, "The NVIDIA graphics card isn't in the PC any more.");
        var psi = new ProcessStartInfo("pnputil.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("/restart-device");
        psi.ArgumentList.Add(instanceId);
        var r = await ProcessRunner.RunAsync(psi, TimeSpan.FromSeconds(90), ct);
        if (r.TimedOut) return new(false, "Windows didn't finish restarting the display driver in time.");
        return r.ExitCode switch
        {
            0 => new(true, ""),
            3010 or 1641 => new(true, "", RebootNeeded: true),
            _ => new(false, $"Windows couldn't restart the display driver (code {r.ExitCode}). Restart the PC instead."),
        };
    }

    public Task Delay(TimeSpan time, CancellationToken ct) => Task.Delay(time, ct);
}
