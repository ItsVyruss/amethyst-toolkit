using System.Runtime.InteropServices;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Network;

/// <summary>The current Wi-Fi connection, read through the WLAN API (wlanapi.dll). Read-only; nothing here changes the router or the connection.</summary>
public sealed class WifiStatus
{
    public string InterfaceGuid { get; set; } = "";
    public string Description { get; set; } = "";
    public string State { get; set; } = "";
    public string? Ssid { get; set; }
    public string? Bssid { get; set; }
    public string? PhyType { get; set; }
    /// <summary>Windows' 0-100 signal quality.</summary>
    public int? SignalQuality { get; set; }
    public int? RssiDbm { get; set; }
    public int? RxRateMbps { get; set; }
    public int? TxRateMbps { get; set; }
    public int? Channel { get; set; }
    public int? FrequencyMhz { get; set; }
    public string? Band { get; set; }
    public string? Authentication { get; set; }
    public List<string> SupportedPhyTypes { get; set; } = [];

    public bool Connected => string.Equals(State, "connected", StringComparison.OrdinalIgnoreCase);
}

public static class WifiMath
{
    /// <summary>The Wi-Fi channel for a centre frequency in MHz (2.4, 5 and 6 GHz bands).</summary>
    public static int? Channel(int mhz) => mhz switch
    {
        2484 => 14,
        >= 2412 and < 2484 => (mhz - 2407) / 5,
        >= 5160 and <= 5885 => (mhz - 5000) / 5,
        >= 5955 and <= 7115 => (mhz - 5950) / 5,
        _ => null,
    };

    public static string? Band(int mhz) => mhz switch
    {
        >= 2400 and < 2500 => "2.4 GHz",
        >= 5150 and < 5925 => "5 GHz",
        >= 5925 and <= 7125 => "6 GHz",
        _ => null,
    };

    /// <summary>Name of a DOT11_PHY_TYPE value.</summary>
    public static string PhyName(int phy) => phy switch
    {
        1 => "802.11 (FHSS)",
        2 => "802.11 (DSSS)",
        3 => "802.11 (IR)",
        4 => "802.11a",
        5 => "802.11b",
        6 => "802.11g",
        7 => "802.11n (Wi-Fi 4)",
        8 => "802.11ac (Wi-Fi 5)",
        9 => "802.11ad (WiGig)",
        10 => "802.11ax (Wi-Fi 6/6E)",
        11 => "802.11be (Wi-Fi 7)",
        _ => "Unknown",
    };

    /// <summary>Windows' signal quality (0-100) is linear from -100 dBm to -50 dBm; used when RSSI isn't available.</summary>
    public static int QualityToDbm(int quality) => Math.Clamp(quality, 0, 100) / 2 - 100;

    public static string SignalLabel(int dbm) => dbm switch
    {
        >= -55 => "Excellent",
        >= -67 => "Good",
        >= -75 => "Fair: fine for browsing, may stutter in games and calls",
        _ => "Weak: expect drops and high latency",
    };
}

/// <summary>Reads the Wi-Fi connection state. Read-only.</summary>
public static class WifiReader
{
    public static List<WifiStatus> Read() => NetNative.ReadWifi();
}

internal static class NetNative
{
    // ---------- WLAN ----------

