using System.Text.RegularExpressions;

namespace Amethyst.Core.Gpu;

/// <summary>
/// What Amethyst knows about one piece of GPU software: how to recognise it on this PC (installed program,
/// service, task, startup entry, setting, folder) and in a driver package, what it's for, and how it can be
/// removed. Anything that matches no rule is shown as "not classified" and kept.
/// </summary>
public sealed record ComponentRule
{
    public required string Id { get; init; }
    public required GpuVendor Vendor { get; init; }
    public required ComponentKind Kind { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public string Consequence { get; init; } = "";
    public required ComponentCategory Category { get; init; }
    public RemovalMethod Method { get; init; } = RemovalMethod.None;
    public PresetLevel Preset { get; init; } = PresetLevel.CustomOnly;
    public RestartNeed Restart { get; init; } = RestartNeed.None;
    public string? KeptReason { get; init; }

    // ---- Recognising it on this PC ----
    /// <summary>NVIDIA installer package ids: the part after "_" in the uninstall key name ({B2FE…}_Display.Driver).</summary>
    public string[] PackageIds { get; init; } = [];
    /// <summary>Uninstall entries' DisplayName.</summary>
    public Regex? DisplayName { get; init; }
    public string[] Services { get; init; } = [];
    /// <summary>Scheduled task name (last part of the path); NVIDIA appends the user's SID or a GUID.</summary>
    public Regex? TaskName { get; init; }
    /// <summary>Startup entry name or command.</summary>
    public Regex? Startup { get; init; }
    /// <summary>Registry values set to the given DWORD to switch something off.</summary>
    public (string Path, string Name, int Value)[] Settings { get; init; } = [];
    /// <summary>Leftover folders (environment variables allowed).</summary>
    public string[] Folders { get; init; } = [];
    /// <summary>Process names (without .exe) that show the component is running.</summary>
    public string[] Processes { get; init; } = [];

    // ---- Recognising it in a driver package ----
    /// <summary>NVIDIA: top-level folders of the extracted driver package.</summary>
    public string[] PackageFolders { get; init; } = [];
    /// <summary>AMD: packages listed in the installer's manifests (productName).</summary>
    public Regex? ManifestPackage { get; init; }

    public bool AppliesToPackage => PackageFolders.Length > 0 || ManifestPackage != null || (Kind == ComponentKind.Task && TaskName != null && Vendor == GpuVendor.Amd);

    internal static Regex R(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}

public static class GpuCatalog
{
    public static IReadOnlyList<ComponentRule> For(GpuVendor vendor) => vendor switch
    {
        GpuVendor.Nvidia => NvidiaCatalog.Rules,
        GpuVendor.Amd => AmdCatalog.Rules,
        _ => [],
    };

    public static ComponentRule? Find(string id) => NvidiaCatalog.Rules.Concat(AmdCatalog.Rules).FirstOrDefault(r => r.Id == id);

    /// <summary>Whether a preset selects a rule. Minimal includes everything Recommended selects.</summary>
    public static bool InPreset(PresetLevel component, string preset) => preset switch
    {
        "minimal" => component is PresetLevel.Minimal or PresetLevel.Recommended,
        "recommended" => component == PresetLevel.Recommended,
        _ => false,
    };
}
