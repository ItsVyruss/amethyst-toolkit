using System.Globalization;

namespace Amethyst.Core.Network;

public enum NetSettingKind { AdapterProperty, TcpGlobal, OffloadGlobal, Dns, ConnectionProfile, Ipv6Binding, WifiPowerSaving, PowerOff }

/// <summary>
/// Identifies one setting: an adapter property (by keyword), a TCP/offload global, DNS, network profile, IPv6 binding,
/// the power plan's Wi-Fi power saving (key "ac" or "dc") or Device Manager's power checkbox.
/// </summary>
public sealed record NetTarget(NetSettingKind Kind, string Key, string? AdapterGuid = null)
{
    public bool IsPerAdapter => AdapterGuid != null;

    public override string ToString() => $"{Kind}:{Key}{(AdapterGuid == null ? "" : "@" + AdapterGuid)}";
}

/// <summary>A planned change from one value to another. The worker re-reads the real current value before applying.</summary>
public sealed class NetChange
{
    public NetTarget Target { get; set; } = new(NetSettingKind.TcpGlobal, "");
    public string Title { get; set; } = "";
    public string AdapterName { get; set; } = "";
    public string AdapterDescription { get; set; } = "";
    public string? From { get; set; }
    public string FromDisplay { get; set; } = "";
    public string To { get; set; } = "";
    public string ToDisplay { get; set; } = "";
    /// <summary>Why the change is planned (profile reason, rollback of run X).</summary>
    public string? Note { get; set; }
    /// <summary>For rollbacks: the run and entry this change undoes.</summary>
    public string? RevertsRunId { get; set; }
    public string? RevertsEntryId { get; set; }

    /// <summary>Adapter property changes restart the adapter: a few seconds without a connection.</summary>
    public bool Disruptive => Target.Kind is NetSettingKind.AdapterProperty or NetSettingKind.Ipv6Binding or NetSettingKind.Dns or NetSettingKind.PowerOff;

    public string Summary => $"{(AdapterName.Length > 0 ? AdapterName + ": " : "")}{Title}: {FromDisplay} → {ToDisplay}";
}

/// <summary>Reading, labelling and checking setting values against a snapshot. Pure functions, used by the UI, the planner and the worker.</summary>
public static class NetValues
{
    public static readonly string[] AutoTuningLevels = ["Normal", "Restricted", "HighlyRestricted", "Disabled"];
    public static readonly string[] EcnValues = ["Enabled", "Disabled"];
    public static readonly string[] CongestionProviders = ["CUBIC", "NewReno", "CTCP", "DCTCP", "BBR2"];
    public static readonly string[] OnOff = ["Enabled", "Disabled"];
    public static readonly string[] Categories = ["Private", "Public"];

    /// <summary>
    /// Windows' defaults for the system-wide TCP settings. The TCP/IP page offers only these: other values don't help
    /// normal connections, so the page is for putting back what another tool changed.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> TcpDefaults = new Dictionary<string, string>
    {
        ["autotuning"] = "Normal", ["ecn"] = "Disabled", ["congestion"] = "CUBIC", ["rss"] = "Enabled", ["rsc"] = "Enabled",
    };

    /// <summary>What the TCP/IP page offers for a system-wide setting: the value it has now and Windows' default.</summary>
    public static List<(string Value, string Label)> TcpChoices(string key, string? current)
    {
        var fallback = TcpDefaults[key];
        static string Label(string v) => v == "HighlyRestricted" ? "Highly restricted" : v;
        return current == null || string.Equals(current, fallback, StringComparison.OrdinalIgnoreCase)
            ? [(fallback, $"{Label(fallback)} (default)")]
            : [(current, $"{Label(current)} (now)"), (fallback, $"{Label(fallback)} (default)")];
    }

    /// <summary>Power Saving Mode indexes in the power plan's Wireless Adapter Settings.</summary>
    public static readonly string[] WifiPowerLabels = ["Maximum Performance", "Low Power Saving", "Medium Power Saving", "Maximum Power Saving"];

