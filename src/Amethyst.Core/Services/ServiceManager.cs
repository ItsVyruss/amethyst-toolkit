using System.ComponentModel;
using System.Runtime.InteropServices;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Services;

public enum ServiceStart { Automatic, AutomaticDelayed, Manual, Disabled }

public static class ServiceStartNames
{
    public static string Label(ServiceStart s) => s == ServiceStart.AutomaticDelayed ? "Automatic (delayed)" : s.ToString();
    public static bool Valid(ServiceStart s) => Enum.IsDefined(s);
}

public sealed class ServiceInfo
{
    public string Name { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Description { get; init; } = "";
    public string BinaryPath { get; init; } = "";
    public ServiceStart Start { get; init; }
    public bool Running { get; init; }
    public bool IsMicrosoft { get; init; }
    /// <summary>Services this one needs (display names).</summary>
    public List<string> DependsOn { get; init; } = [];
    /// <summary>Installed services that need this one (display names).</summary>
    public List<string> RequiredBy { get; set; } = [];
    public ServiceAdvice Advice { get; set; } = new(ServiceSafety.Locked, "");
}

public sealed class ServiceBackup
{
    public DateTime Captured { get; set; }
    public ServiceStart Start { get; set; }
    public string DisplayName { get; set; } = "";
    public string AppVersion { get; set; } = "";
    public int WindowsBuild { get; set; }
}

/// <summary>The startup type each service had before Amethyst first changed it.</summary>
public static class ServiceBackups
{
    private static string FilePath => Path.Combine(AppPaths.Backups, "services.json");
    private static readonly object Gate = new();

