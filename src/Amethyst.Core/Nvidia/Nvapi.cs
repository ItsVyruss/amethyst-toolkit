using System.Runtime.InteropServices;
using System.Text;

namespace Amethyst.Core.Nvidia;

public sealed class NvapiException(string function, int status)
    : Exception($"{function} failed: {Nvapi.Describe(status)} ({status})")
{
    public int Status { get; } = status;
}

/// <summary>
/// Minimal binding to the NVIDIA driver settings (DRS) API in nvapi64.dll, the same API NVIDIA Profile
/// Inspector uses. Functions are resolved through nvapi_QueryInterface using NVIDIA's published IDs.
/// Structs are laid out by hand from nvapi.h so no marshalling surprises occur.
/// </summary>
internal static unsafe class Nvapi
{
    public const int OK = 0;
    public const int SETTING_NOT_FOUND = -160;
    public const int PROFILE_NOT_FOUND = -163;
    public const int EXECUTABLE_NOT_FOUND = -166;
    public const int INCOMPATIBLE_STRUCT_VERSION = -9;

    public const int UnicodeChars = 2048;            // NvAPI_UnicodeString
    public const int UnicodeBytes = UnicodeChars * 2;
    public const int BinaryMax = 4096;

    // NVDRS_SETTING_V1 layout
    public const int SettingSize = 12320;
    public const int OffName = 4, OffId = 4100, OffType = 4104, OffLocation = 4108, OffIsCurrentPredefined = 4112,
        OffIsPredefinedValid = 4116, OffPredefined = 4120, OffCurrent = 8220;
    public static uint SettingVersion => SettingSize | (1u << 16);

    // NVDRS_PROFILE_V1: version, name, gpuSupport, isPredefined, numOfApps, numOfSettings
    public const int ProfileSize = 4 + UnicodeBytes + 16;
    public static uint ProfileVersion => ProfileSize | (1u << 16);

    public enum SettingType : uint { Dword = 0, Binary = 1, String = 2, WString = 3, Qword = 4 }
    public enum SettingLocation : uint { CurrentProfile = 0, GlobalProfile = 1, BaseProfile = 2, Default = 3 }

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr QueryInterface(uint id);

    private static readonly Dictionary<uint, IntPtr> Cache = new();
    private static bool _initialized;