    /// <summary>The current value of a setting, or null when this PC doesn't have it (adapter missing, property unsupported).</summary>
    public static string? Read(NetworkSnapshot s, NetTarget t, string? adapterDescription = null)
    {
        var a = t.AdapterGuid == null ? null : s.Find(t.AdapterGuid, adapterDescription);
        if (t.AdapterGuid != null && a == null) return null;
        return t.Kind switch
        {
            NetSettingKind.AdapterProperty => a!.Property(t.Key)?.Value,
            NetSettingKind.TcpGlobal => t.Key switch
            {
                "autotuning" => s.Tcp.AutoTuning,
                "ecn" => s.Tcp.Ecn,
                "congestion" => s.Tcp.CongestionProvider,
                _ => null,
            },
            NetSettingKind.OffloadGlobal => t.Key switch { "rss" => s.Tcp.Rss, "rsc" => s.Tcp.Rsc, _ => null },
            NetSettingKind.Dns => a!.Dns.Format(),
            NetSettingKind.ConnectionProfile => a!.NetworkCategory,
            NetSettingKind.Ipv6Binding => a!.Ipv6Enabled is { } on ? (on ? "Enabled" : "Disabled") : null,
            NetSettingKind.WifiPowerSaving => (t.Key == "ac" ? s.WifiPowerAc : s.WifiPowerDc)?.ToString(CultureInfo.InvariantCulture),
            NetSettingKind.PowerOff => a!.PowerOff is "Enabled" or "Disabled" ? a.PowerOff : null,
            _ => null,
        };
    }

    /// <summary>A readable label for a value.</summary>
    public static string Display(NetworkSnapshot s, NetTarget t, string? value, string? adapterDescription = null)
    {
        if (value == null) return "(not available)";
        switch (t.Kind)
        {
            case NetSettingKind.AdapterProperty:
                var p = (t.AdapterGuid == null ? null : s.Find(t.AdapterGuid, adapterDescription))?.Property(t.Key);
                return p?.DisplayFor(value) ?? value;
            case NetSettingKind.Dns:
                try { return DnsConfig.Parse(value).Describe(); } catch (FormatException) { return value; }
            case NetSettingKind.WifiPowerSaving:
                return int.TryParse(value, out var i) && i >= 0 && i < WifiPowerLabels.Length ? WifiPowerLabels[i] : value;
            case NetSettingKind.TcpGlobal when t.Key == "autotuning" && value == "HighlyRestricted":
                return "Highly restricted";
            default:
                return value;
        }
    }

    /// <summary>The title shown for a setting.</summary>
    public static string Title(NetworkSnapshot s, NetTarget t, string? adapterDescription = null) => t.Kind switch
    {
        NetSettingKind.AdapterProperty => (t.AdapterGuid == null ? null : s.Find(t.AdapterGuid, adapterDescription))?.Property(t.Key)?.DisplayName ?? t.Key,
        NetSettingKind.TcpGlobal => t.Key switch { "autotuning" => NetKnowledge.AutoTuning.Title, "ecn" => NetKnowledge.Ecn.Title, _ => NetKnowledge.Congestion.Title },
        NetSettingKind.OffloadGlobal => t.Key == "rss" ? NetKnowledge.GlobalRss.Title : NetKnowledge.GlobalRsc.Title,
        NetSettingKind.Dns => NetKnowledge.Dns.Title,
        NetSettingKind.ConnectionProfile => NetKnowledge.NetworkCategory.Title,
        NetSettingKind.Ipv6Binding => NetKnowledge.Ipv6.Title,
        NetSettingKind.WifiPowerSaving => NetKnowledge.WifiPower.Title + (t.Key == "ac" ? " (plugged in)" : " (on battery)"),
        NetSettingKind.PowerOff => NetKnowledge.PowerOff.Title,
        _ => t.Key,
    };

    /// <summary>The knowledge entry for a setting, when there is one.</summary>
    public static SettingInfo? Info(NetworkSnapshot s, NetTarget t) => t.Kind switch
    {
        NetSettingKind.AdapterProperty => (t.AdapterGuid == null ? null : s.Find(t.AdapterGuid)?.Property(t.Key)) is { } p ? NetKnowledge.ForProperty(p) : null,
        NetSettingKind.TcpGlobal => t.Key switch { "autotuning" => NetKnowledge.AutoTuning, "ecn" => NetKnowledge.Ecn, _ => NetKnowledge.Congestion },
        NetSettingKind.OffloadGlobal => t.Key == "rss" ? NetKnowledge.GlobalRss : NetKnowledge.GlobalRsc,
        NetSettingKind.Dns => NetKnowledge.Dns,
        NetSettingKind.ConnectionProfile => NetKnowledge.NetworkCategory,
        NetSettingKind.Ipv6Binding => NetKnowledge.Ipv6,
        NetSettingKind.WifiPowerSaving => NetKnowledge.WifiPower,
        NetSettingKind.PowerOff => NetKnowledge.PowerOff,
        _ => null,
    };