    public static Dictionary<string, ServiceBackup> All()
    {
        lock (Gate) return new(Json.LoadStored<Dictionary<string, ServiceBackup>>(FilePath) ?? new(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Returns false when an original is already stored; it is never replaced.</summary>
    public static bool AddIfMissing(string service, ServiceBackup backup)
    {
        lock (Gate)
        {
            using var hold = Json.Hold(FilePath);
            var all = All();
            if (!all.TryAdd(service, backup)) return false;
            Json.Save(FilePath, all);
            return true;
        }
    }

    public static void Remove(string service)
    {
        lock (Gate)
        {
            using var hold = Json.Hold(FilePath);
            var all = All();
            if (all.Remove(service)) Json.Save(FilePath, all);
        }
    }
}

/// <summary>
/// Lists Windows services and changes how they start, through the service control manager. Changing the startup type
/// never stops a running service. <see cref="ServiceCatalog"/> decides what may be changed, and the elevated worker
/// checks that again for itself.
/// </summary>
public static class ServiceManager
{
    public static bool ValidName(string name) => name.Length is > 0 and <= 256 && !name.Any(c => c is '/' or '\\' or '"' || char.IsControl(c));

    public static List<ServiceInfo> List()
    {
        using var scm = Open(OpenSCManagerW(null, null, ScManagerConnect | ScManagerEnumerate));
        var raw = new List<(ServiceInfo Info, List<string> Deps)>();
        foreach (var (name, display, state, flagsType) in Enumerate(scm))
        {
            // Copies made for one signed-in user ("CDPUserSvc_1a2b3"): Windows recreates them at every sign-in.
            if ((flagsType & 0x80) != 0) continue;
            if (Read(scm, name, display, state) is { } s) raw.Add(s);
        }
        var names = raw.ToDictionary(r => r.Info.Name, r => r.Info, StringComparer.OrdinalIgnoreCase);
        foreach (var (info, deps) in raw)
            foreach (var d in deps)
                if (names.TryGetValue(d, out var needed)) { info.DependsOn.Add(needed.DisplayName); needed.RequiredBy.Add(info.DisplayName); }
        foreach (var (info, _) in raw) info.Advice = ServiceCatalog.Classify(info);
        return raw.Select(r => r.Info).OrderBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// Sets the startup type after saving the original, then reads it back. Refuses services Amethyst protects.
    /// </summary>
    public static TweakResult SetStart(string name, ServiceStart start)
    {
        var s = List().FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        if (s == null) return new(name, name, false, "That service isn't installed any more.");
        if (s.Advice.Safety == ServiceSafety.Locked) return new(name, s.DisplayName, false, "Amethyst doesn't change this service. " + s.Advice.Reason);
        if (s.Start == start) return new(name, s.DisplayName, true, "Already set to " + ServiceStartNames.Label(start));
        ServiceBackups.AddIfMissing(s.Name, new ServiceBackup { Captured = DateTime.Now, Start = s.Start, DisplayName = s.DisplayName, AppVersion = AppInfo.Version, WindowsBuild = WindowsVersion.Build });
        return Write(s, start);
    }

    /// <summary>Puts back the startup type the service had before Amethyst changed it.</summary>
    public static TweakResult Restore(string name)
    {
        var backup = ServiceBackups.All().GetValueOrDefault(name);
        if (backup == null) return new(name, name, false, "No saved original for this service.");
        var s = List().FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        if (s == null) return new(name, backup.DisplayName, false, "That service isn't installed any more, so there is nothing to restore. The backup was kept.");
        if (s.Advice.Safety == ServiceSafety.Locked) return new(name, s.DisplayName, false, "Amethyst doesn't change this service. " + s.Advice.Reason);
        var r = s.Start == backup.Start ? new TweakResult(name, s.DisplayName, true, "Already at its original startup type") : Write(s, backup.Start);
        if (r.Success) ServiceBackups.Remove(name);
        return r;
    }

    private static TweakResult Write(ServiceInfo s, ServiceStart start)
    {
        ReadOnlySession.Guard("change services");
        using (var scm = Open(OpenSCManagerW(null, null, ScManagerConnect)))
        using (var h = Open(OpenServiceW(scm, s.Name, ServiceChangeConfig | ServiceQueryConfig)))
        {
            var type = start switch { ServiceStart.Automatic or ServiceStart.AutomaticDelayed => 2u, ServiceStart.Manual => 3u, _ => 4u };
            if (!ChangeServiceConfigW(h, NoChange, type, NoChange, null, null, IntPtr.Zero, null, null, null, null)) throw new Win32Exception();
            if (type == 2)
            {
                var delayed = start == ServiceStart.AutomaticDelayed ? 1 : 0;
                if (!ChangeServiceConfig2W(h, ConfigDelayedAutoStart, ref delayed)) throw new Win32Exception();
            }
        }
        var now = List().First(x => x.Name == s.Name).Start;
        return now == start
            ? new(s.Name, s.DisplayName, true, $"{ServiceStartNames.Label(s.Start)} → {ServiceStartNames.Label(start)}")
            : new(s.Name, s.DisplayName, false, $"Windows kept it at {ServiceStartNames.Label(now)}");
    }

    // ---------- Service control manager ----------

    private const uint ScManagerConnect = 1, ScManagerEnumerate = 4, ServiceQueryConfig = 1, ServiceChangeConfig = 2, NoChange = 0xFFFFFFFF;
    private const uint ConfigDescription = 1, ConfigDelayedAutoStart = 3, ConfigLaunchProtected = 12;

    private sealed class ServiceHandle() : SafeHandle(IntPtr.Zero, true)
    {
        public ServiceHandle(IntPtr h) : this() => SetHandle(h);
        public override bool IsInvalid => handle == IntPtr.Zero;
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    private static ServiceHandle Open(IntPtr h) => h != IntPtr.Zero ? new ServiceHandle(h) : throw new Win32Exception();

    private static List<(string Name, string Display, uint State, uint Type)> Enumerate(ServiceHandle scm)
    {
        const uint win32 = 0x30, all = 3;
        uint resume = 0;
        EnumServicesStatusExW(scm, 0, win32, all, IntPtr.Zero, 0, out var needed, out _, ref resume, null);
        var buffer = Marshal.AllocHGlobal((int)needed + 4096);
        try
        {
            resume = 0;
            if (!EnumServicesStatusExW(scm, 0, win32, all, buffer, needed + 4096, out _, out var count, ref resume, null)) throw new Win32Exception();
            var list = new List<(string, string, uint, uint)>((int)count);
            // ENUM_SERVICE_STATUS_PROCESS: two pointers, then SERVICE_STATUS_PROCESS (type, state, seven more DWORDs).
            var size = IntPtr.Size * 2 + 9 * 4 + (IntPtr.Size == 8 ? 4 : 0);
            for (var i = 0; i < count; i++)
            {
                var p = buffer + i * size;
                list.Add((Marshal.PtrToStringUni(Marshal.ReadIntPtr(p))!, Marshal.PtrToStringUni(Marshal.ReadIntPtr(p, IntPtr.Size))!,
                    (uint)Marshal.ReadInt32(p, IntPtr.Size * 2 + 4), (uint)Marshal.ReadInt32(p, IntPtr.Size * 2)));
            }
            return list;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueryConfig
    {
        public uint ServiceType, StartType, ErrorControl;
        public IntPtr BinaryPath, LoadOrderGroup;
        public uint TagId;
        public IntPtr Dependencies, StartName, DisplayName;
    }

    private static (ServiceInfo, List<string>)? Read(ServiceHandle scm, string name, string display, uint state)
    {
        var raw = OpenServiceW(scm, name, ServiceQueryConfig);
        if (raw == IntPtr.Zero) return null; // Windows doesn't let this user look at it
        using var h = new ServiceHandle(raw);
        const int max = 8192; // the documented maximum for both calls
        var buffer = Marshal.AllocHGlobal(max);
        try
        {
            if (!QueryServiceConfigW(h, buffer, max, out _)) return null;
            var c = Marshal.PtrToStructure<QueryConfig>(buffer);
            var path = Marshal.PtrToStringUni(c.BinaryPath) ?? "";
            var deps = new List<string>();
            for (var p = c.Dependencies; p != IntPtr.Zero && Marshal.PtrToStringUni(p) is { Length: > 0 } d; p += (d.Length + 1) * 2)
                if (d[0] != '+') deps.Add(d); // '+' marks a load-order group, not a service
            var startType = c.StartType;
            var delayed = startType == 2 && QueryServiceConfig2W(h, ConfigDelayedAutoStart, buffer, max, out _) && Marshal.ReadInt32(buffer) != 0;
            var protectedProcess = QueryServiceConfig2W(h, ConfigLaunchProtected, buffer, max, out _) && Marshal.ReadInt32(buffer) != 0;
            var description = QueryServiceConfig2W(h, ConfigDescription, buffer, max, out _) ? Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer)) ?? "" : "";
            var info = new ServiceInfo
            {
                Name = name, DisplayName = display, Description = description, BinaryPath = path, Running = state == 4,
                Start = startType switch { 0 or 1 or 2 => delayed ? ServiceStart.AutomaticDelayed : ServiceStart.Automatic, 3 => ServiceStart.Manual, _ => ServiceStart.Disabled },
                IsMicrosoft = ServiceCatalog.IsInWindowsFolder(path),
                Advice = protectedProcess ? ServiceCatalog.ProtectedProcess : new(ServiceSafety.Locked, ""),
            };
            return (info, deps);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenSCManagerW(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenServiceW(ServiceHandle scm, string name, uint access);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr h);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumServicesStatusExW(ServiceHandle scm, int level, uint type, uint state, IntPtr buffer, uint size, out uint needed, out uint returned, ref uint resume, string? group);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceConfigW(ServiceHandle h, IntPtr buffer, uint size, out uint needed);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceConfig2W(ServiceHandle h, uint level, IntPtr buffer, uint size, out uint needed);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfigW(ServiceHandle h, uint type, uint start, uint error, string? path, string? group, IntPtr tag, string? deps, string? account, string? password, string? display);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig2W(ServiceHandle h, uint level, ref int info);
}
