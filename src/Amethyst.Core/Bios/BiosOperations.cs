using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Bios;

/// <summary>Reads the BIOS settings with SCEWIN; can also save a backup or confirm an earlier apply after a restart.</summary>
public sealed class BiosReadJob : OperationJob
{
    public string ScewinPath { get; set; } = "";
    public bool SaveBackup { get; set; }
    public string BackupNote { get; set; } = "";
    public string? ConfirmRunId { get; set; }
}

/// <summary>Backs up, writes the given changes through SCEWIN, and reads them back.</summary>
public sealed class BiosApplyJob : OperationJob
{
    public string ScewinPath { get; set; } = "";
    /// <summary>HIICrc32 of the read the preview was based on; the apply stops if the BIOS layout has changed.</summary>
    public string? ExpectedHiiCrc32 { get; set; }
    public List<BiosChange> Changes { get; set; } = [];
    public bool Backup { get; set; } = true;
    public string Source { get; set; } = "";
}

/// <summary>
/// The steps that need administrator rights (SCEWIN loads a kernel driver), run by the elevated worker.
/// "Written" only ever means SCEWIN's own re-export shows the new value in NVRAM. Whether the firmware uses it
/// is only known after a restart, when <see cref="ReadAsync"/> with ConfirmRunId reads the settings again.
/// </summary>
public static class BiosOperations
{
    public static async Task<JobResult> ReadAsync(BiosReadJob job, CancellationToken ct = default)
    {
        var result = new JobResult();
        var file = Path.Combine(BiosStore.TempDir, Guid.NewGuid().ToString("N")[..8] + ".txt");
        try
        {
            var script = await ExportAsync(job.ScewinPath, file, job.ConfirmRunId != null ? "confirm" : job.SaveBackup ? "backup" : "read", ct);
            BiosStore.SetCurrent(file);
            result.Results.Add(new TweakResult("bios-read", "Read BIOS settings", true, $"{script.Settings.Count} settings read"));
            if (job.SaveBackup)
            {
                var info = BiosStore.AddBackup(file, job.BackupNote, "manual");
                result.Data = info.Id;
                result.Results.Add(new TweakResult("bios-backup", "Backup", true, $"Saved ({info.Count} settings)"));
                OperationHistory.Add("BIOS", "Backed up BIOS settings", OperationOutcome.Success, job.BackupNote);
            }
            if (job.ConfirmRunId != null) result.Results.AddRange(Confirm(job.ConfirmRunId, script));
        }
        finally { TryDelete(file); }
        return result;
    }

    private static List<TweakResult> Confirm(string runId, NvramScript now)
    {
        var record = BiosStore.Run(runId) ?? throw new InvalidOperationException("That apply record no longer exists.");
        var results = new List<TweakResult>();
        foreach (var c in record.Changes.Where(c => c.Status is BiosChangeStatus.Written or BiosChangeStatus.Confirmed or BiosChangeStatus.Reverted))
        {
            var kept = now.Holds(c.Change);
            c.Status = kept ? BiosChangeStatus.Confirmed : BiosChangeStatus.Reverted;
            c.Detail = kept ? "Still set after restart" : $"Now {now.Find(c.Change.Key)?.CurrentLabel ?? "missing"} after restart";
            results.Add(new TweakResult(c.Change.Key, c.Change.Name, kept, c.Detail));
        }
        record.ConfirmedAt = DateTime.Now;
        BiosStore.Save(record);
        OperationHistory.Add("BIOS", "Confirmed BIOS changes after restart", results.All(r => r.Success) ? OperationOutcome.Success : OperationOutcome.Partial, record.Headline);
        return results;
    }

