using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Network;

public sealed record ProfileInfo(NetProfile Id, string Name, string Summary, string Details);

public sealed class PlanResult
{
    public List<NetChange> Changes { get; } = [];
    /// <summary>What the profile wanted but this PC can't do, with the reason. Shown so nothing is silently dropped.</summary>
    public List<string> Skipped { get; } = [];
    /// <summary>Settings already at the profile's value.</summary>
    public int AlreadySet { get; set; }
}

/// <summary>One saved value in the Custom profile.</summary>
public sealed class CustomValue
{
    public NetTarget Target { get; set; } = new(NetSettingKind.TcpGlobal, "");
    public string AdapterDescription { get; set; } = "";
    public string Title { get; set; } = "";
    public string Value { get; set; } = "";
}

public sealed class CustomProfile
{
    public DateTime Saved { get; set; }
    public List<CustomValue> Values { get; set; } = [];
}

/// <summary>
/// The built-in profiles. Each is a set of intents resolved against what this PC's adapters and Windows version actually
/// support, so a profile never writes a value the driver doesn't offer. No profile disables offloads or interrupt
/// moderation, forces a link speed, disables IPv6 or changes DNS.
/// </summary>
public static class NetworkProfiles
{
    public static readonly ProfileInfo[] All =
    [
        new(NetProfile.Balanced, "Balanced",
            "Windows and driver defaults for the settings Amethyst knows.",
            "Returns known adapter settings to the driver's defaults, keeps auto-tuning at Normal, RSS and RSC on, CUBIC congestion control and automatic link negotiation. A good way back from other tools' tweaks."),
        new(NetProfile.LowLatency, "Low Latency",
            "Removes power-saving features that add delay or latency spikes.",
            "Turns off Energy-Efficient Ethernet and vendor power saving, USB selective suspend and Wi-Fi MIMO power save; sets the plan's Wi-Fi power saving to Maximum Performance when plugged in; lowers Wi-Fi roaming aggressiveness; prevents Windows from powering the adapter off where Windows allows that to be set. Keeps offloads and interrupt moderation on."),
        new(NetProfile.MaxThroughput, "Maximum Throughput",
            "Settings that help sustained downloads and uploads at high speeds.",
            "Turns on RSS (with the most queues), RSC, LSO, checksum offload and interrupt moderation; raises receive and transmit buffers to the driver's maximum; auto-tuning Normal; Wi-Fi MIMO power save off and Maximum Performance when plugged in."),
        new(NetProfile.MaxStability, "Maximum Stability",
            "Avoids features known to cause link drops and dropped packets.",
            "Automatic link negotiation and default flow control; Energy-Efficient Ethernet, green/power-saving modes, Intel ULP and USB selective suspend off; receive buffers raised; Wi-Fi MIMO power save off and Maximum Performance when plugged in; Windows prevented from powering the adapter off where it can be set."),
        new(NetProfile.Custom, "Custom",
            "Your own saved values, re-applied where this PC still supports them.",
            "Save the current settings as your Custom profile (for example after tuning them on the other pages), then apply it again later, such as after a driver update resets the adapter."),
    ];

    public static ProfileInfo Info(NetProfile p) => All.First(x => x.Id == p);

    public static PlanResult Plan(NetProfile profile, NetworkSnapshot s, CustomProfile? custom = null)
    {
        if (profile == NetProfile.Custom) return PlanCustom(s, custom);
        var plan = new PlanResult();
        var name = Info(profile).Name;

        foreach (var a in s.Adapters.Where(a => a.Kind is ConnectionKind.Ethernet or ConnectionKind.WiFi))
        {
            foreach (var p in a.Properties)
            {
                var info = NetKnowledge.ForProperty(p);
                if (info == null || !NetKnowledge.Applies(info, a.Kind)) continue;
                var intent = info.Intent(profile);
                if (intent == null) continue;
                var value = NetKnowledge.Resolve(intent, p);
                if (value == null)
                {
                    plan.Skipped.Add($"{a.Name}: {p.DisplayName}: the driver doesn't offer the value {name} uses.");
                    continue;
                }
                Add(plan, s, new NetTarget(NetSettingKind.AdapterProperty, p.Keyword, a.Guid), value, name);
            }

            var pmIntent = NetKnowledge.PowerOff.Intent(profile);
            if (pmIntent != null && a.PowerOff is "Enabled" or "Disabled")
            {
                if (s.CanSetPowerOff) Add(plan, s, new NetTarget(NetSettingKind.PowerOff, "powerOff", a.Guid), pmIntent, name);
                else if (a.PowerOff != pmIntent)
                    plan.Skipped.Add($"{a.Name}: \"Allow the computer to turn off this device\" can't be changed through Windows' network cmdlets on this version. Change it in Device Manager > {a.Description} > Power Management.");
            }
        }

        AddGlobal(plan, s, profile, NetKnowledge.AutoTuning, new NetTarget(NetSettingKind.TcpGlobal, "autotuning"), name);
        AddGlobal(plan, s, profile, NetKnowledge.Congestion, new NetTarget(NetSettingKind.TcpGlobal, "congestion"), name);
        AddGlobal(plan, s, profile, NetKnowledge.GlobalRss, new NetTarget(NetSettingKind.OffloadGlobal, "rss"), name);
        AddGlobal(plan, s, profile, NetKnowledge.GlobalRsc, new NetTarget(NetSettingKind.OffloadGlobal, "rsc"), name);
        if (s.HasWifi) AddGlobal(plan, s, profile, NetKnowledge.WifiPower, new NetTarget(NetSettingKind.WifiPowerSaving, "ac"), name);
        return plan;
    }

