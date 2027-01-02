using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Registry;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Gpu;

/// <summary>
/// Runs the vendor's own signed setup from a prepared package, in the elevated worker, then checks that Windows
/// reports the new driver. NVIDIA's setup runs silently with its documented switches; AMD's Setup.exe has no
/// silent switch we can rely on, so its own window opens and the user finishes it there.
/// </summary>
public static class DriverInstaller
{
    public static async Task<JobResult> InstallAsync(GpuDriverInstallJob job, RegistryAccess registry, IProgress<JobProgress>? progress, CancellationToken ct, IDriverSystem? system = null)
    {
        var windows = system ?? WindowsDriverSystem.Instance;
        var result = new JobResult();
        using var gate = GpuDebloater.Acquire();

        // The package must be one Amethyst prepared, and its setup must be the vendor's, unchanged.
        var folder = Path.GetFullPath(job.PackageFolder);
        var root = Path.GetFullPath(DriverPackages.PackagesFolder) + Path.DirectorySeparatorChar;
        var built = job.Vendor == GpuVendor.Nvidia && folder.StartsWith(Path.GetFullPath(NvidiaBuilder.BuildsFolder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        if (!built && !folder.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return Fail(result, "The package isn't in Amethyst's package folder. Nothing was installed.");
        var setup = Path.Combine(folder, job.Vendor == GpuVendor.Nvidia ? "setup.exe" : "Setup.exe");
        if (!File.Exists(setup)) return Fail(result, "Setup is missing from the package. Nothing was installed.");
        using var guard = new FileGuard([setup]); // what runs is what was checked
        var signature = windows.Verify(setup, Authenticode.ExpectedSigner(job.Vendor));
        if (!signature.Valid) return Fail(result, "Setup's signature check failed: " + signature.Message);

        if (built)
        {
            var problems = new NvidiaBuilder(windows.Verify).Verify(folder, progress, ct);
            if (problems.Count > 0) return Fail(result, $"The package isn't as it was built, so nothing was installed. {string.Join("; ", problems.Take(3))}{(problems.Count > 3 ? $"; and {problems.Count - 3} more" : "")}");
            if (NvidiaBuilder.LoadManifest(folder)?.Version != job.Version) return Fail(result, "The package holds another driver version than the one you confirmed. Nothing was installed.");
        }

        var before = windows.Adapters().FirstOrDefault(a => a.Vendor == job.Vendor);
        if (before?.VendorDriverVersion is { } current && GpuDetection.CompareVersions(job.Version, current) < 0 && !job.AllowDowngrade)
            return Fail(result, $"{job.Version} is older than the installed {current}. Downgrading wasn't confirmed, so nothing was installed.");

        if (job.Backup && before != null)
        {
            progress?.Report(new JobProgress(0, 0, "Backing up the current driver (this can take a few minutes)…"));
            var (_, backup) = await DriverBackups.CreateAsync(windows, job.Vendor, $"Before installing {job.Version}", ct);
            result.Results.Add(backup);
            if (!backup.Success) return Fail(result, "The current driver couldn't be backed up, so nothing was installed.");
        }

        progress?.Report(new JobProgress(0, 2, job.ShowSetup && job.Vendor == GpuVendor.Nvidia ? "NVIDIA's installer is open: finish the installation there…" : job.Vendor == GpuVendor.Nvidia ? "Installing the driver (the screen may flicker)…" : "AMD's installer is open: finish the installation there…"));
        int exit;
        if (job.Vendor == GpuVendor.Nvidia)
        {
            // -s silent, -noreboot never restart, -noeula the EULA pages were removed with the app; -clean = clean install.
            var args = (job.ShowSetup ? "" : "-s ") + "-noreboot -noeula" + (job.Clean ? " -clean" : "");
            exit = await windows.RunAsync(setup, args, folder, job.ShowSetup, TimeSpan.FromMinutes(job.ShowSetup ? 90 : 60), ct);
        }
        else exit = await windows.RunAsync(setup, "", folder, showWindow: true, TimeSpan.FromMinutes(90), ct);

        progress?.Report(new JobProgress(1, 2, "Checking the installed driver…"));
        await windows.SettleAsync(ct);
        var after = windows.Adapters().FirstOrDefault(a => a.Vendor == job.Vendor);
        var installedNow = after?.VendorDriverVersion is { } v && GpuDetection.CompareVersions(v, job.Version) == 0;
        string message;
        bool ok;
        if (exit == -1) { ok = false; message = "Setup didn't finish in time."; }
        else if (installedNow) { ok = true; message = $"Windows reports driver {after!.VendorDriverVersion}" + (exit != 0 ? $" (setup exit code {exit}; restart to finish)." : "."); }
        else if (exit == 0) { ok = false; message = $"Setup finished, but Windows still reports {after?.DisplayVersion ?? "no driver"}. Restart and check again; if it's still the old version, the install didn't complete."; }
        else { ok = false; message = $"Setup reported error {exit}. Windows reports {after?.DisplayVersion ?? "no driver"}. Your previous driver stays in place unless setup removed it." + (job.Backup ? " You can put it back from Drivers, under Backups." : " A restore point was offered before starting."); }
        result.Results.Add(new TweakResult("gpu.install", $"{(job.Vendor == GpuVendor.Nvidia ? "NVIDIA" : "AMD")} driver {job.Version}", ok, message));
        Log.Info($"Driver install {job.Vendor} {job.Version}: exit {exit}, {message}");

        // Background components the user also wants off, now that the new driver created them.
        if (ok && job.DisableAfter.Count > 0)
        {
            progress?.Report(new JobProgress(2, 2, "Turning off the background components you selected…"));
            gate.Dispose();
            var run = await GpuDebloater.ApplyAsync(job.Vendor, job.DisableAfter, $"After installing {job.Version}", registry, null, ct);
            result.Data = run.RunId;
            result.Results.AddRange(run.Changes.Select(c => new TweakResult(c.ComponentId, c.Name, c.Success, c.Message)));
        }
        return result;
    }

    private static JobResult Fail(JobResult r, string message)
    {
        r.Results.Add(new TweakResult("gpu.install", "Driver installation", false, message));
        return r;
    }
}