    /// <summary>
    /// Checks that a change can be made on this PC as it is now: the adapter and property exist, and the value is one the
    /// driver or Windows accepts. Returns null when it's fine, otherwise the reason. The elevated worker runs this again on
    /// what it reads itself, so nothing reaches PowerShell or netsh that wasn't checked against the real system.
    /// </summary>
    public static string? Validate(NetChange c, NetworkSnapshot s)
    {
        var t = c.Target;
        NetAdapterInfo? a = null;
        if (t.AdapterGuid != null)
        {
            if (!Guid.TryParse(t.AdapterGuid, out _)) return "The adapter id is not valid.";
            a = s.Find(t.AdapterGuid);
            if (a == null) return "This adapter is not present.";
        }
        switch (t.Kind)
        {
            case NetSettingKind.AdapterProperty:
            {
                var p = a!.Property(t.Key);
                if (p == null) return $"{a.Name} does not support this setting.";
                if (!p.Accepts(c.To)) return $"'{c.To}' is not a value {a.Name}'s driver accepts for {p.DisplayName}.";
                if (NetKnowledge.IsForcedMultiGig(p, c.To)) return "Amethyst does not force multi-gigabit link speeds. Use Auto Negotiation.";
                if (NetKnowledge.ForProperty(p) is { } info && !NetKnowledge.Applies(info, a.Kind) && info.Scope != AdapterScope.Any)
                    return $"{info.Title} is {(info.Scope == AdapterScope.WiFi ? "a Wi-Fi-only" : "an Ethernet-only")} setting and {a.Name} is not a {(info.Scope == AdapterScope.WiFi ? "Wi-Fi" : "wired")} adapter.";
                return null;
            }
            case NetSettingKind.TcpGlobal:
                return t.Key switch
                {
                    "autotuning" => NetValues.AutoTuningLevels.Contains(c.To) ? null : "Unknown auto-tuning level.",
                    "ecn" => EcnValues.Contains(c.To) ? null : "Unknown ECN value.",
                    "congestion" => !CongestionProviders.Contains(c.To) ? "Unknown congestion provider."
                        : c.To == "BBR2" && s.Build < 22000 ? "BBR2 needs Windows 11." : null,
                    _ => "Unknown TCP setting.",
                };
            case NetSettingKind.OffloadGlobal:
                return t.Key is "rss" or "rsc" && OnOff.Contains(c.To) ? null : "Unknown offload setting.";
            case NetSettingKind.Dns:
                try { DnsConfig.Parse(c.To); return null; }
                catch (FormatException ex) { return ex.Message; }
            case NetSettingKind.ConnectionProfile:
                if (a!.NetworkCategory == null) return $"{a.Name} is not connected to a network.";
                if (string.Equals(a.NetworkCategory, "DomainAuthenticated", StringComparison.OrdinalIgnoreCase)) return "Domain networks are set by the domain, not here.";
                return Categories.Contains(c.To) ? null : "The profile must be Private or Public.";
            case NetSettingKind.Ipv6Binding:
                if (a!.Ipv6Enabled == null) return $"{a.Name} has no IPv6 binding.";
                return OnOff.Contains(c.To) ? null : "Unknown IPv6 value.";
            case NetSettingKind.WifiPowerSaving:
                if (t.Key is not ("ac" or "dc")) return "Unknown power setting.";
                if ((t.Key == "ac" ? s.WifiPowerAc : s.WifiPowerDc) == null) return "The active power plan has no wireless adapter setting.";
                return int.TryParse(c.To, out var i) && i is >= 0 and <= 3 ? null : "The power saving mode must be 0 to 3.";
            case NetSettingKind.PowerOff:
                if (!s.CanSetPowerOff) return "This version of Windows can't change this through its network cmdlets. Use Device Manager > the adapter > Power Management.";
                if (a!.PowerOff is not ("Enabled" or "Disabled")) return $"{a.Name} does not support this setting.";
                return OnOff.Contains(c.To) ? null : "Unknown value.";
            default:
                return "Unknown setting.";
        }
    }

    /// <summary>Builds a change for a target with labels filled in from the snapshot.</summary>
    public static NetChange Change(NetworkSnapshot s, NetTarget t, string to, string? note = null)
    {
        var a = t.AdapterGuid == null ? null : s.Find(t.AdapterGuid);
        var from = Read(s, t);
        return new NetChange
        {
            Target = t,
            Title = Title(s, t),
            AdapterName = a?.Name ?? "",
            AdapterDescription = a?.Description ?? "",
            From = from,
            FromDisplay = Display(s, t, from),
            To = to,
            ToDisplay = Display(s, t, to),
            Note = note,
        };
    }
}