    private static IntPtr Fn(uint id, string name)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(id, out var p)) return p;
            p = QueryInterface(id);
            if (p == IntPtr.Zero) throw new EntryPointNotFoundException($"The NVIDIA driver does not provide {name}.");
            Cache[id] = p;
            return p;
        }
    }

    private static void Check(string fn, int status)
    {
        if (status != OK) throw new NvapiException(fn, status);
    }

    public static bool IsAvailable(out string reason)
    {
        try
        {
            Initialize();
            reason = "";
            return true;
        }
        catch (DllNotFoundException)
        {
            reason = "No NVIDIA driver was found (nvapi64.dll is missing).";
        }
        catch (Exception ex)
        {
            reason = ex.Message;
        }
        return false;
    }

    public static void Initialize()
    {
        if (_initialized) return;
        Infrastructure.ReadOnlySession.Guard("open the NVIDIA driver interface");
        var f = (delegate* unmanaged[Cdecl]<int>)Fn(0x0150E828, "NvAPI_Initialize");
        Check("NvAPI_Initialize", f());
        _initialized = true;
    }

    /// <summary>
    /// Lets go of the driver. After the display driver has restarted, the old connection no longer answers; the next
    /// call opens a new one.
    /// </summary>
    public static void Unload()
    {
        if (!_initialized) return;
        _initialized = false;
        try { ((delegate* unmanaged[Cdecl]<int>)Fn(0xD22BDD7E, "NvAPI_Unload"))(); }
        catch (EntryPointNotFoundException) { }
    }

    /// <summary>Every graphics card the driver runs, with where it sits on the PCI bus. Details that fail are left out.</summary>
    public static List<(string? Name, uint Bus, uint Device)> EnumGpus()
    {
        Initialize();
        const int maxGpus = 64, shortString = 64;
        var handles = stackalloc IntPtr[maxGpus];
        uint count = 0;
        Check("EnumPhysicalGPUs", ((delegate* unmanaged[Cdecl]<IntPtr*, uint*, int>)Fn(0xE5AC921F, "EnumPhysicalGPUs"))(handles, &count));
        var list = new List<(string?, uint, uint)>();
        var name = stackalloc byte[shortString + 1];
        for (var i = 0; i < Math.Min(count, maxGpus); i++)
        {
            uint bus = 0, device = 0;
            if (((delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)Fn(0x1BE0B8E5, "GPU_GetBusId"))(handles[i], &bus) != OK
                || ((delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)Fn(0x2A0A350F, "GPU_GetBusSlotId"))(handles[i], &device) != OK) continue;
            new Span<byte>(name, shortString + 1).Clear();
            var named = ((delegate* unmanaged[Cdecl]<IntPtr, byte*, int>)Fn(0xCEEE8E9F, "GPU_GetFullName"))(handles[i], name) == OK;
            list.Add((named ? Marshal.PtrToStringAnsi((IntPtr)name) : null, bus, device));
        }
        return list;
    }

    /// <summary>
    /// NvAPI_Disp_GetVRRInfo for a Windows display name such as \\.\DISPLAY1: bit 0 active, 1 possible, 2 requested,
    /// 3 indicator shown, 4 display in VRR mode. Null when the display isn't on this driver or the call isn't supported.
    /// </summary>
    public static uint? VrrFlags(string displayName)
    {
        Initialize();
        uint id;
        fixed (byte* n = Encoding.ASCII.GetBytes(displayName + "\0"))
            if (((delegate* unmanaged[Cdecl]<byte*, uint*, int>)Fn(0xAE457190, "DISP_GetDisplayIdByDisplayName"))(n, &id) != OK) return null;
        var info = stackalloc uint[6]; // version, flags, reserved[4]
        new Span<uint>(info, 6).Clear();
        info[0] = 24 | (1u << 16);
        return ((delegate* unmanaged[Cdecl]<uint, uint*, int>)Fn(0xDF8FDA57, "Disp_GetVRRInfo"))(id, info) == OK ? info[1] : null;
    }

    public static string Describe(int status) => status switch
    {
        -1 => "generic error",
        -3 => "no NVIDIA GPU found",
        -4 => "the NVIDIA driver library could not be loaded",
        -5 => "invalid argument",
        -6 => "NVAPI is not initialised",
        -9 => "incompatible structure version",
        -101 => "NVAPI not supported by this driver",
        -137 => "invalid user privilege (administrator rights are needed)",
        -160 => "setting not found",
        -161 => "setting is not supported on this driver",
        -163 => "profile not found",
        -164 => "a profile with this name already exists",
        -165 => "invalid profile name",
        -166 => "application not found",
        -167 => "the application is already in another profile",
        -168 => "this application already exists in the profile",
        -169 => "an application with this name already exists",
        -170 => "invalid application name",
        -171 => "this profile is predefined by NVIDIA and cannot be changed this way",
        _ => "NVAPI error",
    };

    public static IntPtr CreateSession()
    {
        Initialize();
        IntPtr h;
        Check("DRS_CreateSession", ((delegate* unmanaged[Cdecl]<IntPtr*, int>)Fn(0x0694D52E, "DRS_CreateSession"))(&h));
        return h;
    }

    public static void DestroySession(IntPtr s) =>
        ((delegate* unmanaged[Cdecl]<IntPtr, int>)Fn(0xDAD9CFF8, "DRS_DestroySession"))(s);

    public static void LoadSettings(IntPtr s) =>
        Check("DRS_LoadSettings", ((delegate* unmanaged[Cdecl]<IntPtr, int>)Fn(0x375DBD6B, "DRS_LoadSettings"))(s));

    public static void SaveSettings(IntPtr s) =>
        Check("DRS_SaveSettings", ((delegate* unmanaged[Cdecl]<IntPtr, int>)Fn(0xFCBC7E14, "DRS_SaveSettings"))(s));

    public static IntPtr GetBaseProfile(IntPtr s)
    {
        IntPtr p;
        Check("DRS_GetBaseProfile", ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr*, int>)Fn(0xDA8466A0, "DRS_GetBaseProfile"))(s, &p));
        return p;
    }

    /// <summary>Returns IntPtr.Zero when no profile has this name.</summary>
    public static IntPtr FindProfileByName(IntPtr s, string name)
    {
        var buf = UnicodeBuffer(name);
        IntPtr p;
        int status;
        fixed (byte* b = buf)
            status = ((delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr*, int>)Fn(0x7E4A9A0B, "DRS_FindProfileByName"))(s, b, &p);
        if (status == PROFILE_NOT_FOUND) return IntPtr.Zero;
        Check("DRS_FindProfileByName", status);
        return p;
    }

    public static IntPtr CreateProfile(IntPtr s, string name)
    {
        var buf = new byte[ProfileSize];
        BitConverter.GetBytes(ProfileVersion).CopyTo(buf, 0);
        WriteUnicode(buf, 4, name);
        IntPtr p;
        fixed (byte* b = buf)
            Check("DRS_CreateProfile", ((delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr*, int>)Fn(0xCC176068, "DRS_CreateProfile"))(s, b, &p));
        return p;
    }

    public static void DeleteProfile(IntPtr s, IntPtr profile) =>
        Check("DRS_DeleteProfile", ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)Fn(0x17093206, "DRS_DeleteProfile"))(s, profile));

    public static (string Name, bool Predefined, uint Apps, uint Settings) GetProfileInfo(IntPtr s, IntPtr profile)
    {
        var buf = new byte[ProfileSize];
        BitConverter.GetBytes(ProfileVersion).CopyTo(buf, 0);
        fixed (byte* b = buf)
            Check("DRS_GetProfileInfo", ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, byte*, int>)Fn(0x61CD6FD6, "DRS_GetProfileInfo"))(s, profile, b));
        var off = 4 + UnicodeBytes;
        return (ReadUnicode(buf, 4), BitConverter.ToUInt32(buf, off + 4) != 0, BitConverter.ToUInt32(buf, off + 8), BitConverter.ToUInt32(buf, off + 12));
    }

    /// <summary>Raw NVDRS_SETTING bytes for a setting, or null if it is not set anywhere for this profile.</summary>
    public static byte[]? GetSetting(IntPtr s, IntPtr profile, uint id)
    {
        var buf = NewSetting();
        int status;
        fixed (byte* b = buf)
            status = ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, byte*, int>)Fn(0x73BF8338, "DRS_GetSetting"))(s, profile, id, b);
        if (status == SETTING_NOT_FOUND) return null;
        Check("DRS_GetSetting", status);
        return buf;
    }

    public static void SetSetting(IntPtr s, IntPtr profile, byte[] setting)
    {
        fixed (byte* b = setting)
            Check("DRS_SetSetting", ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, byte*, int>)Fn(0x577DD202, "DRS_SetSetting"))(s, profile, b));
    }

    /// <summary>Removes a user value so the driver default applies again. Missing settings are not an error.</summary>
    public static void DeleteProfileSetting(IntPtr s, IntPtr profile, uint id)
    {
        var status = ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, int>)Fn(0xE4A26362, "DRS_DeleteProfileSetting"))(s, profile, id);
        if (status != SETTING_NOT_FOUND) Check("DRS_DeleteProfileSetting", status);
    }

    /// <summary>Reads up to <paramref name="max"/> settings stored in a profile.</summary>
    public static List<byte[]> EnumSettings(IntPtr s, IntPtr profile, int max = 512)
    {
        var result = new List<byte[]>();
        var batch = 32;
        uint start = 0;
        while (result.Count < max)
        {
            var buf = new byte[SettingSize * batch];
            for (var i = 0; i < batch; i++) BitConverter.GetBytes(SettingVersion).CopyTo(buf, i * SettingSize);
            uint count = (uint)batch;
            int status;
            fixed (byte* b = buf)
                status = ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, uint*, byte*, int>)Fn(0xAE3039DA, "DRS_EnumSettings"))(s, profile, start, &count, b);
            if (status == -7 /* END_ENUMERATION */ || count == 0) break;
            Check("DRS_EnumSettings", status);
            for (var i = 0; i < count; i++) result.Add(buf.AsSpan(i * SettingSize, SettingSize).ToArray());
            if (count < batch) break;
            start += count;
        }
        return result;
    }

    /// <summary>Returns the profile an executable is attached to, or IntPtr.Zero if none.</summary>
    public static IntPtr FindProfileOfApplication(IntPtr s, string exe)
    {
        var appBuf = UnicodeBuffer(exe);
        foreach (var version in new[] { 4, 3, 2, 1 })
        {
            var app = NewApplication(version, out _);
            IntPtr p;
            int status;
            fixed (byte* a = appBuf)
            fixed (byte* b = app)
                status = ((delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr*, byte*, int>)Fn(0xEEE566B2, "DRS_FindApplicationByName"))(s, a, &p, b);
            if (status == INCOMPATIBLE_STRUCT_VERSION) continue;
            if (status == EXECUTABLE_NOT_FOUND) return IntPtr.Zero;
            Check("DRS_FindApplicationByName", status);
            return p;
        }
        return IntPtr.Zero;
    }

    public static void DeleteApplication(IntPtr s, IntPtr profile, string exe)
    {
        var appBuf = UnicodeBuffer(exe);
        int status;
        fixed (byte* a = appBuf)
            status = ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, byte*, int>)Fn(0x2C694BC6, "DRS_DeleteApplication"))(s, profile, a);
        if (status != EXECUTABLE_NOT_FOUND) Check("DRS_DeleteApplication", status);
    }

    /// <summary>Adds an executable to a profile, trying newer struct versions first.</summary>
    public static void CreateApplication(IntPtr s, IntPtr profile, string exe, string? fileInFolder = null)
    {
        int status = INCOMPATIBLE_STRUCT_VERSION;
        // fileInFolder only exists from V2 on, so a find-file condition is never silently dropped.
        foreach (var version in string.IsNullOrEmpty(fileInFolder) ? new[] { 4, 3, 2, 1 } : new[] { 4, 3, 2 })
        {
            var app = NewApplication(version, out _);
            WriteUnicode(app, 8, exe);
            if (!string.IsNullOrEmpty(fileInFolder)) WriteUnicode(app, 8 + UnicodeBytes * 3, fileInFolder);
            fixed (byte* b = app)
                status = ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, byte*, int>)Fn(0x4347A9DE, "DRS_CreateApplication"))(s, profile, b);
            if (status != INCOMPATIBLE_STRUCT_VERSION) break;
        }
        if (status == -168) return; // already in this profile
        Check("DRS_CreateApplication", status);
    }

    private static byte[] NewApplication(int version, out int size)
    {
        // V1: version, isPredefined, appName, userFriendlyName, launcher. V2 adds fileInFolder.
        // V3 adds a bitfield DWORD (isMetro, isCommandLine). V4 adds commandLine.
        size = version switch
        {
            1 => 8 + UnicodeBytes * 3,
            2 => 8 + UnicodeBytes * 4,
            3 => 8 + UnicodeBytes * 4 + 4,
            _ => 8 + UnicodeBytes * 5 + 4,
        };
        var buf = new byte[size];
        BitConverter.GetBytes((uint)size | ((uint)version << 16)).CopyTo(buf, 0);
        return buf;
    }

    public static string GetDriverVersion()
    {
        Initialize();
        uint version;
        var branch = new byte[64];
        int status;
        fixed (byte* b = branch)
            status = ((delegate* unmanaged[Cdecl]<uint*, byte*, int>)Fn(0x2926AAAD, "SYS_GetDriverAndBranchVersion"))(&version, b);
        Check("SYS_GetDriverAndBranchVersion", status);
        return $"{version / 100}.{version % 100:00}";
    }

    /// <summary>The driver's branch, such as "r615_00". Null when it doesn't say.</summary>
    public static string? GetDriverBranch()
    {
        Initialize();
        uint version;
        var branch = new byte[64];
        fixed (byte* b = branch)
            Check("SYS_GetDriverAndBranchVersion", ((delegate* unmanaged[Cdecl]<uint*, byte*, int>)Fn(0x2926AAAD, "SYS_GetDriverAndBranchVersion"))(&version, b));
        var text = Encoding.ASCII.GetString(branch).Split('\0')[0].Trim();
        return text.Length > 0 ? text : null;
    }

    /// <summary>Every NVIDIA GPU with its PCI device number, chip family (NV_GPU_ARCHITECTURE_ID in nvapi.h) and video BIOS. Read-only.</summary>
    public static List<(int Device, uint Architecture, string? VideoBios)> GetGpus()
    {
        Initialize();
        var handles = stackalloc IntPtr[64];
        uint count = 0;
        Check("EnumPhysicalGPUs", ((delegate* unmanaged[Cdecl]<IntPtr*, uint*, int>)Fn(0xE5AC921F, "EnumPhysicalGPUs"))(handles, &count));
        var list = new List<(int, uint, string?)>();
        var bios = new byte[64];
        var arch = stackalloc uint[4]; // NV_GPU_ARCH_INFO_V2: version, architecture, implementation, revision
        for (var i = 0; i < count && i < 64; i++)
        {
            uint device, subsystem, revision, external;
            if (((delegate* unmanaged[Cdecl]<IntPtr, uint*, uint*, uint*, uint*, int>)Fn(0x2DDFB66E, "GPU_GetPCIIdentifiers"))(handles[i], &device, &subsystem, &revision, &external) != OK) continue;
            arch[0] = 16 | (2u << 16);
            var known = ((delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)Fn(0xD8265D24, "GPU_GetArchInfo"))(handles[i], arch) == OK;
            string? text = null;
            Array.Clear(bios);
            fixed (byte* b = bios)
                if (((delegate* unmanaged[Cdecl]<IntPtr, byte*, int>)Fn(0xA561FD7D, "GPU_GetVbiosVersionString"))(handles[i], b) == OK) text = Encoding.ASCII.GetString(bios).Split('\0')[0].Trim();
            list.Add(((int)(device >> 16), known ? arch[1] : 0, string.IsNullOrEmpty(text) ? null : text));
        }
        return list;
    }

    public static byte[] NewSetting()
    {
        var buf = new byte[SettingSize];
        BitConverter.GetBytes(SettingVersion).CopyTo(buf, 0);
        return buf;
    }

    public static byte[] UnicodeBuffer(string text)
    {
        var buf = new byte[UnicodeBytes];
        WriteUnicode(buf, 0, text);
        return buf;
    }

    public static void WriteUnicode(byte[] buf, int offset, string text)
    {
        var bytes = Encoding.Unicode.GetBytes(text.Length >= UnicodeChars ? text[..(UnicodeChars - 1)] : text);
        bytes.CopyTo(buf, offset);
    }

    public static string ReadUnicode(byte[] buf, int offset)
    {
        var span = buf.AsSpan(offset, UnicodeBytes);
        var len = 0;
        while (len + 1 < span.Length && (span[len] != 0 || span[len + 1] != 0)) len += 2;
        return Encoding.Unicode.GetString(span[..len]);
    }
}
