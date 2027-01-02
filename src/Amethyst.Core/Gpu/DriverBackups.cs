using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Gpu;

/// <summary>The parts of Windows that installing, backing up and restoring a driver go through. Tests use their own.</summary>
public interface IDriverSystem
{
    List<GpuAdapter> Adapters();
    /// <summary>Signer null: any valid signature.</summary>
    Authenticode.Result Verify(string file, string? signer);
    /// <summary>Runs a program and waits. -1 when it took too long.</summary>
    Task<int> RunAsync(string file, string arguments, string folder, bool showWindow, TimeSpan timeout, CancellationToken ct);
    /// <summary>Copies an installed driver out of Windows' driver store.</summary>
    Task<(bool Ok, string Message)> ExportAsync(string inf, string folder, CancellationToken ct);
    /// <summary>Installs a driver from its INF on the devices it is for, even when the current one is newer.</summary>
    (bool Ok, bool Restart, string Message) InstallInf(string inf);
    Task SettleAsync(CancellationToken ct);
}

public sealed class WindowsDriverSystem : IDriverSystem
{
    public static readonly WindowsDriverSystem Instance = new();

    public List<GpuAdapter> Adapters() => GpuDetection.Adapters();
    public Authenticode.Result Verify(string file, string? signer) => signer == null ? Authenticode.VerifyAny(file) : Authenticode.Verify(file, signer);
    public Task SettleAsync(CancellationToken ct) => Task.Delay(TimeSpan.FromSeconds(3), ct);

    public async Task<int> RunAsync(string file, string arguments, string folder, bool showWindow, TimeSpan timeout, CancellationToken ct)
    {
        if (!showWindow)
        {
            var r = await ProcessRunner.RunAsync(new ProcessStartInfo(file, arguments) { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }, timeout, ct);
            return r.TimedOut ? -1 : r.ExitCode;
        }
        ReadOnlySession.Guard("start programs");
        using var p = Process.Start(new ProcessStartInfo(file, arguments) { WorkingDirectory = folder, UseShellExecute = true }) ?? throw new InvalidOperationException("Setup didn't start.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try { await p.WaitForExitAsync(limit.Token); return p.ExitCode; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return -1; }
    }

    public async Task<(bool Ok, string Message)> ExportAsync(string inf, string folder, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), $"/export-driver {inf} \"{folder}\"", TimeSpan.FromMinutes(15), ct: ct);
        return r.TimedOut ? (false, "Windows took too long to copy the driver.") : (r.ExitCode == 0, r.ExitCode == 0 ? "" : $"Windows couldn't copy the driver (pnputil {r.ExitCode}).");
    }

    [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool DiInstallDriverW(IntPtr window, string inf, uint flags, out bool restart);

    public (bool Ok, bool Restart, string Message) InstallInf(string inf)
    {
        const uint ForceInf = 2; // also when the driver in use is a better match
        return DiInstallDriverW(IntPtr.Zero, inf, ForceInf, out var restart) ? (true, restart, "") : (false, false, new Win32Exception(Marshal.GetLastWin32Error()).Message);
    }
}

/// <summary>A copy of the display driver that was installed, made by Windows.</summary>
public sealed class DriverBackup
{
    public string Id { get; set; } = "";
    public GpuVendor Vendor { get; set; }
    public string Gpu { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string Version { get; set; } = "";
    public string WindowsVersion { get; set; } = "";
    public string Inf { get; set; } = "";
    public DateTime Created { get; set; }
    public long Bytes { get; set; }
    public string Reason { get; set; } = "";
    public string Folder => Path.Combine(DriverBackups.Root, Id);
}

/// <summary>
/// Backs up the installed display driver with Windows' own export, and installs such a copy again. Only the display driver
/// and what its INF installs: PhysX, HD Audio and NVIDIA's apps are separate programs and are not part of it.
/// </summary>
public static class DriverBackups
{
    public static string Root => AppPaths.Sub("gpu", "driver-backups");
    private const string Name = "Display driver backup";

    public static List<DriverBackup> All() => Directory.EnumerateFiles(Root, "*.json").Select(f => Json.Load<DriverBackup>(f)).Where(b => b is { Id.Length: > 0 } && NvidiaBuilder.Safe(b.Id) == b.Id && File.Exists(Path.Combine(b.Folder, Path.GetFileName(b.Inf)))).Select(b => b!).OrderByDescending(b => b.Created).ToList();

