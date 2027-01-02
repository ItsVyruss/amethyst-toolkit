using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Amethyst.Core.Diagnostics;
using Amethyst.Core.Gpu;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Library;
using Amethyst.Core.Nvidia;
using Amethyst.Core.Power;
using Amethyst.Core.Startup;
using Amethyst.Core.SystemInfo;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Checkup;

public sealed record DisplayMode(string Name, int Width, int Height, int Hz, int MaxHz)
{
    /// <summary>Windows' own name for it, such as "\\.\DISPLAY1".</summary>
    public string Device { get; init; } = "";
}

/// <summary>The checks a playbook has no entry for: hardware, driver, network, Windows' own protections and your preferences.</summary>
public static class SystemChecks
{
    private static CheckItem Unread(string id, string title, CheckArea area, string why) => new() { Id = id, Title = title, Area = area, Status = CheckStatus.Unverifiable, Current = "Unknown", Detail = why };

    /// <summary>Runs one check. A failure to read is that check's result, never the scan's.</summary>
    private static CheckItem Read(string id, string title, CheckArea area, Func<CheckItem> check)
    {
        try { return check() with { Id = id, Title = title, Area = area }; }
        catch (Exception ex) { if (ex is not UnreadableException) Log.Warn($"Check {id}: {ex.Message}"); return Unread(id, title, area, ex.Message); }
    }

    private static CheckItem Of(CheckStatus status, string expected, string current, string detail = "", string why = "") =>
        new() { Id = "", Title = "", Status = status, Expected = expected, Current = current, Detail = status == CheckStatus.Applied ? "" : detail, Why = why, Source = "Amethyst" };

    // ---------- Hardware ----------

    private static readonly Guid Processor = new("54533251-82be-4824-96c1-47b60b740d00"), MaxState = new("bc5038f7-23e0-4960-96da-33abaf5935ec"), MinParked = new("0cc5b647-c1df-4637-891a-dec35c318583");

    public static List<CheckItem> HardwareChecks(ISystemReader pc)
    {
        var list = new List<CheckItem>
        {
            Read("hw.cpu-limit", "Processor allowed to run at full speed", CheckArea.Hardware, () =>
            {
                var v = pc.PowerValue(Processor, MaxState, battery: false) ?? throw new UnreadableException("The power plan has no processor limit to read");
                return Of(v == 100 ? CheckStatus.Applied : CheckStatus.Incorrect, "100%", v + "%", "The active power plan holds the processor back, which also switches its boost off.", "Below 100% most processors don't boost at all.") with
                    { Fix = FixKind.Page, FixTarget = "power", FixText = "Set the maximum processor state to 100% on the Power page." };
            }),
            Read("hw.power-plan", "Power plan fits the processor", CheckArea.Hardware, () =>
            {
                var plan = pc.ActivePlan ?? throw new UnreadableException("Windows doesn't say which power plan is active");
                var name = PowerService.BuiltIn.GetValueOrDefault(plan) ?? "a custom plan";
                var why = pc.Hardware.DualX3D ? "Games run on the 3D V-Cache cores only when Windows can park the others, which the Balanced plan allows."
                    : pc.Hardware.Hybrid == true ? "Windows sorts work between performance and efficiency cores best on the Balanced plan." : "Every core is alike, so any plan that lets the processor reach full speed is fine.";
                if (pc.Hardware is { DualX3D: false, Hybrid: not true }) return Of(CheckStatus.Applied, "Any plan", name, why: why) with { Passive = true };
                var parked = pc.PowerValue(Processor, MinParked, battery: false);
                var off = plan is var p && (p == PowerService.HighPerformance || p == PowerService.UltimatePerformance) || parked == 100;
                return Of(off ? CheckStatus.Conflicting : CheckStatus.Applied, "Balanced, or a plan that allows core parking", name, "This plan keeps every core awake, which works against this processor.", why) with
                    { Fix = FixKind.Page, FixTarget = "master", FixText = "Switch to Balanced. The Master Profile does this for you." };
            }),
        };
        try { list.AddRange(MemoryChecks(MemoryModules.Read())); }
        catch (Exception ex) { list.Add(Unread("hw.memory-speed", "Memory runs at its rated speed", CheckArea.Hardware, ex.Message)); }
        try
        {
            foreach (var d in StorageDevices.List().Where(d => d.Bus != "USB"))
                list.Add(Of(d.Health switch { DiskHealth.Good => CheckStatus.Applied, DiskHealth.Unknown => CheckStatus.Unverifiable, _ => CheckStatus.Incorrect }, "Healthy", d.HealthDetail, d.Health == DiskHealth.Unknown ? "The drive doesn't report its health to this account." : "The drive reports a problem. Back up what is on it.",
                    "A failing drive is slow before it stops working.") with { Id = "hw.disk-" + d.Number, Title = "Health of " + d.Model, Area = CheckArea.Hardware, Fix = d.Health is DiskHealth.Good or DiskHealth.Unknown ? FixKind.None : FixKind.Page, FixTarget = "diskhealth", Passive = true });
        }
        catch (Exception ex) { list.Add(Unread("hw.disks", "Health of the drives", CheckArea.Hardware, ex.Message)); }
        return list;
    }

