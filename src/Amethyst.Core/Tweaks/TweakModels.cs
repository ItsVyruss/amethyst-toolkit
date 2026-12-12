using System.Text.Json.Serialization;

namespace Amethyst.Core.Tweaks;

public enum Risk { Safe, Moderate, Advanced }

public enum RestartRequirement { None, Explorer, SignOut, Reboot, App }

public enum TweakKind { Toggle, Action }

/// <summary>One JSON file in /definitions: a Windows tweak category or an application module.</summary>
public sealed class TweakCategory
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>"windows", "maintenance" or "app".</summary>
    public string Group { get; set; } = "windows";
    public int Order { get; set; }
    public AppModule? App { get; set; }
    public List<Preset> Presets { get; set; } = [];
    public List<Tweak> Tweaks { get; set; } = [];
    [JsonIgnore] public string SourceFile { get; set; } = "";
}

/// <summary>For application modules: how to tell whether the app is installed.</summary>
public sealed class AppModule
{
    public string Name { get; set; } = "";
    public string? Publisher { get; set; }
    /// <summary>Any of these paths existing means the app is installed. Environment variables are expanded.</summary>
    public List<string> DetectPaths { get; set; } = [];
    public string? RestartHint { get; set; }
    public string? PolicyNote { get; set; }
}

public sealed class Preset
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public List<string> Tweaks { get; set; } = [];
}

public sealed class Tweak
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>What the user gives up or should expect.</summary>
    public string Impact { get; set; } = "";
    public Risk Risk { get; set; } = Risk.Safe;
    /// <summary>True if Amethyst recommends applying it; null when it is purely a preference.</summary>
    public bool? Recommended { get; set; }
    public TweakKind Kind { get; set; } = TweakKind.Toggle;
    public RestartRequirement Restart { get; set; } = RestartRequirement.None;
    public int MinBuild { get; set; }
    public int MaxBuild { get; set; }
    public List<string> Conflicts { get; set; } = [];
    public List<RegistryChange> Registry { get; set; } = [];
    public List<ServiceChange> Services { get; set; } = [];
    public List<ActionStep> Steps { get; set; } = [];
    /// <summary>Optional confirmation text shown before running (used by actions).</summary>
    public string? Confirm { get; set; }
    /// <summary>
    /// Removed from the catalog (no measurable benefit, or it costs Windows functionality). A retired tweak is never
    /// applied again; the definition stays so a PC that still has it can undo it from its backup.
    /// </summary>
    public bool Retired { get; set; }
    /// <summary>Why it was retired, shown to the user. Required when <see cref="Retired"/> is set.</summary>
    public string? RetiredReason { get; set; }

    [JsonIgnore] public TweakCategory? Category { get; set; }

    /// <summary>Services become registry writes to ...\Services\{name}\Start so they share backup/undo logic.</summary>
    public IEnumerable<RegistryChange> AllRegistryChanges()
    {
        foreach (var r in Registry) yield return r;
        foreach (var s in Services) yield return s.ToRegistryChange();
    }

    public bool RequiresAdmin =>
        AllRegistryChanges().Any(r => !r.Path.StartsWith("HKCU", StringComparison.OrdinalIgnoreCase)
                                      && !r.Path.StartsWith("HKEY_CURRENT_USER", StringComparison.OrdinalIgnoreCase))
        || Steps.Any(s => s.Admin);
}

/// <summary>
/// A registry value the tweak sets. <c>Value</c> is the applied state; <c>Delete = true</c> means the applied
/// state is "value absent". <c>Default</c> is the Windows default used for undo when no backup exists;
/// null means the value does not exist by default.
/// </summary>
public sealed class RegistryChange
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = "dword";
    public string? Value { get; set; }
    public bool Delete { get; set; }
    public string? Default { get; set; }
    /// <summary>Skip (report unavailable) when the key does not exist, e.g. a service not present on this PC.</summary>
    public bool RequireKey { get; set; }
    /// <summary>
    /// When undoing without a backup, also delete this key (with everything under it) once no value is left in it.
    /// For tweaks where the key's mere existence changes behaviour, such as the classic context menu.
    /// </summary>
    public string? RemoveKeyIfEmpty { get; set; }

    public override string ToString() =>
        Delete ? $"Delete {Path}\\{Name}" : $"{Path}\\{(Name.Length == 0 ? "(Default)" : Name)} = {Value} ({Type})";
}

public sealed class ServiceChange
{
    public string Name { get; set; } = "";
    /// <summary>automatic, manual or disabled.</summary>
    public string Startup { get; set; } = "manual";
    public string Default { get; set; } = "manual";

    public static string StartValue(string startup) => startup.ToLowerInvariant() switch
    {
        "boot" => "0",
        "system" => "1",
        "automatic" or "auto" or "automaticdelayed" => "2",
        "manual" or "demand" => "3",
        "disabled" => "4",
        _ => throw new FormatException($"Unknown service startup type '{startup}'"),
    };

    public RegistryChange ToRegistryChange() => new()
    {
        Path = $@"HKLM\SYSTEM\CurrentControlSet\Services\{Name}",
        Name = "Start",
        Type = "dword",
        Value = StartValue(Startup),
        Default = StartValue(Default),
        RequireKey = true,
    };
}

/// <summary>A step of an action tweak (maintenance). Exactly one of Builtin / Exe / PowerShell is set.</summary>
public sealed class ActionStep
{
    public string? Builtin { get; set; }
    public string? Exe { get; set; }
    public string? Args { get; set; }
    public string? PowerShell { get; set; }
    public bool Admin { get; set; }
    public int TimeoutMinutes { get; set; } = 10;
    /// <summary>Exit codes that count as success (default: 0).</summary>
    public List<int> SuccessCodes { get; set; } = [0];

    public string Describe() =>
        Builtin != null ? $"Built-in: {Builtin}"
        : Exe != null ? $"{Exe} {Args}".Trim()
        : $"PowerShell: {PowerShell}";
}

public enum TweakStatus { NotApplied, Applied, Partial, Unavailable, Error }

public sealed record TweakState(TweakStatus Status, string? Reason = null)
{
    public static readonly TweakState Applied = new(TweakStatus.Applied);
    public static readonly TweakState NotApplied = new(TweakStatus.NotApplied);
}

public sealed record TweakResult(string TweakId, string Name, bool Success, string Message);
