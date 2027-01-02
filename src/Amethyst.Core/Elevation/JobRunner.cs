using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Amethyst.Core.Bios;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Nvidia;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Registry;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Elevation;

/// <summary>Executes a job in the current process. Used directly when elevated, and by the worker.</summary>
public static class JobRunner
{
    public static async Task<JobResult> RunAsync(OperationJob job, CancellationToken ct = default, IProgress<JobProgress>? progress = null)
    {
        ReadOnlySession.Guard("change anything");
        var result = new JobResult();
        try
        {
            if (job.CreateRestorePoint)
            {
                progress?.Report(new JobProgress(0, 0, "Creating a restore point (this can take a minute or two)…"));
                var rp = RestorePoint.Create("Amethyst Toolkit: " + job.Title);
                result.RestorePointMessage = rp.Message;
                if (!rp.Created)
                {
                    result.RestorePointFailed = true;
                    return result;
                }
            }
            var registry = new RegistryAccess(job.UserSid);
            switch (job)
            {
                case TweakJob t:
                {
                    var engine = new TweakEngine(registry);
                    foreach (var id in t.Undo) result.Results.Add(Find(id, out var tw) ? engine.Undo(tw!) : Missing(id));
                    foreach (var id in t.Apply) result.Results.Add(Find(id, out var tw) ? engine.Apply(tw!) : Missing(id));
                    break;
                }
                case ServiceJob s:
                    foreach (var (name, start) in s.Set) result.Results.Add(Services.ServiceManager.SetStart(name, start));
                    foreach (var name in s.Restore) result.Results.Add(Services.ServiceManager.Restore(name));
                    break;
                case ActionJob a:
                    result.Results.Add(Find(a.TweakId, out var action)
                        ? await new TweakEngine(registry).RunActionAsync(action!, ct)
                        : Missing(a.TweakId));
                    break;
                case NvidiaApplyJob n:
                    result.Results.AddRange(NvidiaApplier.Apply(n.NipPath, n.ProfileNames, n.SourceLabel, out var backupId));
                    result.Data = backupId;
                    break;
                case NvidiaRollbackJob nr:
                    result.Results.AddRange(NvidiaApplier.Rollback(nr.BackupId));
                    break;
                case Vrr.VrrApplyJob va:
                {
                    var run = await Vrr.VrrApplier.ApplyAsync(Vrr.WindowsVrrSystem.Instance, va, progress, ct);
                    result.Results.AddRange(Vrr.VrrApplier.Results(run));
                    result.Data = run.Id;
                    break;
                }
                case Vrr.VrrRestoreJob vr:
                {
                    var run = await Vrr.VrrApplier.RestoreAsync(Vrr.WindowsVrrSystem.Instance, vr, progress, ct);
                    result.Results.AddRange(Vrr.VrrApplier.Results(run));
                    result.Data = run.Id;
                    break;
                }
                case PlaybookApplyJob p:
                {
                    var run = await new PlaybookExecutor(registry).ApplyAsync(p, ct, progress);
                    result.Results.AddRange(run.Results);
                    result.Data = run.RunId;
                    break;
                }
                case PlaybookRollbackJob pr:
                    result.Results.AddRange(new PlaybookExecutor(registry).Rollback(pr.RunId));
                    break;
                case PlaybookRepairJob rj:
                {
                    var r = Checkup.PlaybookRepairs.Apply(rj, registry, ct, progress);
                    result.Results.AddRange(r.Results);
                    result.Data = r.RunId;
                    break;
                }
                case MasterProfileJob mp:
                {
                    var r = await Checkup.MasterProfile.ApplyAsync(mp, registry, progress, ct);
                    result.Results.AddRange(r.Results);
                    result.Data = r.RunId;
                    break;
                }
                case MasterRestoreJob mr:
                    result.Results.AddRange(await Checkup.MasterProfile.RestoreAsync(mr.RunId, registry));
                    break;
                case BiosReadJob br:
                {
                    var r = await BiosOperations.ReadAsync(br, ct);
                    result.Results.AddRange(r.Results);
                    result.Data = r.Data;
                    break;
                }
                case BiosApplyJob ba:
                {
                    var r = await BiosOperations.ApplyAsync(ba, ct);
                    result.Results.AddRange(r.Results);
                    result.Data = r.Data;
                    result.Error = r.Error;
                    break;
                }
                case GpuDebloatJob g:
                {
                    var run = await Gpu.GpuDebloater.ApplyAsync(g.Vendor, g.ComponentIds, g.Title, registry, progress, ct);
                    result.Results.AddRange(run.Changes.Select(c => new TweakResult(c.ComponentId, c.Name, c.Success, c.Message + (c.RestartRequired ? " (restart required)" : ""))));
                    result.Data = run.RunId;
                    break;
                }
                case GpuRestoreJob gr:
                {
                    var run = await Gpu.GpuDebloater.RestoreAsync(gr.RunId, registry, ct);
                    result.Results.AddRange(run.Changes.Where(c => c.Success && c.Method is not (Gpu.RemovalMethod.Uninstall or Gpu.RemovalMethod.DeleteFiles))
                        .Select(c => new TweakResult(c.ComponentId, c.Name, c.Restored, c.Restored ? "Restored." : c.Message)));
                    result.Data = run.RunId;
                    break;
                }
                case GpuDriverInstallJob gi:
                {
                    var r = await Gpu.DriverInstaller.InstallAsync(gi, registry, progress, ct);
                    result.Results.AddRange(r.Results);
                    result.Data = r.Data;
                    break;
                }
                case DriverBackupJob db:
                {
                    using var gate = Gpu.GpuDebloater.Acquire();
                    progress?.Report(new JobProgress(0, 0, "Backing up the display driver (this can take a few minutes)…"));
                    result.Results.Add((await Gpu.DriverBackups.CreateAsync(Gpu.WindowsDriverSystem.Instance, db.Vendor, "Made by hand", ct)).Result);
                    break;
                }
                case DriverRollbackJob rb:
                {
                    using var gate = Gpu.GpuDebloater.Acquire();
                    progress?.Report(new JobProgress(0, 0, "Putting the display driver back (the screen may flicker)…"));
                    result.Results.Add(await Gpu.DriverBackups.RestoreAsync(Gpu.WindowsDriverSystem.Instance, rb.BackupId, ct));
                    break;
                }
                case NetworkApplyJob na:
                {
                    var run = await Network.NetworkApplier.ApplyAsync(Network.WindowsNetworkSystem.Instance, na.Kind, na.Title, na.Changes, progress, ct);
                    result.Results.AddRange(Network.NetworkApplier.Results(run));
                    result.Data = run.Id;
                    break;
                }
                case NetworkCommandJob nc:
                {
                    if (!Network.NetworkCommands.Kinds.Contains(nc.Command)) { result.Error = "Unknown network command"; break; }
                    var (r, runId) = await Network.NetworkCommands.RunAsync(nc.Command, nc.AdapterGuid, ct);
                    result.Results.Add(r);
                    result.Data = runId;
                    break;
                }
                case Benchmark.FrameCaptureJob fc:
                    result.Results.Add(await Benchmark.PresentMonCapture.RunJobAsync(fc));
                    break;
                case CommandJob c:
                    result.Results.Add(await SystemCommands.RunAsync(c.Kind, c.Args, ct));
                    break;
                default:
                    result.Error = "Unknown job type";
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Job '{job.Title}' failed", ex);
            result.Error = TweakEngine.Friendly(ex);
        }
        return result;
    }

    private static bool Find(string id, out Tweak? tweak) => (tweak = DefinitionCatalog.Default.Find(id)) != null;

    private static TweakResult Missing(string id) => new(id, id, false, "Unknown tweak id");
}

public sealed class ElevationCancelledException() : Exception("The administrator prompt was cancelled. Nothing was changed.");

/// <summary>Runs a job with administrator rights only when it needs them.</summary>
public static class Elevated
{
    public static async Task<JobResult> RunAsync(OperationJob job, bool needsAdmin, CancellationToken ct = default, IProgress<JobProgress>? progress = null)
    {
        ReadOnlySession.Guard("change anything");
        job.UserSid ??= Admin.CurrentUserSid;
        job.DataRoot ??= AppPaths.DataRoot;
        if (!needsAdmin || Admin.IsElevated)
            return await Task.Run(() => JobRunner.RunAsync(job, ct, progress), ct);

        var id = Guid.NewGuid().ToString("N");
        var jobFile = Path.Combine(AppPaths.Jobs, id + ".job.json");
        var resultFile = Path.Combine(AppPaths.Jobs, id + ".result.json");
        var progressFile = Path.Combine(AppPaths.Jobs, id + ".progress.json");
        var jobBytes = JsonSerializer.SerializeToUtf8Bytes(job, Json.Options);
        await File.WriteAllBytesAsync(jobFile, jobBytes, ct);
        try
        {
            // The job file sits in the user's own data folder. Its hash goes on the worker's command line, which
            // nothing else can change once the process is started, so the worker can refuse a file that was swapped
            // between this write and its read.
            var psi = new ProcessStartInfo(AppPaths.ExePath!, $"--worker \"{jobFile}\" --sha256 {JobHash(jobBytes)}")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            ct.ThrowIfCancellationRequested();
            Process? started;
            try { started = Process.Start(psi); }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { throw new ElevationCancelledException(); }
            using var process = started ?? throw new InvalidOperationException("Could not start the elevated worker.");
            // From here on ct is not looked at: the worker can't be stopped halfway from this side, and walking away
            // from it would report nothing while it goes on changing things.
            if (progress == null) await process.WaitForExitAsync(CancellationToken.None);
            else
            {
                // The worker writes its progress to a small file; pass on each new value until it exits.
                var exited = process.WaitForExitAsync(CancellationToken.None);
                JobProgress? last = null;
                while (await Task.WhenAny(exited, Task.Delay(250, CancellationToken.None)) != exited)
                    if (JobProgress.TryRead(progressFile) is { } p && p != last) progress.Report(last = p);
                await exited;
            }
            var result = Json.Load<JobResult>(resultFile);
            return result ?? new JobResult { Error = $"The elevated worker exited (code {process.ExitCode}) without a result. See the log for details." };
        }
        finally
        {
            TryDelete(jobFile);
            TryDelete(resultFile);
            TryDelete(progressFile);
        }
    }