    [DllImport("wlanapi.dll")] private static extern int WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr handle);
    [DllImport("wlanapi.dll")] private static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern int WlanQueryInterface(IntPtr handle, ref Guid iface, int opCode, IntPtr reserved, out int dataSize, out IntPtr data, IntPtr opcodeValueType);
    [DllImport("wlanapi.dll")] private static extern int WlanGetNetworkBssList(IntPtr handle, ref Guid iface, IntPtr ssid, int bssType, bool securityEnabled, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern int WlanGetInterfaceCapability(IntPtr handle, ref Guid iface, IntPtr reserved, out IntPtr capability);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr memory);

    private const int OpCurrentConnection = 7, OpRssi = 0x10000102;
    private static readonly string[] States = ["not ready", "connected", "ad hoc network formed", "disconnecting", "disconnected", "associating", "discovering", "authenticating"];

    /// <summary>All Wi-Fi interfaces and their connection. Empty when there's no Wi-Fi or the WLAN service isn't running.</summary>
    public static List<WifiStatus> ReadWifi()
    {
        var result = new List<WifiStatus>();
        IntPtr handle = IntPtr.Zero, list = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out handle) != 0) return result;
            if (WlanEnumInterfaces(handle, IntPtr.Zero, out list) != 0) return result;
            var count = Marshal.ReadInt32(list);
            // WLAN_INTERFACE_INFO_LIST: two DWORDs, then entries of GUID (16) + WCHAR[256] (512) + state (4) = 532 bytes.
            for (var i = 0; i < count; i++)
            {
                var entry = list + 8 + i * 532;
                var guid = Marshal.PtrToStructure<Guid>(entry);
                var w = new WifiStatus
                {
                    InterfaceGuid = guid.ToString("B").ToUpperInvariant(),
                    Description = Marshal.PtrToStringUni(entry + 16) ?? "",
                };
                var state = Marshal.ReadInt32(entry + 16 + 512);
                w.State = state >= 0 && state < States.Length ? States[state] : "unknown";
                if (w.Connected) ReadConnection(handle, guid, w);
                ReadCapability(handle, guid, w);
                result.Add(w);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // No WLAN API (Server Core without the wireless feature).
        }
        catch (Exception ex)
        {
            Log.Warn("Reading Wi-Fi status: " + ex.Message);
        }
        finally
        {
            if (list != IntPtr.Zero) WlanFreeMemory(list);
            if (handle != IntPtr.Zero) WlanCloseHandle(handle, IntPtr.Zero);
        }
        return result;
    }

    private static void ReadConnection(IntPtr handle, Guid guid, WifiStatus w)
    {
        if (WlanQueryInterface(handle, ref guid, OpCurrentConnection, IntPtr.Zero, out _, out var data, IntPtr.Zero) != 0) return;
        try
        {
            // WLAN_CONNECTION_ATTRIBUTES: state(4) mode(4) profile WCHAR[256](512) then WLAN_ASSOCIATION_ATTRIBUTES at 520:
            // SSID length(4) + SSID[32], BSS type(4), BSSID[6], pad(2), PHY type(4), PHY index(4), signal quality(4), rx rate(4), tx rate(4)
            // then WLAN_SECURITY_ATTRIBUTES at 588: enabled(4), 802.1X(4), auth algorithm(4), cipher(4).
            var ssidLen = Math.Clamp(Marshal.ReadInt32(data + 520), 0, 32);
            var ssid = new byte[ssidLen];
            Marshal.Copy(data + 524, ssid, 0, ssidLen);
            w.Ssid = System.Text.Encoding.UTF8.GetString(ssid);
            var mac = new byte[6];
            Marshal.Copy(data + 560, mac, 0, 6);
            w.Bssid = string.Join(":", mac.Select(b => b.ToString("x2")));
            w.PhyType = WifiMath.PhyName(Marshal.ReadInt32(data + 568));
            w.SignalQuality = Marshal.ReadInt32(data + 576);
            w.RxRateMbps = Marshal.ReadInt32(data + 580) / 1000;
            w.TxRateMbps = Marshal.ReadInt32(data + 584) / 1000;
            w.Authentication = Marshal.ReadInt32(data + 596) switch
            {
                1 => "Open", 2 => "Shared key", 3 => "WPA-Enterprise", 4 => "WPA-Personal", 6 => "WPA2-Enterprise", 7 => "WPA2-Personal",
                8 => "WPA3-Enterprise (192-bit)", 9 => "WPA3-Personal", 10 => "OWE", 11 => "WPA3-Enterprise", _ => null,
            };
            FindFrequency(handle, guid, mac, w);
        }
        finally { WlanFreeMemory(data); }

        if (WlanQueryInterface(handle, ref guid, OpRssi, IntPtr.Zero, out _, out var rssi, IntPtr.Zero) == 0)
        {
            try { var v = Marshal.ReadInt32(rssi); if (v is < 0 and > -120) w.RssiDbm = v; }
            finally { WlanFreeMemory(rssi); }
        }
        w.RssiDbm ??= w.SignalQuality is { } q ? WifiMath.QualityToDbm(q) : null;
    }

    private static void FindFrequency(IntPtr handle, Guid guid, byte[] bssid, WifiStatus w)
    {
        // dot11_BSS_type_any = 3. WLAN_BSS_LIST: total size(4), count(4), then WLAN_BSS_ENTRY[] of 360 bytes;
        // BSSID at +40, centre frequency (kHz) at +92.
        if (WlanGetNetworkBssList(handle, ref guid, IntPtr.Zero, 3, false, IntPtr.Zero, out var list) != 0) return;
        try
        {
            var count = Marshal.ReadInt32(list + 4);
            for (var i = 0; i < count; i++)
            {
                var e = list + 8 + i * 360;
                var mac = new byte[6];
                Marshal.Copy(e + 40, mac, 0, 6);
                if (!mac.SequenceEqual(bssid)) continue;
                var mhz = Marshal.ReadInt32(e + 92) / 1000;
                w.FrequencyMhz = mhz;
                w.Channel = WifiMath.Channel(mhz);
                w.Band = WifiMath.Band(mhz);
                break;
            }
        }
        finally { WlanFreeMemory(list); }
    }

    private static void ReadCapability(IntPtr handle, Guid guid, WifiStatus w)
    {
        // WLAN_INTERFACE_CAPABILITY: type(4) 802.11d(4) max SSIDs(4) max BSSIDs(4) count(4) then DOT11_PHY_TYPE[64].
        if (WlanGetInterfaceCapability(handle, ref guid, IntPtr.Zero, out var cap) != 0) return;
        try
        {
            var n = Math.Clamp(Marshal.ReadInt32(cap + 16), 0, 64);
            for (var i = 0; i < n; i++)
            {
                var name = WifiMath.PhyName(Marshal.ReadInt32(cap + 20 + i * 4));
                if (!w.SupportedPhyTypes.Contains(name)) w.SupportedPhyTypes.Add(name);
            }
        }
        finally { WlanFreeMemory(cap); }
    }

    // ---------- Power plan: Wireless Adapter Settings > Power Saving Mode ----------

    private static Guid _wifiSubgroup = new("19cbb8fa-5279-450e-9fac-8a3d5fedd0c1");
    private static Guid _wifiPowerSetting = new("12bbebe6-58d6-4636-95bb-3217ef867c1a");

    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);

    private static Guid? ActiveScheme()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0 || ptr == IntPtr.Zero) return null;
        try { return Marshal.PtrToStructure<Guid>(ptr); }
        finally { LocalFree(ptr); }
    }

    public static (uint? Ac, uint? Dc) ReadWifiPower()
    {
        try
        {
            if (ActiveScheme() is not { } scheme) return (null, null);
            uint? ac = PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref _wifiSubgroup, ref _wifiPowerSetting, out var a) == 0 ? a : null;
            uint? dc = PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref _wifiSubgroup, ref _wifiPowerSetting, out var d) == 0 ? d : null;
            return (ac, dc);
        }
        catch (Exception ex)
        {
            Log.Warn("Reading Wi-Fi power saving: " + ex.Message);
            return (null, null);
        }
    }

    public static void WriteWifiPower(bool ac, uint value)
    {
        Infrastructure.ReadOnlySession.Guard("change power settings");
        if (ActiveScheme() is not { } scheme) throw new InvalidOperationException("Windows did not report an active power plan.");
        var rc = ac
            ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref _wifiSubgroup, ref _wifiPowerSetting, value)
            : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref _wifiSubgroup, ref _wifiPowerSetting, value);
        if (rc != 0) throw new InvalidOperationException($"Windows refused the power plan change (error {rc}).");
        // Re-activating the plan makes the new value take effect now.
        PowerSetActiveScheme(IntPtr.Zero, ref scheme);
    }
}
