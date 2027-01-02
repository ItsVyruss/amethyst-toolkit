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
    /// <summary>How many settings that read had, to notice an incomplete export.</summary>
    public int? ExpectedSettings { get; set; }
    /// <summary>Settings the changes depend on, by key, with the value they had. Nothing is written if one is different now.</summary>
    public Dictionary<string, string> Watch { get; set; } = [];
    /// <summary>Does everything up to the import, and then stops. Only reads.</summary>
    public bool DryRun { get; set; }
    public string Source { get; set; } = "";
}

/// <summary>
/// The steps that need administrator rights (SCEWIN loads a kernel driver), run by the elevated worker.
/// "Written" only ever means SCEWIN's own re-export shows the new value in NVRAM. Whether the firmware uses it
/// is only known after a restart, when <see cref="ReadAsync"/> with ConfirmRunId reads the settings again.
/// </summary>
public static class BiosOperations
{
    /// <summary>Whether the firmware is one SCEWIN is made for. Asked again here, whatever the page already checked.</summary>
    internal static Func<bool> SupportedFirmware { get; set; } = () => BiosHardware.Current.IsAmi;

    /// <summary>One at a time, across the app, its elevated worker and a second copy of Amethyst.</summary>
    private static FileStream Exclusive()
    {
        try { return new FileStream(Path.Combine(BiosStore.Root, "busy.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new InvalidOperationException("Amethyst is already reading or writing the BIOS settings. Wait until that has finished.", ex); }
    }

    public static async Task<JobResult> ReadAsync(BiosReadJob job, CancellationToken ct = default)
    {
        using var only = Exclusive();
        var result = new JobResult();
        var file = Path.Combine(BiosStore.TempDir, Guid.NewGuid().ToString("N")[..8] + ".txt");
        try
        {
            var (script, warnings) = await ExportAsync(job.ScewinPath, file, job.ConfirmRunId != null ? "confirm" : job.SaveBackup ? "backup" : "read", ct);
            BiosStore.SetCurrent(file);
            result.Results.Add(new TweakResult("bios-read", "Read BIOS settings", true, $"{script.Settings.Count} settings read" + (warnings.Count > 0 ? ". SCEWIN: " + string.Join("; ", warnings) : "")));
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

    /// <summary>
    /// The whole transaction: read again, compare with what was reviewed, back up, build and check the import, write it, read
    /// it back. Everything before the import can fail without the BIOS having been touched.
    /// </summary>
    public static async Task<JobResult> ApplyAsync(BiosApplyJob job, CancellationToken ct = default)
    {
        using var only = Exclusive();
        var record = new BiosApplyRecord
        {
            Id = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..4], Started = DateTime.Now, Source = job.Source,
            Changes = job.Changes.Where(c => c.Include).Select(c => new BiosChangeResult { Change = c, Status = BiosChangeStatus.Pending }).ToList(),
        };
        var result = new JobResult { Data = job.DryRun ? null : record.Id };
        var before = Path.Combine(BiosStore.TempDir, record.Id + "-before.txt");
        var import = Path.Combine(BiosStore.TempDir, record.Id + "-import.txt");
        var after = Path.Combine(BiosStore.TempDir, record.Id + "-after.txt");
        var sent = false;
        try
        {
            if (record.Changes.Count == 0) throw new InvalidOperationException("No changes were selected.");

            // 1. Fresh read: the preview may be old, and the BIOS may have been updated since.
            var (current, warnings) = await ExportAsync(job.ScewinPath, before, job.DryRun ? "dry-run" : "apply-before", ct);
            if (BiosTransaction.Incomplete(current, job.ExpectedSettings) is { } why) throw new InvalidOperationException($"The BIOS settings couldn't be read reliably: {why}. Nothing was written.");
            if (warnings.FirstOrDefault(w => w.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase)) is { } error) throw new InvalidOperationException($"SCEWIN reported an error while reading: {error} Nothing was written.");
            BiosStore.SetCurrent(before);
            record.HiiCrc32 = current.HiiCrc32;
            record.Problems.AddRange(warnings);

            // 2. Is it still what was reviewed?
            if (job.ExpectedHiiCrc32 != null && !string.Equals(job.ExpectedHiiCrc32, current.HiiCrc32, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The BIOS setup layout has changed since the settings were read (was the BIOS updated?). Nothing was written. Read the settings again and review the changes.");
            if (BiosTransaction.Drift(current, record.Changes.Select(c => c.Change), job.Watch) is { Count: > 0 } drift)
                throw new InvalidOperationException($"The BIOS settings have changed since you reviewed them: {string.Join("; ", drift.Take(5))}. Nothing was written. Review the changes again.");

            // 3. Backup of exactly what was there. Read only, with its checksum on record.
            if (!job.DryRun) record.BackupId = BiosStore.AddBackup(before, "Before: " + job.Source, "auto").Id;

            // 4. The script to import: the fresh read with only the chosen settings changed, and proof that it is no more than that.
            foreach (var c in record.Changes.Where(c => !current.Clone().Apply(c.Change)))
            {
                c.Status = BiosChangeStatus.Missing;
                c.Detail = "Not found in the fresh read, or the new value no longer fits it";
            }
            if (record.Changes.All(c => c.Status == BiosChangeStatus.Missing)) throw new InvalidOperationException("None of the settings were found in the fresh read. Nothing was written.");
            var wanted = record.Changes.Where(c => c.Status == BiosChangeStatus.Pending).Select(c => c.Change).ToList();
            var plan = BiosTransaction.Plan(current, wanted);
            plan.Script.Save(import);
            // And once more from disk, which is what SCEWIN gets.
            BiosTransaction.Validate(current, File.ReadAllText(import, System.Text.Encoding.Latin1), wanted);
            if (job.DryRun)
            {
                result.Results.AddRange(record.Changes.Select(c => new TweakResult(c.Change.Key, c.Change.Name, c.Status == BiosChangeStatus.Pending, c.Status == BiosChangeStatus.Pending ? $"Would change from {c.Change.From} to {c.Change.To}" : c.Detail)));
                result.Results.Add(new TweakResult("bios-dry-run", "Dry run", true, $"Nothing was written. {plan.Lines.Count} of {current.ToText().Split('\n').Length:N0} lines in the import file would differ from your current settings."));
                return result;
            }
            // On record, with its backup, before anything is written: should Windows go down now, the page still shows it.
            record.Finished = DateTime.Now;
            record.Error = "Interrupted: Amethyst or Windows stopped while the changes were being written, so it isn't known which are in place. Read the settings again to see. The backup from before is kept.";
            BiosStore.Save(record);
            record.Error = null;

            // 5. Import. From here on a cancel is ignored: stopping halfway through a write is the worst outcome of all.
            ct.ThrowIfCancellationRequested();
            sent = true;
            var run = await Scewin.Runner(job.ScewinPath, true, import, "apply-import", CancellationToken.None);
            record.ImportLog = run.LogPath;
            record.Problems.AddRange(run.Problems);
            record.ScewinSaidNotModified = run.NotModified;
            if (run.Result.TimedOut) record.Problems.Add("SCEWIN did not finish within 3 minutes and was stopped.");
            else if (run.Result.ExitCode != 0) record.Problems.Add($"SCEWIN ended with code {run.Result.ExitCode}, which usually means it reported an error.");

            // 6. Read back: the only evidence that counts.
            var (readBack, _) = await ExportAsync(job.ScewinPath, after, "apply-readback", CancellationToken.None);
            if (BiosTransaction.Incomplete(readBack, current.Settings.Count) is { } partial) throw new InvalidOperationException("The read-back wasn't reliable: " + partial + ".");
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
            // Refused changes are already listed above; what is left over is what nobody asked for.
            var refused = record.Changes.Where(c => c.Status == BiosChangeStatus.NotWritten).Select(c => c.Change.Name + ":").ToList();
            record.SideEffects = BiosTransaction.SideEffects(plan.Script, readBack).Where(l => !refused.Any(n => l.StartsWith(n, StringComparison.OrdinalIgnoreCase))).ToList();
        }
        catch (Exception ex)
        {
            record.Error = (ex is OperationCanceledException ? "Cancelled. Nothing was written." : TweakEngine.Friendly(ex))
                           + (sent ? " The changes had already been sent to the BIOS, so they may be in place. Read the settings again to see. The backup from before is kept." : "");
            if (ex is not OperationCanceledException) Log.Error("BIOS apply", ex);
        }
        finally
        {
            record.Finished = DateTime.Now;
            if (!job.DryRun) BiosStore.Save(record);
            TryDelete(before); TryDelete(import); TryDelete(after);
        }

        if (job.DryRun) { result.Error = record.Error; return result; }
        var written = record.Count(BiosChangeStatus.Written);
        OperationHistory.Add("BIOS", $"Applied BIOS changes ({job.Source})",
            written == record.Changes.Count && record.Error == null ? OperationOutcome.Success : written > 0 ? OperationOutcome.Partial : OperationOutcome.Failed,
            record.Error ?? record.Headline);
        if (record.Error != null && written == 0) result.Error = record.Error;
        result.Results.AddRange(record.Changes.Select(c => new TweakResult(c.Change.Key, c.Change.Name, c.Status == BiosChangeStatus.Written, c.Detail)));
        return result;
    }

    /// <summary>Exports the settings. A file next to an error message isn't trusted; warnings are passed on.</summary>
    private static async Task<(NvramScript Script, List<string> Warnings)> ExportAsync(string exePath, string output, string label, CancellationToken ct)
    {
        if (!SupportedFirmware()) throw new InvalidOperationException("This PC's firmware isn't AMI Aptio, the only kind SCEWIN works with. SCEWIN was not run.");
        var run = await Scewin.Runner(exePath, false, output, label, ct);
        var error = run.Problems.FirstOrDefault(p => p.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase));
        if (!run.Exported || run.Result.TimedOut || (run.Result.ExitCode != 0 && error != null))
        {
            var why = run.Result.TimedOut ? "SCEWIN did not finish within 3 minutes." : error ?? run.Problems.FirstOrDefault() ?? $"SCEWIN exited with code {run.Result.ExitCode} without writing settings.";
            throw new InvalidOperationException($"Couldn't read the BIOS settings: {why} Log: {run.LogPath}");
        }
        var warnings = run.Problems.ToList();
        // No document says which codes mean success, so a code alone is reported and the content decides.
        if (run.Result.ExitCode != 0) warnings.Add($"ended with code {run.Result.ExitCode}");
        try { return (NvramScript.Load(output), warnings); }
        catch (InvalidDataException ex) { throw new InvalidOperationException($"Couldn't read the BIOS settings: {ex.Message} Log: {run.LogPath}"); }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("BIOS work file: " + ex.Message); }
    }
}