    /// <summary>Entry point for "--worker job.json" in the elevated copy of the app.</summary>
    public static async Task<int> WorkerMainAsync(string jobFile, string? expectedSha256)
    {
        var resultFile = jobFile.Replace(".job.json", ".result.json");
        try
        {
            // Read once, check, and parse exactly the bytes that were checked.
            var bytes = await File.ReadAllBytesAsync(jobFile);
            if (!JobMatches(bytes, expectedSha256))
                throw new InvalidDataException("The job file changed after Amethyst wrote it, so nothing was run.");
            var job = JsonSerializer.Deserialize<OperationJob>(bytes, Json.Options)
                      ?? throw new InvalidDataException("Empty job");
            if (job.DataRoot != null) AppPaths.OverrideDataRoot(job.DataRoot);
            Log.Info($"Worker started: {job.Title}");
            // Off the UI thread, as in the in-process path: job code that blocks on async work (playbook rollback's
            // schtasks calls) would otherwise deadlock waiting for the thread it is blocking.
            var progress = new JobProgress.FileWriter(jobFile.Replace(".job.json", ".progress.json"));
            var result = await Task.Run(() => JobRunner.RunAsync(job, progress: progress));
            Json.Save(resultFile, result);
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("Worker failed", ex);
            try { Json.Save(resultFile, new JobResult { Error = ex.Message }); } catch { /* nothing more to do */ }
            return 1;
        }
    }

