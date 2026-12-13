using System.Text.Json.Serialization;
using Amethyst.Core.Bios;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Elevation;

/// <summary>
/// Work that may need administrator rights. A job is serialised to a file, run by an elevated copy of the
/// app ("AmethystToolkit.exe --worker job.json"), and the result is written back as JSON. When the app is
/// already elevated the same job runs in-process, so there is one code path either way.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$job")]
[JsonDerivedType(typeof(TweakJob), "tweaks")]
[JsonDerivedType(typeof(ActionJob), "action")]
[JsonDerivedType(typeof(NvidiaApplyJob), "nvidiaApply")]
[JsonDerivedType(typeof(NvidiaRollbackJob), "nvidiaRollback")]
[JsonDerivedType(typeof(PlaybookApplyJob), "playbookApply")]
[JsonDerivedType(typeof(PlaybookRollbackJob), "playbookRollback")]
[JsonDerivedType(typeof(CommandJob), "command")]
[JsonDerivedType(typeof(BiosReadJob), "biosRead")]
[JsonDerivedType(typeof(BiosApplyJob), "biosApply")]
[JsonDerivedType(typeof(GpuDebloatJob), "gpuDebloat")]
[JsonDerivedType(typeof(GpuRestoreJob), "gpuRestore")]
[JsonDerivedType(typeof(GpuDriverInstallJob), "gpuInstall")]
[JsonDerivedType(typeof(SequenceJob), "sequence")]
public abstract class OperationJob
{
    public string Title { get; set; } = "";
    /// <summary>The signed-in user's SID, so HKCU changes made while elevated land in their hive.</summary>
    public string? UserSid { get; set; }
    public string? DataRoot { get; set; }
    /// <summary>Create a restore point first; if it fails the job stops before changing anything.</summary>
    public bool CreateRestorePoint { get; set; }
}

public sealed class TweakJob : OperationJob
{
    public List<string> Apply { get; set; } = [];
    public List<string> Undo { get; set; } = [];
}

public sealed class ActionJob : OperationJob
{
    public string TweakId { get; set; } = "";
}

public sealed class NvidiaApplyJob : OperationJob
{
    public string NipPath { get; set; } = "";
    public List<string> ProfileNames { get; set; } = [];
    public string SourceLabel { get; set; } = "";
}

public sealed class NvidiaRollbackJob : OperationJob
{
    public string BackupId { get; set; } = "";
}

public sealed class PlaybookApplyJob : OperationJob
{
    public string PlaybookId { get; set; } = "";
    public string Version { get; set; } = "";
    public List<string> Options { get; set; } = [];
    public List<string> DisabledActions { get; set; } = [];
}

public sealed class PlaybookRollbackJob : OperationJob
{
    public string RunId { get; set; } = "";
}

/// <summary>A fixed system command chosen by the app (power plans, DNS). Never built from untrusted input.</summary>
public sealed class CommandJob : OperationJob
{
    public string Kind { get; set; } = "";
    public Dictionary<string, string> Args { get; set; } = [];
}

/// <summary>Removes or disables GPU software components. Only ids are sent; the worker scans again and acts on what it finds.</summary>
public sealed class GpuDebloatJob : OperationJob
{
    public Gpu.GpuVendor Vendor { get; set; }
    public List<string> ComponentIds { get; set; } = [];
}

public sealed class GpuRestoreJob : OperationJob
{
    public string RunId { get; set; } = "";
}

/// <summary>Installs a driver package Amethyst downloaded, checked and prepared.</summary>
public sealed class GpuDriverInstallJob : OperationJob
{
    public Gpu.GpuVendor Vendor { get; set; }
    public string PackageFolder { get; set; } = "";
    public string Version { get; set; } = "";
    public bool Clean { get; set; }
    public bool AllowDowngrade { get; set; }
    /// <summary>Background components to turn off after the driver is installed.</summary>
    public List<string> DisableAfter { get; set; } = [];
}

/// <summary>
/// Several jobs run one after another in one worker, so they share one administrator prompt and one restore point.
/// Each step runs exactly as it would on its own. Between steps the runner checks <see cref="CancelFile"/>: once it
/// exists, the steps not yet started are reported as not run. A step that has started always finishes.
/// </summary>
public sealed class SequenceJob : OperationJob
{
    public List<SequenceStep> Steps { get; set; } = [];
    /// <summary>A file the app creates to ask for the remaining steps to be skipped.</summary>
    public string? CancelFile { get; set; }
}

public sealed class SequenceStep
{
    public string Id { get; set; } = "";
    public OperationJob Job { get; set; } = null!;
}

public sealed class SequenceStepResult
{
    public string Id { get; set; } = "";
    /// <summary>False when the step was not started because cancellation was requested first.</summary>
    public bool Ran { get; set; }
    public JobResult Result { get; set; } = new();
}

public sealed class JobResult
{
    /// <summary>A <see cref="SequenceJob"/>'s per-step results, in order.</summary>
    public List<SequenceStepResult>? Steps { get; set; }
    public bool RestorePointFailed { get; set; }
    public string? RestorePointMessage { get; set; }
    public List<TweakResult> Results { get; set; } = [];
    public string? Error { get; set; }
    /// <summary>Feature-specific payload (e.g. a playbook run id).</summary>
    public string? Data { get; set; }

    public bool AllSucceeded => Error == null && !RestorePointFailed && Results.All(r => r.Success);
}