    /// <summary>
    /// Whether an XMP or EXPO profile is on. The firmware tells Windows the current speed and the standard one; it doesn't
    /// say which profiles exist, so the kit's rated speed can only come from a part number that states it.
    /// </summary>
    internal static List<CheckItem> MemoryChecks((List<MemoryModule> Modules, int Slots) memory)
    {
        var m = memory.Modules;
        if (m.Count == 0) return [Unread("hw.memory-speed", "Memory runs at its rated speed", CheckArea.Hardware, "The firmware lists no memory modules")];
        var now = m.Select(x => x.SpeedMts).Where(s => s != null).DefaultIfEmpty(null).Min();
        var standard = m.Select(x => x.StandardMts).Where(s => s != null).DefaultIfEmpty(null).Max();
        var rated = m.Select(x => RatedSpeed(x.Part, x.Type)).Where(s => s != null).DefaultIfEmpty(null).Min();
        const string why = "Memory starts at a standard speed. The speed it was sold at needs a profile (XMP, EXPO or DOCP) chosen in the BIOS.";
        CheckItem speed;
        if (now == null) speed = Of(CheckStatus.Unverifiable, "The kit's rated speed", "Unknown", "The firmware doesn't report the current memory speed.", why);
        else if (rated is { } r && now < r * 0.97) speed = Of(CheckStatus.NotApplied, $"{r} MT/s", $"{now} MT/s", "The part number says the kit is faster than it runs now, so its profile is probably off.", why) with
            { Fix = FixKind.Manual, FixText = "Turn on XMP, EXPO or DOCP in the BIOS yourself. Amethyst never changes memory speed or voltage on its own: it is overclocking, and an unstable profile can stop the PC from starting." };
        else if (rated != null || (standard is { } s && now > s)) speed = Of(CheckStatus.Applied, rated != null ? $"{rated} MT/s" : $"Above the standard {standard} MT/s", $"{now} MT/s", why: why);
        else speed = Of(CheckStatus.Unverifiable, "The kit's rated speed", $"{now} MT/s", $"It runs at its standard speed. The part number ({m[0].Part}) doesn't say whether it can do more, so check the label.", why);
        var list = new List<CheckItem> { speed with { Id = "hw.memory-speed", Title = "Memory runs at its rated speed", Area = CheckArea.Hardware } };
        if (m.Count == 1 && memory.Slots > 1)
            list.Add(Of(CheckStatus.NotApplied, "Two modules", $"One module in {memory.Slots} slots", "One module leaves half of the memory's bandwidth unused.", "Two modules work side by side, which helps games and integrated graphics.") with
                { Id = "hw.memory-channels", Title = "Memory uses two channels", Area = CheckArea.Hardware, UserChoice = true, Fix = FixKind.Manual, FixText = "Only another module changes this." });
        return list;
    }