    public static async Task<JobResult> ApplyAsync(BiosApplyJob job, CancellationToken ct = default)
    {
        var record = new BiosApplyRecord
        {
            Id = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..4], Started = DateTime.Now, Source = job.Source,
            Changes = job.Changes.Where(c => c.Include).Select(c => new BiosChangeResult { Change = c, Status = BiosChangeStatus.Pending }).ToList(),
        };
        var result = new JobResult { Data = record.Id };
        var before = Path.Combine(BiosStore.TempDir, record.Id + "-before.txt");
        var import = Path.Combine(BiosStore.TempDir, record.Id + "-import.txt");
        var after = Path.Combine(BiosStore.TempDir, record.Id + "-after.txt");
        try
        {
            if (record.Changes.Count == 0) throw new InvalidOperationException("No changes were selected.");

            // 1. Fresh read: the preview may be old, and the BIOS may have been updated since.
            var current = await ExportAsync(job.ScewinPath, before, "apply-before", ct);
            BiosStore.SetCurrent(before);
            record.HiiCrc32 = current.HiiCrc32;
            if (job.ExpectedHiiCrc32 != null && !string.Equals(job.ExpectedHiiCrc32, current.HiiCrc32, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The BIOS setup layout has changed since the settings were read (was the BIOS updated?). Nothing was written. Read the settings again and review the changes.");

            // 2. Backup of exactly what was there.
            if (job.Backup) record.BackupId = BiosStore.AddBackup(before, "Before: " + job.Source, "auto").Id;

            // 3. The script to import: the fresh read with only the chosen settings changed.
            var script = current.Clone();
            foreach (var c in record.Changes)
            {
                if (!script.Apply(c.Change)) { c.Status = BiosChangeStatus.Missing; c.Detail = "Not found in the fresh read, or the new value no longer fits it"; }
            }
            if (record.Changes.All(c => c.Status == BiosChangeStatus.Missing)) throw new InvalidOperationException("None of the settings were found in the fresh read. Nothing was written.");
            script.Save(import);
            // On record, with its backup, before anything is written: should Windows go down now, the page still shows it.
            record.Finished = DateTime.Now;
            record.Error = "Interrupted: Amethyst or Windows stopped while the changes were being written, so it isn't known which are in place. Read the settings again to see. The backup from before is kept.";
            BiosStore.Save(record);
            record.Error = null;

            // 4. Import.
            var run = await Scewin.RunAsync(job.ScewinPath, import: true, import, "apply-import", ct);
            record.ImportLog = run.LogPath;
            record.Problems = run.Problems;
            record.ScewinSaidNotModified = run.NotModified;
            if (run.Result.TimedOut) record.Problems.Add("SCEWIN did not finish within 3 minutes and was stopped.");

            // 5. Read back: the only evidence that counts.
            var readBack = await ExportAsync(job.ScewinPath, after, "apply-readback", ct);
            BiosStore.SetCurrent(after);
            foreach (var c in record.Changes.Where(c => c.Status == BiosChangeStatus.Pending))
            {
                if (readBack.Holds(c.Change)) { c.Status = BiosChangeStatus.Written; c.Detail = "Read back from NVRAM"; }
                else
                {
                    c.Status = BiosChangeStatus.NotWritten;
                    c.Detail = $"Still {readBack.Find(c.Change.Key)?.CurrentLabel ?? "unknown"}"
                               + (record.Problems.Any(p => p.Contains("protected", StringComparison.OrdinalIgnoreCase)) ? ": the BIOS protects this variable (see SCEWIN's warnings)" : "");
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            record.Error = TweakEngine.Friendly(ex);
            Log.Error("BIOS apply", ex);
        }
        finally
        {
            record.Finished = DateTime.Now;
            BiosStore.Save(record);
            TryDelete(before); TryDelete(import); TryDelete(after);
        }

        var written = record.Count(BiosChangeStatus.Written);
        OperationHistory.Add("BIOS", $"Applied BIOS changes ({job.Source})",
            written == record.Changes.Count && record.Error == null ? OperationOutcome.Success : written > 0 ? OperationOutcome.Partial : OperationOutcome.Failed,
            record.Error ?? record.Headline);
        if (record.Error != null && written == 0) result.Error = record.Error;
        result.Results.AddRange(record.Changes.Select(c => new TweakResult(c.Change.Key, c.Change.Name, c.Status == BiosChangeStatus.Written, c.Detail)));
        return result;
    }

    private static async Task<NvramScript> ExportAsync(string exePath, string output, string label, CancellationToken ct)
    {
        var run = await Scewin.RunAsync(exePath, import: false, output, label, ct);
        if (!run.Exported)
        {
            var why = run.Problems.FirstOrDefault() ?? (run.Result.TimedOut ? "SCEWIN did not finish within 3 minutes." : $"SCEWIN exited with code {run.Result.ExitCode} without writing settings.");
            throw new InvalidOperationException($"Couldn't read the BIOS settings: {why} Log: {run.LogPath}");
        }
        return NvramScript.Load(output);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("BIOS work file: " + ex.Message); }
    }
}