    private static void AddGlobal(PlanResult plan, NetworkSnapshot s, NetProfile profile, SettingInfo info, NetTarget t, string name)
    {
        var intent = info.Intent(profile);
        if (intent == null) return;
        if (NetValues.Read(s, t) == null)
        {
            plan.Skipped.Add($"{info.Title}: not available on this PC.");
            return;
        }
        Add(plan, s, t, intent, name);
    }

    private static void Add(PlanResult plan, NetworkSnapshot s, NetTarget t, string value, string profileName)
    {
        var current = NetValues.Read(s, t);
        if (string.Equals(current, value, StringComparison.OrdinalIgnoreCase)) { plan.AlreadySet++; return; }
        var change = NetValues.Change(s, t, value, profileName);
        if (NetValues.Validate(change, s) is { } reason) { plan.Skipped.Add($"{change.AdapterName}{(change.AdapterName.Length > 0 ? ": " : "")}{change.Title}: {reason}"); return; }
        plan.Changes.Add(change);
    }

    // ---------- Custom ----------

    private static string CustomFile => Path.Combine(AppPaths.Sub("network"), "custom-profile.json");

    public static CustomProfile? LoadCustom() => Json.Load<CustomProfile>(CustomFile);

    public static void SaveCustom(CustomProfile profile) => Json.Save(CustomFile, profile);

    /// <summary>
    /// Reads a Custom profile from a file. Only the kinds of setting a Custom profile can hold are accepted, and
    /// nothing is applied: preview then checks every value against this PC's adapters and drivers.
    /// </summary>
    public static CustomProfile ImportCustom(string path)
    {
        if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("The file is too large to be a network profile.");
        CustomProfile? p;
        try { p = System.Text.Json.JsonSerializer.Deserialize<CustomProfile>(File.ReadAllText(path), Json.Options); }
        catch (System.Text.Json.JsonException) { throw new InvalidDataException("The file isn't an Amethyst network profile."); }
        if (p?.Values is not { Count: > 0 }) throw new InvalidDataException("The file isn't an Amethyst network profile, or it is empty.");
        foreach (var v in p.Values)
            if (v?.Target?.Key == null || v.Value == null || v.Title == null || v.AdapterDescription == null
                || v.Target.Kind is not (NetSettingKind.AdapterProperty or NetSettingKind.PowerOff or NetSettingKind.TcpGlobal or NetSettingKind.OffloadGlobal or NetSettingKind.WifiPowerSaving)
                || v.Target.IsPerAdapter != (v.Target.Kind is NetSettingKind.AdapterProperty or NetSettingKind.PowerOff))
                throw new InvalidDataException("The file holds a setting a network profile can't contain, so it was not imported.");
        return p;
    }

    /// <summary>
    /// Captures the current value of every setting Amethyst knows (adapter properties it has an explanation for and the
    /// TCP/IP and power-plan settings) as the Custom profile. DNS, IPv6 and network profile are left out: they belong to
    /// a particular network, not a tuning.
    /// </summary>
    public static CustomProfile Capture(NetworkSnapshot s)
    {
        var profile = new CustomProfile { Saved = DateTime.Now };
        void Add(NetTarget t, string desc)
        {
            if (NetValues.Read(s, t) is { } v)
                profile.Values.Add(new CustomValue { Target = t, AdapterDescription = desc, Title = NetValues.Title(s, t), Value = v });
        }
        foreach (var a in s.Adapters.Where(a => a.Kind is ConnectionKind.Ethernet or ConnectionKind.WiFi))
        {
            foreach (var p in a.Properties)
                if (NetKnowledge.ForProperty(p) is { } info && NetKnowledge.Applies(info, a.Kind) && info.Evidence != Evidence.NoPerformanceEffect && p.Value != null)
                    Add(new NetTarget(NetSettingKind.AdapterProperty, p.Keyword, a.Guid), a.Description);
            if (s.CanSetPowerOff) Add(new NetTarget(NetSettingKind.PowerOff, "powerOff", a.Guid), a.Description);
        }
        Add(new NetTarget(NetSettingKind.TcpGlobal, "autotuning"), "");
        Add(new NetTarget(NetSettingKind.TcpGlobal, "ecn"), "");
        Add(new NetTarget(NetSettingKind.TcpGlobal, "congestion"), "");
        Add(new NetTarget(NetSettingKind.OffloadGlobal, "rss"), "");
        Add(new NetTarget(NetSettingKind.OffloadGlobal, "rsc"), "");
        if (s.HasWifi)
        {
            Add(new NetTarget(NetSettingKind.WifiPowerSaving, "ac"), "");
            Add(new NetTarget(NetSettingKind.WifiPowerSaving, "dc"), "");
        }
        return profile;
    }

    private static PlanResult PlanCustom(NetworkSnapshot s, CustomProfile? custom)
    {
        var plan = new PlanResult();
        if (custom == null || custom.Values.Count == 0)
        {
            plan.Skipped.Add("No Custom profile has been saved yet.");
            return plan;
        }
        foreach (var v in custom.Values)
        {
            var t = v.Target;
            if (t.AdapterGuid != null)
            {
                // The GUID changes when a driver is reinstalled; fall back to the same adapter model.
                var a = s.Find(t.AdapterGuid, v.AdapterDescription);
                if (a == null) { plan.Skipped.Add($"{v.Title}: the adapter it was saved for ({v.AdapterDescription}) is not present."); continue; }
                t = t with { AdapterGuid = a.Guid };
            }
            if (NetValues.Read(s, t) == null) { plan.Skipped.Add($"{v.Title}: not supported on this PC any more."); continue; }
            Add(plan, s, t, v.Value, "Custom");
        }
        return plan;
    }
}