    /// <summary>Removes what a crash left in the jobs folder. A job of today may still be running.</summary>
    public static void CleanJobs()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(AppPaths.Jobs))
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)) TryDelete(f);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Old job files: " + ex.Message); }
    }

    internal static string JobHash(byte[] bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));

    /// <summary>True only when a hash was given and the bytes match it.</summary>
    internal static bool JobMatches(byte[] bytes, string? expectedSha256) =>
        expectedSha256 != null && string.Equals(JobHash(bytes), expectedSha256, StringComparison.OrdinalIgnoreCase);

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }
}

/// <summary>
/// How far a job has got. Total is 0 while the amount of work isn't known yet (show an indeterminate bar).
/// </summary>
public sealed record JobProgress(int Done, int Total, string? Step)
{
    public double Fraction => Total <= 0 ? 0 : Math.Clamp((double)Done / Total, 0, 1);

    /// <summary>Reads the worker's progress file; null if it isn't there yet or is being replaced.</summary>
    public static JobProgress? TryRead(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<JobProgress>(File.ReadAllText(path), Json.Options) : null; }
        catch { return null; }
    }

    /// <summary>Used by the elevated worker: writes progress to a file the app polls, at most a few times a second.</summary>
    public sealed class FileWriter(string path) : IProgress<JobProgress>
    {
        private long _lastWrite;

        public void Report(JobProgress value)
        {
            var now = Environment.TickCount64;
            if (value.Total > 0 && value.Done < value.Total && now - _lastWrite < 150) return;
            _lastWrite = now;
            try { Json.Save(path, value, durable: false); } catch { /* progress is cosmetic */ }
        }
    }
}