    /// <summary>The rated speed, from part numbers whose maker writes it in: "F5-6000J3038F16G", "KF560C36BBE2-16", "CMK32GX5M2B6000C30", "CP2K16G56C46U5". Null for any other.</summary>
    internal static int? RatedSpeed(string part, string type)
    {
        part = part.Trim().ToUpperInvariant();
        var ddr5 = type.Contains('5');
        int? n = null;
        if (Regex.Match(part, @"^F[45]-(\d{4,5})") is { Success: true } a) n = int.Parse(a.Groups[1].Value);
        else if (Regex.Match(part, @"^KF([45])(\d\d)[CS]") is { Success: true } k) n = int.Parse(k.Groups[2].Value) * 100;
        else if (Regex.Match(part, @"^CM[A-Z]+\d+GX[45]M\d[A-Z](\d{4})[CZ]") is { Success: true } c) n = int.Parse(c.Groups[1].Value);
        else if (Regex.Match(part, @"^UD[45]-(\d{4})") is { Success: true } u) n = int.Parse(u.Groups[1].Value);
        // Rounded names: 36 stands for 3600, 32 for 3200, 26 for 2666.
        if (n is 2600) n = 2666; else if (n is 2900) n = 2933;
        return n is { } v && (ddr5 ? v is >= 4800 and <= 10000 : v is >= 2133 and <= 5600) ? v : null;
    }

    // ---------- Graphics ----------

