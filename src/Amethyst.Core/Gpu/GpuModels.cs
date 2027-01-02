using System.Text.Json.Serialization;
using Amethyst.Core.Registry;

namespace Amethyst.Core.Gpu;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GpuVendor { Nvidia, Amd, Intel, Other }

/// <summary>A display adapter that is present now, read from its driver key.</summary>
public sealed record GpuAdapter(GpuVendor Vendor, string Name, string WindowsDriverVersion, string? VendorDriverVersion, string DeviceId, string? DriverDate)
{
    /// <summary>The version people know: 566.36 for NVIDIA, 24.12.1 for AMD; Windows' own number otherwise.</summary>
    public string DisplayVersion => VendorDriverVersion ?? WindowsDriverVersion;
    public bool Supported => Vendor is GpuVendor.Nvidia or GpuVendor.Amd;
    /// <summary>The name Windows gave the driver's INF file when it was added, such as "oem36.inf".</summary>
    public string? InfFile { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ComponentCategory
{
    /// <summary>Needed for the GPU to work. Never selectable.</summary>
    Essential,
    /// <summary>Extra GPU software and features.</summary>
    Optional,
    /// <summary>Services, scheduled tasks, startup entries, telemetry settings and leftover files.</summary>
    Background,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ComponentKind { Software, Service, Task, Startup, Setting, Files }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RemovalMethod
{
    /// <summary>Shown for information; Amethyst won't change it.</summary>
    None,
    /// <summary>The vendor's own uninstaller, as registered with Windows. Not reversible.</summary>
    Uninstall,
    /// <summary>Start type set to Disabled and the service stopped. Reversible.</summary>
    DisableService,
    /// <summary>Scheduled task disabled. Reversible.</summary>
    DisableTask,
    /// <summary>Marked disabled where Task Manager marks it; the entry stays. Reversible.</summary>
    DisableStartup,
    /// <summary>A registry value set, with the old value backed up. Reversible.</summary>
    RegistrySetting,
    /// <summary>A leftover folder deleted (installer copies, download caches). Not reversible.</summary>
    DeleteFiles,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RestartNeed { None, MayNeedRestart, Restart }

/// <summary>Which preset selects a component. Minimal includes everything Recommended selects.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PresetLevel { CustomOnly, Recommended, Minimal }

/// <summary>One thing found on this PC that belongs to the GPU software.</summary>
public sealed class GpuComponent
{
    public string Id { get; init; } = "";
    public GpuVendor Vendor { get; init; }
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    /// <summary>What stops working if it's removed or disabled.</summary>
    public string Consequence { get; init; } = "";
    public ComponentCategory Category { get; init; }
    public ComponentKind Kind { get; init; }
    public RemovalMethod Method { get; init; }
    public PresetLevel Preset { get; init; }
    public RestartNeed Restart { get; init; }
    /// <summary>Uninstall key, service name, task path, startup value, registry value or folder, depending on Kind.</summary>
    public string Target { get; init; } = "";
    /// <summary>What the PC shows right now: "Installed 1.2.3", "Running, starts automatically", "Enabled"…</summary>
    public string Status { get; init; } = "";
    public bool Running { get; init; }
    /// <summary>Already in the state removal would leave it in (service disabled, task disabled, value set).</summary>
    public bool AlreadyDone { get; init; }
    /// <summary>Why an essential or unclassified component can't be selected.</summary>
    public string? KeptReason { get; init; }
    /// <summary>Bytes on disk, for leftover folders.</summary>
    public long? Size { get; init; }

    public bool Selectable => Category != ComponentCategory.Essential && Method != RemovalMethod.None && !AlreadyDone;
    public bool Reversible => Method is RemovalMethod.DisableService or RemovalMethod.DisableTask or RemovalMethod.DisableStartup or RemovalMethod.RegistrySetting;

    public string MethodText => Method switch
    {
        RemovalMethod.Uninstall => "Uninstall with the vendor's uninstaller",
        RemovalMethod.DisableService => "Disable the service (start type Disabled) and stop it",
        RemovalMethod.DisableTask => "Disable the scheduled task",
        RemovalMethod.DisableStartup => "Disable the startup entry (the entry is kept)",
        RemovalMethod.RegistrySetting => "Set a registry value (the old value is backed up)",
        RemovalMethod.DeleteFiles => "Delete the folder",
        _ => "Kept",
    };
}

/// <summary>Everything found for one vendor's installation.</summary>
public sealed class GpuInstallation
{
    public GpuVendor Vendor { get; init; }
    public List<GpuAdapter> Adapters { get; init; } = [];
    public List<GpuComponent> Components { get; init; } = [];
    public string Title => Vendor == GpuVendor.Nvidia ? "NVIDIA" : "AMD";
}

public sealed class GpuScanResult
{
    public DateTime Scanned { get; init; } = DateTime.Now;
    public List<GpuAdapter> Adapters { get; init; } = [];
    public List<GpuInstallation> Installations { get; init; } = [];
    /// <summary>Sources that couldn't be read (e.g. scheduled tasks), with the reason.</summary>
    public List<string> Problems { get; init; } = [];
}

// ---------- Applied changes, kept for restore ----------

public sealed class GpuChange
{
    public string ComponentId { get; set; } = "";
    public string Name { get; set; } = "";
    public RemovalMethod Method { get; set; }
    public string Target { get; set; } = "";
    public bool Success { get; set; }
    public string Message { get; set; } = "";
    public bool RestartRequired { get; set; }
    /// <summary>Service: the Start value before. Task: whether it was enabled.</summary>
    public int? PreviousStart { get; set; }
    public bool PreviousRunning { get; set; }
    public bool? PreviousTaskEnabled { get; set; }
    /// <summary>Startup and registry changes: the value before.</summary>
    public RegistrySnapshot? Snapshot { get; set; }
    public bool Restored { get; set; }

    [JsonIgnore] public bool CanRestore => Success && !Restored && Method is RemovalMethod.DisableService or RemovalMethod.DisableTask or RemovalMethod.DisableStartup or RemovalMethod.RegistrySetting;
}

public sealed class GpuDebloatRun
{
    public string RunId { get; set; } = "";
    public DateTime Started { get; set; }
    public GpuVendor Vendor { get; set; }
    public string Title { get; set; } = "";
    public List<GpuChange> Changes { get; set; } = [];
}
