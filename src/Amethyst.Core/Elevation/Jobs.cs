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
[JsonDerivedType(typeof(Vrr.VrrApplyJob), "vrrApply")]
[JsonDerivedType(typeof(Vrr.VrrRestoreJob), "vrrRestore")]
[JsonDerivedType(typeof(PlaybookApplyJob), "playbookApply")]
[JsonDerivedType(typeof(PlaybookRollbackJob), "playbookRollback")]
[JsonDerivedType(typeof(CommandJob), "command")]
[JsonDerivedType(typeof(BiosReadJob), "biosRead")]
[JsonDerivedType(typeof(BiosApplyJob), "biosApply")]
[JsonDerivedType(typeof(GpuDebloatJob), "gpuDebloat")]
[JsonDerivedType(typeof(GpuRestoreJob), "gpuRestore")]
[JsonDerivedType(typeof(GpuDriverInstallJob), "gpuInstall")]
[JsonDerivedType(typeof(DriverBackupJob), "driverBackup")]
[JsonDerivedType(typeof(DriverRollbackJob), "driverRollback")]
[JsonDerivedType(typeof(NetworkApplyJob), "networkApply")]
[JsonDerivedType(typeof(NetworkCommandJob), "networkCommand")]
[JsonDerivedType(typeof(ServiceJob), "service")]
[JsonDerivedType(typeof(PlaybookRepairJob), "playbookRepair")]
[JsonDerivedType(typeof(MasterProfileJob), "masterProfile")]
[JsonDerivedType(typeof(MasterRestoreJob), "masterRestore")]
[JsonDerivedType(typeof(Benchmark.FrameCaptureJob), "frameCapture")]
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

/// <summary>
/// Changes how services start, or puts back what they had. The worker looks each service up and decides for itself
/// whether it may be changed.
/// </summary>
public sealed class ServiceJob : OperationJob
{
    public Dictionary<string, Services.ServiceStart> Set { get; set; } = [];
    public List<string> Restore { get; set; } = [];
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

/// <summary>
/// Puts single playbook entries back. Only their ids are sent: the worker reads the playbook and the PC again and decides
/// for itself what each id needs, so a job can't name a place or a value of its own.
/// </summary>
public sealed class PlaybookRepairJob : OperationJob
{
    public string PlaybookId { get; set; } = "";
    public string Version { get; set; } = "";
    public List<string> Options { get; set; } = [];
    public List<string> DisabledActions { get; set; } = [];
    public List<string> Items { get; set; } = [];
}

/// <summary>Applies the Master Profile. The worker detects the hardware again and refuses anything that isn't in the profile for it.</summary>
public sealed class MasterProfileJob : OperationJob
{
    public List<string> Tweaks { get; set; } = [];
    public bool PowerPlan { get; set; }
}

public sealed class MasterRestoreJob : OperationJob
{
    public string RunId { get; set; } = "";
}

/// <summary>A fixed system command chosen by the app (Explorer restart, startup apps). Never built from untrusted input.</summary>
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
    /// <summary>Back up the current display driver first. If that fails, nothing is installed.</summary>
    public bool Backup { get; set; }
    /// <summary>Show NVIDIA's own setup windows instead of installing silently.</summary>
    public bool ShowSetup { get; set; }
    /// <summary>Background components to turn off after the driver is installed.</summary>
    public List<string> DisableAfter { get; set; } = [];
}

public sealed class DriverBackupJob : OperationJob
{
    public Gpu.GpuVendor Vendor { get; set; }
}

/// <summary>Installs a backed-up display driver again. Only the backup's id is sent.</summary>
public sealed class DriverRollbackJob : OperationJob
{
    public string BackupId { get; set; } = "";
}

/// <summary>
/// Network setting changes. The worker reads the configuration itself and checks every change against it before
/// applying, so a change that names an adapter, property or value Windows doesn't report is refused.
/// </summary>
public sealed class NetworkApplyJob : OperationJob
{
    public Network.NetRunKind Kind { get; set; }
    public List<Network.NetChange> Changes { get; set; } = [];
}

/// <summary>A network recovery command (flush DNS, renew DHCP, restart adapter, Winsock/TCP-IP reset, hardware scan).</summary>
public sealed class NetworkCommandJob : OperationJob
{
    public string Command { get; set; } = "";
    public string? AdapterGuid { get; set; }
}

public sealed class JobResult
{
    public bool RestorePointFailed { get; set; }
    public string? RestorePointMessage { get; set; }
    public List<TweakResult> Results { get; set; } = [];
    public string? Error { get; set; }
    /// <summary>Feature-specific payload (e.g. a playbook run id).</summary>
    public string? Data { get; set; }

    public bool AllSucceeded => Error == null && !RestorePointFailed && Results.All(r => r.Success);
}
