using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Amethyst.Core.SystemInfo;

public enum DeviceKind { Graphics, Usb, Bluetooth, Audio, Printers, Input, Network, Storage, Display, Camera, System, Other }

/// <summary>A connected device. <see cref="Problem"/> is what Windows reports is wrong, or null.</summary>
public sealed record DeviceInfo(string Name, string Class, DeviceKind Kind, string Maker, string DriverVersion, DateTime? DriverDate, string DriverProvider, string InstanceId, string? Problem);

/// <summary>Connected devices and their drivers, read once from Windows' device database (what Device Manager shows). Read-only.</summary>
public static class DeviceInventory
{
    private const uint Present = 0x2, AllClasses = 0x4;
    private const uint Description = 0x0, ClassName = 0x7, DriverKey = 0x9, Manufacturer = 0xB, FriendlyName = 0xC;

    public static List<DeviceInfo> List()
    {
        var set = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, Present | AllClasses);
        if (set == new IntPtr(-1)) throw new InvalidOperationException("Windows didn't list its devices: error " + Marshal.GetLastWin32Error());
        var list = new List<DeviceInfo>();
        try
        {
            var data = new DevInfo { Size = (uint)Marshal.SizeOf<DevInfo>() };
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
            {
                var name = Text(set, ref data, FriendlyName) ?? Text(set, ref data, Description);
                var cls = Text(set, ref data, ClassName) ?? "";
                if (name == null) continue;
                string version = "", provider = "";
                DateTime? date = null;
                if (Text(set, ref data, DriverKey) is { } driver)
                {
                    using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + driver);
                    version = k?.GetValue("DriverVersion") as string ?? "";
                    provider = k?.GetValue("ProviderName") as string ?? "";
                    date = ParseDate(k?.GetValue("DriverDate") as string);
                }
                var id = new StringBuilder(512);
                SetupDiGetDeviceInstanceIdW(set, ref data, id, id.Capacity, out _);
                var problem = CM_Get_DevNode_Status(out _, out var code, data.Instance, 0) == 0 && code != 0 ? Problem(code) : null;
                list.Add(new(name.Trim(), cls, KindOf(cls, id.ToString()), Text(set, ref data, Manufacturer) ?? "", version, date, provider, id.ToString(), problem));
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return list.OrderBy(d => d.Kind).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Drivers store their date as month-day-year whatever the language of Windows.</summary>
    internal static DateTime? ParseDate(string? s) => DateTime.TryParseExact(s, "M-d-yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    internal static DeviceKind KindOf(string cls, string instanceId) => cls.ToLowerInvariant() switch
    {
        "display" => DeviceKind.Graphics, "monitor" => DeviceKind.Display, "bluetooth" => DeviceKind.Bluetooth, "media" or "audioendpoint" or "audioprocessingobject" => DeviceKind.Audio,
        "printer" or "printqueue" or "wsdprintdevice" => DeviceKind.Printers, "hidclass" or "mouse" or "keyboard" or "xnacomposite" or "xboxcomposite" => DeviceKind.Input,
        "net" => DeviceKind.Network, "diskdrive" or "volume" or "scsiadapter" or "hdc" or "cdrom" => DeviceKind.Storage, "camera" or "image" => DeviceKind.Camera,
        "usb" or "usbdevice" => DeviceKind.Usb, "system" or "processor" or "computer" or "firmware" or "securitydevices" => DeviceKind.System,
        _ => instanceId.StartsWith("USB", StringComparison.OrdinalIgnoreCase) ? DeviceKind.Usb : DeviceKind.Other,
    };

    internal static string Problem(uint code) => code switch
    {
        1 => "It isn't set up correctly (code 1).", 10 => "It can't start (code 10).", 12 => "It can't find enough free resources (code 12).", 14 => "It needs a restart to work (code 14).",
        18 => "Its driver has to be reinstalled (code 18).", 22 => "It is turned off (code 22).", 24 => "It isn't working properly or not all of its drivers are installed (code 24).",
        28 => "It has no driver (code 28).", 31 => "Windows can't load its driver (code 31).", 39 => "Its driver is damaged or missing (code 39).", 43 => "It reported a problem and Windows stopped it (code 43).",
        45 => "It isn't connected right now (code 45).", 52 => "Its driver isn't signed (code 52).", _ => $"Windows reports a problem (code {code}).",
    };

    private static string? Text(IntPtr set, ref DevInfo d, uint property)
    {
        var buffer = new byte[2048];
        if (!SetupDiGetDeviceRegistryPropertyW(set, ref d, property, out _, buffer, buffer.Length, out var size) || size < 2) return null;
        var s = Encoding.Unicode.GetString(buffer, 0, Math.Min(size, buffer.Length)).Split('\0')[0];
        return s.Length > 0 ? s : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevInfo { public uint Size; public Guid Class; public uint Instance; public IntPtr Reserved; }

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr SetupDiGetClassDevsW(IntPtr cls, string? enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref DevInfo data);
    [DllImport("setupapi.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref DevInfo data, uint property, out uint type, byte[] buffer, int size, out int needed);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref DevInfo data, StringBuilder id, int size, out int needed);
    [DllImport("setupapi.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("cfgmgr32.dll")] private static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint instance, uint flags);
}