    public static async Task<(DriverBackup? Backup, TweakResult Result)> CreateAsync(IDriverSystem windows, GpuVendor vendor, string reason, CancellationToken ct)
    {
        (DriverBackup?, TweakResult) Fail(string why) => (null, new TweakResult("gpu.backup", Name, false, why));
        if (windows.Adapters().FirstOrDefault(a => a.Vendor == vendor) is not { } gpu) return Fail("There is no such graphics card in this PC.");
        // The name goes on a command line. Only ones Windows itself hands out are accepted.
        if (gpu.InfFile is not { } inf || !Regex.IsMatch(inf, @"^oem\d+\.inf$", RegexOptions.IgnoreCase)) return Fail("The current driver came with Windows, which keeps its own copy, so there is nothing to back up.");
        if (All().FirstOrDefault(b => b.Vendor == vendor && b.WindowsVersion == gpu.WindowsDriverVersion && b.DeviceId.Equals(gpu.DeviceId, StringComparison.OrdinalIgnoreCase)) is { } have) return (have, new TweakResult("gpu.backup", Name, true, $"{have.Version} was already backed up."));
        const long Needed = 5L << 30;
        if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Root))!).AvailableFreeSpace < Needed) return Fail("A backup can take about 3 GB, and less than 5 GB is free.");
        var backup = new DriverBackup
        {
            Id = $"{vendor.ToString().ToLowerInvariant()}-{NvidiaBuilder.Safe(gpu.DisplayVersion)}-{DateTime.Now:yyyyMMdd-HHmmss}", Vendor = vendor, Gpu = gpu.Name, DeviceId = gpu.DeviceId, Version = gpu.DisplayVersion, WindowsVersion = gpu.WindowsDriverVersion, Created = DateTime.Now, Reason = reason,
        };
        try
        {
            Directory.CreateDirectory(backup.Folder);
            var (ok, message) = await windows.ExportAsync(inf, backup.Folder, ct);
            // The copy has the vendor's own name for the INF. It is the one that names the card.
            var copy = ok ? Directory.EnumerateFiles(backup.Folder, "*.inf").FirstOrDefault() : null;
            if (copy == null) { DriverPackages.DeleteDirectory(backup.Folder); return Fail(ok ? "Windows reported success, but the copy has no driver in it." : message); }
            backup.Inf = Path.GetFileName(copy);
            backup.Bytes = new DirectoryInfo(backup.Folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
            Json.Save(backup.Folder + ".json", backup);
            return (backup, new TweakResult("gpu.backup", Name, true, $"{backup.Version} was backed up ({Maintenance.FormatBytes(backup.Bytes)})."));
        }
        catch { DriverPackages.DeleteDirectory(backup.Folder); throw; }
    }

    public static async Task<TweakResult> RestoreAsync(IDriverSystem windows, string id, CancellationToken ct)
    {
        TweakResult Done(bool ok, string message) => new("gpu.rollback", "Display driver rollback", ok, message);
        if (All().FirstOrDefault(b => b.Id == id) is not { } backup) return Done(false, "That backup isn't there any more.");
        var gpu = windows.Adapters().FirstOrDefault(a => a.Vendor == backup.Vendor);
        if (gpu == null || Device(gpu.DeviceId) != Device(backup.DeviceId)) return Done(false, $"The backup is for {backup.Gpu}, which isn't in this PC. Nothing was changed.");
        var catalogs = Directory.GetFiles(backup.Folder, "*.cat");
        if (catalogs.Length == 0) return Done(false, "The backup has no signature catalog. Nothing was changed.");
        foreach (var c in catalogs)
            if (windows.Verify(c, null) is { Valid: false } bad) return Done(false, "The backup failed its signature check. Nothing was changed. " + bad.Message);
        var (ok, restart, message) = windows.InstallInf(Path.Combine(backup.Folder, Path.GetFileName(backup.Inf)));
        if (!ok) return Done(false, $"Windows didn't install the backup: {message} The current driver, {gpu.DisplayVersion}, stays.");
        await windows.SettleAsync(ct);
        var now = windows.Adapters().FirstOrDefault(a => a.Vendor == backup.Vendor);
        if (now?.WindowsDriverVersion == backup.WindowsVersion) return Done(true, $"Windows reports {now.DisplayVersion} again." + (restart ? " Restart to finish." : ""));
        return Done(false, restart ? $"Windows needs a restart before {backup.Version} is in use. Check the version afterwards." : $"Windows accepted the backup, but still reports {now?.DisplayVersion ?? "no driver"}.");
    }

    public static void Delete(DriverBackup backup)
    {
        File.Delete(backup.Folder + ".json");
        DriverPackages.DeleteDirectory(NvidiaBuilder.Inside(Root, backup.Folder));
    }

    private static string Device(string id) => Regex.Match(id, "VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4}", RegexOptions.IgnoreCase).Value.ToUpperInvariant();
}