    public static List<CheckItem> GpuChecks(ISystemReader pc)
    {
        var list = new List<CheckItem>();
        if (pc.Hardware.Gpus.Count == 0) list.Add(Unread("gpu.driver", "Graphics driver", CheckArea.Gpu, "Windows lists no graphics card with a driver"));
        foreach (var (g, i) in pc.Hardware.Gpus.Select((g, i) => (g, i)))
            list.Add(Of(g.Name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase) ? CheckStatus.NotApplied : CheckStatus.Applied, "The card maker's own driver", $"{g.Name}, driver {g.DisplayVersion}{(g.DriverDate is { Length: > 0 } d ? " from " + d : "")}",
                "Windows is using its basic driver, which has no acceleration.", "Games and video need the maker's driver. Amethyst doesn't check online whether a newer one exists unless you ask it to.") with
                { Id = "gpu.driver-" + i, Title = $"Driver for {g.Name}", Area = CheckArea.Gpu, Fix = FixKind.Page, FixTarget = "gpudebloat", FixText = "Install a driver." });
        try
        {
            foreach (var d in Displays())
                list.Add(Of(d.Hz + 1 >= d.MaxHz ? CheckStatus.Applied : CheckStatus.NotApplied, $"{d.MaxHz} Hz", $"{d.Hz} Hz at {d.Width}×{d.Height}", $"The screen can show {d.MaxHz} Hz at this resolution.", "Windows often starts new screens at 60 Hz. A higher rate looks smoother and shows input sooner.") with
                    { Id = "gpu.refresh-" + d.Name, Title = "Refresh rate of " + d.Name, Area = CheckArea.Gpu, Fix = FixKind.Manual, FixText = "Settings > System > Display > Advanced display. If you lowered it on purpose, to save power or for a capture, leave it." });
        }
        catch (Exception ex) { list.Add(Unread("gpu.refresh", "Refresh rate", CheckArea.Gpu, ex.Message)); }
        if (pc.Hardware.Has(GpuVendor.Nvidia)) list.AddRange(NvidiaChecks());
        return list;
    }

    /// <summary>
    /// Driver profiles you applied with Amethyst, read back from the driver. That a backup exists only says one was applied;
    /// a driver update or another program can have changed it since.
    /// </summary>
    private static List<CheckItem> NvidiaChecks()
    {
        try
        {
            var applied = NvidiaApplier.ListBackups().Where(b => !b.RolledBack).ToList();
            var none = new CheckItem
            {
                Id = "gpu.nvidia", Title = "NVIDIA game profiles", Area = CheckArea.Gpu, Status = CheckStatus.NotApplied, UserChoice = true, Expected = "Your choice", Current = "None applied with Amethyst",
                Detail = "Profiles are per game and some of their settings are a matter of taste.", Fix = FixKind.Page, FixTarget = "nvidia", FixText = "Pick the ones for games you play.", Source = "Amethyst",
            };
            if (applied.Count == 0) return [none];
            if (!NvidiaDriver.IsAvailable(out var reason)) return [Unread("gpu.nvidia", "NVIDIA game profiles", CheckArea.Gpu, reason)];
            var library = NvidiaLibrary.Bundled().Concat(NvidiaLibrary.Imported()).ToList();
            var list = new List<CheckItem>();
            foreach (var name in applied.SelectMany(b => b.Profiles).Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var wanted = library.Select(l => { try { return NipFile.Load(l.Path).FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); } catch (Exception ex) { Log.Warn(ex.Message); return null; } }).FirstOrDefault(p => p != null);
                list.Add(Read("gpu.nvidia-" + name, $"NVIDIA profile: {name}", CheckArea.Gpu, () =>
                {
                    if (wanted == null) throw new UnreadableException("The profile file it was applied from isn't in the library any more");
                    var now = NvidiaApplier.ReadFromDriver([name]).FirstOrDefault()?.Settings.ToDictionary(s => s.Id) ?? [];
                    var same = wanted.Settings.Count(s => now.TryGetValue(s.Id, out var n) && NvidiaApplier.Build(n).AsSpan().SequenceEqual(NvidiaApplier.Build(s)));
                    return Of(same == wanted.Settings.Count ? CheckStatus.Applied : same == 0 ? CheckStatus.NotApplied : CheckStatus.Incorrect, $"{wanted.Settings.Count} settings", $"{same} of {wanted.Settings.Count} in the driver", "A driver update or another program changed it after Amethyst applied it.") with
                        { Fix = FixKind.Page, FixTarget = "nvidia", FixText = "Apply the profile again." };
                }));
            }
            return list;
        }
        catch (Exception ex) { return [Unread("gpu.nvidia", "NVIDIA game profiles", CheckArea.Gpu, ex.Message)]; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency, dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevicesW(string? device, int index, ref DisplayDevice d, int flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsW(string device, int mode, ref DevMode m);

    /// <summary>Screens in use, with the highest rate the driver offers at the current resolution.</summary>
    public static List<DisplayMode> Displays()
    {
        var list = new List<DisplayMode>();
        var d = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
        for (var i = 0; EnumDisplayDevicesW(null, i, ref d, 0); i++)
        {
            if ((d.StateFlags & 1) == 0) continue; // not part of the desktop
            var m = new DevMode { dmSize = (short)Marshal.SizeOf<DevMode>() };
            if (!EnumDisplaySettingsW(d.DeviceName, -1, ref m) || m.dmDisplayFrequency <= 1) continue;
            var (w, h, hz) = (m.dmPelsWidth, m.dmPelsHeight, m.dmDisplayFrequency);
            var max = hz;
            for (var n = 0; EnumDisplaySettingsW(d.DeviceName, n, ref m); n++)
                if (m.dmPelsWidth == w && m.dmPelsHeight == h) max = Math.Max(max, m.dmDisplayFrequency);
            list.Add(new($"screen {list.Count + 1}", w, h, hz, max) { Device = d.DeviceName });
        }
        return list;
    }

    // ---------- Network ----------

    public static List<CheckItem> NetworkChecks(ISystemReader pc)
    {
        CheckItem Tcp(string id, string title, Func<string?> read, string want, string why) => Read(id, title, CheckArea.Network, () =>
        {
            var now = read();
            if (string.IsNullOrEmpty(now)) throw new UnreadableException("Windows didn't report this setting");
            return Of(now.Equals(want, StringComparison.OrdinalIgnoreCase) ? CheckStatus.Applied : CheckStatus.Incorrect, want, now, "It isn't at Windows' default. Old \"network booster\" tools often change it.", why) with
                { Fix = FixKind.Page, FixTarget = "nettcp", FixText = "Put back Windows' default on the TCP/IP page.", Passive = true };
        });
        var list = new List<CheckItem>
        {
            Tcp("net.autotuning", "TCP receive window grows as needed", () => pc.Network.Tcp.AutoTuning, "Normal", "Fast connections need a large receive window. Limiting it caps download speed."),
            Tcp("net.rss", "Receive side scaling", () => pc.Network.Tcp.Rss, "Enabled", "Spreads network work over several cores."),
        };
        list.Add(Read("net.dns", "DNS servers", CheckArea.Network, () =>
        {
            var servers = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0)
                .SelectMany(n => n.GetIPProperties().DnsAddresses).Count();
            return Of(servers > 0 ? CheckStatus.Applied : CheckStatus.NotApplied, "At least one", servers == 1 ? "1 server set" : servers + " servers set", "The connection in use has no DNS server.", "Which resolver is fastest depends on where you are. Compare them on the DNS page.") with { UserChoice = true, Fix = FixKind.Page, FixTarget = "netdns" };
        }));
        return list;
    }

    // ---------- Security ----------

    [DllImport("wscapi.dll")] private static extern int WscGetSecurityProviderHealth(int providers, out int health);

    public static List<CheckItem> SecurityChecks(ISystemReader pc)
    {
        const string turnOn = "Turn it on in Windows Security. Amethyst doesn't switch Windows' protections on or off.";
        CheckItem Center(string id, string title, int provider, string why) => Read(id, title, CheckArea.Security, () =>
        {
            var error = WscGetSecurityProviderHealth(provider, out var health);
            if (error != 0) throw new UnreadableException("Windows Security didn't answer");
            return Of(health == 0 ? CheckStatus.Applied : health == 3 ? CheckStatus.NotApplied : health == 1 ? CheckStatus.Unverifiable : CheckStatus.Incorrect, "On", health switch { 0 => "On", 1 => "Not monitored", 2 => "Needs attention", _ => "Off or snoozed" }, "Windows Security reports a problem with it.", why) with
                { Fix = FixKind.Manual, FixText = turnOn };
        });
        CheckItem Value(string id, string title, string key, string name, Func<string?, bool> good, string on, string off, string why) => Read(id, title, CheckArea.Security, () =>
        {
            var v = pc.Value(key, name);
            var ok = good(v.Existed ? v.Data : null);
            return Of(ok ? CheckStatus.Applied : CheckStatus.NotApplied, on, ok ? on : off, "This protection is off.", why) with { Fix = FixKind.Manual, FixText = turnOn };
        });
        return
        [
            Center("sec.antivirus", "Virus protection", 4, "Microsoft Defender or another registered antivirus."),
            Center("sec.firewall", "Firewall", 1, "Blocks connections from outside that nothing here asked for."),
            Value("sec.uac", "User Account Control", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA", v => v is null or "1", "On", "Off", "Asks before a program gets administrator rights."),
            Value("sec.smartscreen", "SmartScreen for downloads", @"HKLM\SOFTWARE\Policies\Microsoft\Windows\System", "EnableSmartScreen", v => v is null or "1", "Not switched off", "Switched off by a policy", "Warns about unknown programs from the internet."),
            Read("sec.updates", "Windows Update can run", CheckArea.Security, () =>
            {
                var v = pc.Value(@"HKLM\SYSTEM\CurrentControlSet\Services\wuauserv", "Start");
                if (!v.Existed) throw new UnreadableException("The Windows Update service isn't listed");
                return Of(v.Data == "4" ? CheckStatus.NotApplied : CheckStatus.Applied, "Not disabled", v.Data == "4" ? "Disabled" : "Not disabled", "Windows can't install security updates.", "Security updates close holes that are already being used.") with { Fix = FixKind.Page, FixTarget = "services" };
            }),
            Read("sec.secure-boot", "Secure Boot", CheckArea.Security, () =>
            {
                var on = Hardware.SecureBoot ?? throw new UnreadableException("The firmware doesn't report Secure Boot");
                return Of(on ? CheckStatus.Applied : CheckStatus.NotApplied, "On", on ? "On" : "Off", "The PC would start unsigned software.", "Stops malware that loads before Windows. Several anti-cheat systems need it.") with
                    { Fix = FixKind.Manual, FixText = "Turn it on in the BIOS yourself, after checking that CSM is off." };
            }),
            Read("sec.memory-integrity", "Memory integrity", CheckArea.Security, () =>
            {
                var v = pc.Value(@"HKLM\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled");
                return Of(v.Data == "1" ? CheckStatus.Applied : CheckStatus.NotApplied, "Your choice", v.Data == "1" ? "On" : "Off", "Drivers aren't checked in a protected area.", "Protects the core of Windows from bad drivers. It costs a few percent in some games. Amethyst shows it and never suggests turning it off.") with { UserChoice = true, Fix = FixKind.Manual, FixText = turnOn };
            }),
        ];
    }

    // ---------- Windows ----------

    public static List<CheckItem> WindowsChecks() =>
    [
        Read("win.restart", "No restart waiting", CheckArea.Performance, () =>
        {
            var why = PendingRestart.Reasons();
            return Of(why.Count == 0 ? CheckStatus.Applied : CheckStatus.NotApplied, "None pending", why.Count == 0 ? "None pending" : "Waiting " + string.Join(" and ", why), "Some settings only take effect after a restart, so others here may still change.") with { Passive = true, Fix = FixKind.Manual, FixText = "Restart the PC when it suits you." };
        }),
        Read("win.startup", "Programs that start with Windows", CheckArea.Qol, () =>
        {
            var on = StartupManager.List().Where(e => e.Enabled).Select(e => e.Name).Distinct().Order().ToList();
            return Of(CheckStatus.Applied, "Your choice", on.Count == 0 ? "None" : $"{on.Count}: {string.Join(", ", on.Take(8))}{(on.Count > 8 ? "…" : "")}", why: "Each one takes memory and slows signing in. Only you know which you need.") with { UserChoice = true, Fix = FixKind.Page, FixTarget = "startup" };
        }),
    ];

    /// <summary>Amethyst's own switches that the playbook doesn't already cover. The ones it has no recommendation for are shown as your choice.</summary>
    public static List<CheckItem> TweakChecks(TweakEngine engine, DefinitionCatalog catalog, IReadOnlySet<string> covered)
    {
        var list = new List<CheckItem>();
        foreach (var t in catalog.Categories.Where(c => c.App == null).SelectMany(c => c.Tweaks).Where(t => t.Kind == TweakKind.Toggle && !t.Retired && t.Recommended != false))
        {
            var places = t.AllRegistryChanges().Select(r => PlaybookVerifier.PlaceOf(r.Path, r.Name)).ToList();
            if (places.Count > 0 && places.All(covered.Contains)) continue;
            var s = engine.Evaluate(t);
            var status = s.Status switch { TweakStatus.Applied => CheckStatus.Applied, TweakStatus.NotApplied => CheckStatus.NotApplied, TweakStatus.Partial => CheckStatus.Incorrect, TweakStatus.Unavailable => CheckStatus.Unsupported, _ => CheckStatus.Unverifiable };
            list.Add(new()
            {
                Id = "tweak:" + t.Id, Title = t.Name, Area = AreaOf(t), Status = status, Expected = t.Recommended == null ? "Your choice" : "On",
                Current = status switch { CheckStatus.Applied => "On", CheckStatus.NotApplied => "Off", CheckStatus.Incorrect => "Partly on", CheckStatus.Unsupported => "Not on this PC", _ => "Unknown" },
                Detail = status switch { CheckStatus.NotApplied => t.Recommended == null ? "" : "It isn't set.", CheckStatus.Incorrect => "Only some of its settings are in place.", _ => s.Reason ?? "" },
                Why = t.Effect.Length > 0 ? t.Effect : t.Description, Drawback = t.Impact, Restart = CheckText.Restart(t.Restart.ToString()), UserChoice = t.Recommended == null, Fix = FixKind.Tweak, FixTarget = t.Id, FixText = "Amethyst can set this now. The current value is saved first.", Source = "Amethyst",
            });
        }
        return list;
    }

    private static CheckArea AreaOf(Tweak t)
    {
        var path = (t.Placement ??= Categorizer.Place(t)).Path;
        return t.Id == "network.llmnr" ? CheckArea.Security : Taxonomy.Root(path) switch { "privacy" => CheckArea.Privacy, "network" => CheckArea.Network, "system" or "gaming" => CheckArea.Qol, _ => CheckArea.Performance };
    }
}
