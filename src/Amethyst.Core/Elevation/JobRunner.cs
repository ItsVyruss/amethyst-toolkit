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
    public static async Task<JobResult> RunAsync(OperationJob job, CancellationToken ct = default)
    {
        var result = new JobResult();
        try
        {
            if (job.CreateRestorePoint)
            {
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
                case PlaybookApplyJob p:
                {
                    var run = await new PlaybookExecutor(registry).ApplyAsync(p, ct);
                    result.Results.AddRange(run.Results);
                    result.Data = run.RunId;
                    break;
                }
                case PlaybookRollbackJob pr:
                    result.Results.AddRange(new PlaybookExecutor(registry).Rollback(pr.RunId));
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
    public static async Task<JobResult> RunAsync(OperationJob job, bool needsAdmin, CancellationToken ct = default)
    {
        job.UserSid ??= Admin.CurrentUserSid;
        job.DataRoot ??= AppPaths.DataRoot;
        if (!needsAdmin || Admin.IsElevated)
            return await Task.Run(() => JobRunner.RunAsync(job, ct), ct);

        var id = Guid.NewGuid().ToString("N");
        var jobFile = Path.Combine(AppPaths.Jobs, id + ".job.json");
        var resultFile = Path.Combine(AppPaths.Jobs, id + ".result.json");
        await File.WriteAllTextAsync(jobFile, JsonSerializer.Serialize(job, Json.Options), ct);
        try
        {
            var psi = new ProcessStartInfo(AppPaths.ExePath!, $"--worker \"{jobFile}\"")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            Process? process;
            try { process = Process.Start(psi); }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { throw new ElevationCancelledException(); }
            if (process == null) throw new InvalidOperationException("Could not start the elevated worker.");
            await process.WaitForExitAsync(ct);
            var result = Json.Load<JobResult>(resultFile);
            return result ?? new JobResult { Error = $"The elevated worker exited (code {process.ExitCode}) without a result. See the log for details." };
        }
        finally
        {
            TryDelete(jobFile);
            TryDelete(resultFile);
        }
    }

    /// <summary>Entry point for "--worker job.json" in the elevated copy of the app.</summary>
    public static async Task<int> WorkerMainAsync(string jobFile)
    {
        var resultFile = jobFile.Replace(".job.json", ".result.json");
        try
        {
            var job = JsonSerializer.Deserialize<OperationJob>(await File.ReadAllTextAsync(jobFile), Json.Options)
                      ?? throw new InvalidDataException("Empty job");
            if (job.DataRoot != null) AppPaths.OverrideDataRoot(job.DataRoot);
            Log.Info($"Worker started: {job.Title}");
            var result = await JobRunner.RunAsync(job);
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

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }
}
