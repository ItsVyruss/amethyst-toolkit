using Amethyst.Core.Infrastructure;
using Amethyst.Core.Registry;

namespace Amethyst.Core.Tweaks;

/// <summary>
/// Reads, applies and undoes tweaks. Every apply is verified by reading the registry back: a tweak is only
/// reported as applied when its values are actually in place.
/// </summary>
public sealed class TweakEngine
{
    private readonly RegistryAccess _registry;

    public TweakEngine(RegistryAccess? registry = null) => _registry = registry ?? new RegistryAccess();

    public TweakState Evaluate(Tweak tweak)
    {
        if (tweak.Kind == TweakKind.Action) return TweakState.NotApplied;
        if (tweak.MinBuild > 0 && WindowsVersion.Build < tweak.MinBuild)
            return new TweakState(TweakStatus.Unavailable, $"Needs Windows build {tweak.MinBuild} or newer");
        if (tweak.MaxBuild > 0 && WindowsVersion.Build > tweak.MaxBuild)
            return new TweakState(TweakStatus.Unavailable, $"Not available after Windows build {tweak.MaxBuild}");
        try
        {
            int matched = 0, total = 0;
            foreach (var change in tweak.AllRegistryChanges())
            {
                if (change.RequireKey && !_registry.KeyExists(change.Path))
                    return new TweakState(TweakStatus.Unavailable, $"Not present on this PC ({change.Path})");
                total++;
                if (Matches(change)) matched++;
            }
            if (total == 0) return TweakState.NotApplied;
            return matched == total ? TweakState.Applied
                : matched == 0 ? TweakState.NotApplied
                : new TweakState(TweakStatus.Partial, $"{matched} of {total} values set");
        }
        catch (Exception ex)
        {
            Log.Error($"Evaluate {tweak.Id}", ex);
            return new TweakState(TweakStatus.Error, ex.Message);
        }
    }

    private bool Matches(RegistryChange change)
    {
        var current = _registry.Read(change.Path, change.Name);
        if (change.Delete) return !current.Existed;
        if (!current.Existed) return false;
        // A value of the wrong type does not count as applied.
        if (!string.Equals(current.Kind, RegistryAccess.KindToText(RegistryAccess.TextToKind(change.Type)), StringComparison.OrdinalIgnoreCase))
            return false;
        if (change.HigherCounts && change.Type == "dword")
            return RegistryAccess.ParseUInt32(current.Data!) >= RegistryAccess.ParseUInt32(change.Value!);
        return RegistryAccess.SameData(change.Type, current.Data, change.Value);
    }

    public TweakResult Apply(Tweak tweak)
    {
        if (tweak.Retired)
            return new(tweak.Id, tweak.Name, false, "This tweak was removed from Amethyst and can only be undone. " + tweak.RetiredReason);
        var before = Evaluate(tweak);
        if (before.Status == TweakStatus.Unavailable) return new(tweak.Id, tweak.Name, false, before.Reason ?? "Unavailable");
        var changes = tweak.AllRegistryChanges().ToList();
        List<RegistrySnapshot> captured;
        bool stored;
        try
        {
            // The originals are on disk before the first value changes. A crash or power cut in between then leaves a
            // backup too many, which is harmless, and never a changed value without one.
            captured = changes.Select(c => _registry.Capture(c.Path, c.Name)).ToList();
            stored = captured.Count > 0 && BackupStore.AddIfMissing(tweak.Id, new TweakBackup
            {
                Captured = DateTime.Now, Values = captured, AppVersion = AppInfo.Version, WindowsBuild = WindowsVersion.Build,
                Intended = changes.Select(c => c.ToString()).ToList(),
            });
        }
        catch (Exception ex)
        {
            Log.Error($"Apply {tweak.Id}: the original values couldn't be backed up", ex);
            return new(tweak.Id, tweak.Name, false, "Nothing was changed, because the original values couldn't be backed up. " + Friendly(ex));
        }
        var written = 0;
        try
        {
            foreach (var change in changes)
            {
                if (change.Delete) _registry.Delete(change.Path, change.Name);
                else _registry.Write(change.Path, change.Name, change.Type, change.Value!);
                written++;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Apply {tweak.Id} failed, rolling back {written} value(s)", ex);
            var back = true;
            // The one that failed too: its key may have been made before Windows refused the value.
            foreach (var snap in Enumerable.Reverse(captured.Take(written + 1)))
            {
                try { if (!Holds(snap) || snap.CreatedKey != null) _registry.Restore(snap); }
                catch (Exception rex) { back = false; Log.Error("Rollback failed", rex); }
            }
            // Everything is as it was, so there is nothing to undo later. Otherwise the backup stays for another try.
            if (stored && back) BackupStore.Remove(tweak.Id);
            return new(tweak.Id, tweak.Name, false, Friendly(ex) + (back ? "" : " Some values couldn't be put back; use Undo to try again."));
        }

        var after = Evaluate(tweak);
        return after.Status == TweakStatus.Applied
            ? new(tweak.Id, tweak.Name, true, "Applied")
            : new(tweak.Id, tweak.Name, false, $"Values did not stick ({after.Status}{(after.Reason == null ? "" : ": " + after.Reason)})");
    }

    /// <summary>Restores the captured original values; without a backup, falls back to the Windows defaults.</summary>
    public TweakResult Undo(Tweak tweak)
    {
        try
        {
            var backup = BackupStore.Get(tweak.Id);
            string how;
            if (backup != null)
            {
                foreach (var snap in Enumerable.Reverse(backup.Values)) _registry.Restore(snap);
                // Judge the undo by whether the captured originals are back, not by the tweak's state: when the
                // originals already matched the tweak, the correct result of undo is that it still looks applied.
                // A value captured more than once (listed twice in a tweak) is judged by its first, true original.
                var notRestored = backup.Values
                    .GroupBy(s => (s.Path.ToUpperInvariant(), s.Name.ToUpperInvariant())).Select(g => g.First())
                    .Where(s => !Holds(s)).Select(s => $"{s.Path}\\{s.Name}").ToList();
                if (notRestored.Count > 0)
                    return new(tweak.Id, tweak.Name, false, $"Could not restore {string.Join(", ", notRestored)}. The backup was kept, so you can try again.");
                BackupStore.Remove(tweak.Id);
                var stillApplied = Evaluate(tweak).Status == TweakStatus.Applied;
                return new(tweak.Id, tweak.Name, true, "Restored the values captured on " + backup.Captured.ToString("g")
                    + (stillApplied ? ". They already matched this tweak, so it still shows as applied." : ""));
            }
            else
            {
                foreach (var change in tweak.AllRegistryChanges())
                {
                    if (change.RequireKey && !_registry.KeyExists(change.Path)) continue;
                    if (change.Default == null) _registry.Delete(change.Path, change.Name);
                    else _registry.Write(change.Path, change.Name, change.Type, change.Default);
                    if (change.RemoveKeyIfEmpty != null) _registry.DeleteKeyIfEmpty(change.RemoveKeyIfEmpty);
                }
                how = "Restored Windows defaults (no backup was captured)";
            }
            var after = Evaluate(tweak);
            return after.Status is TweakStatus.NotApplied or TweakStatus.Partial
                ? new(tweak.Id, tweak.Name, true, how)
                : new(tweak.Id, tweak.Name, false, $"Still {after.Status} after undo");
        }
        catch (Exception ex)
        {
            Log.Error($"Undo {tweak.Id}", ex);
            return new(tweak.Id, tweak.Name, false, Friendly(ex));
        }
    }

    /// <summary>Whether the registry holds a captured value again (or its absence).</summary>
    private bool Holds(RegistrySnapshot snap)
    {
        var now = _registry.Read(snap.Path, snap.Name);
        if (!snap.Existed) return !now.Existed;
        return now.Existed
               && string.Equals(now.Kind, snap.Kind, StringComparison.OrdinalIgnoreCase)
               && (snap.Kind is "dword" or "qword" or "binary" or "none" or "string" or "expandString" or "multiString"
                   ? RegistryAccess.SameData(snap.Kind!, now.Data, snap.Data)
                   : now.Data == snap.Data);
    }

    public async Task<TweakResult> RunActionAsync(Tweak tweak, CancellationToken ct = default)
    {
        var messages = new List<string>();
        foreach (var step in tweak.Steps)
        {
            try
            {
                if (step.Builtin != null)
                {
                    messages.Add(await Maintenance.RunBuiltinAsync(step.Builtin, ct));
                    continue;
                }
                var timeout = TimeSpan.FromMinutes(step.TimeoutMinutes);
                var result = step.Exe != null
                    ? await ProcessRunner.RunAsync(Environment.ExpandEnvironmentVariables(step.Exe), step.Args ?? "", timeout, ct: ct)
                    : await ProcessRunner.PowerShellAsync(step.PowerShell!, timeout, ct);
                if (result.TimedOut) return new(tweak.Id, tweak.Name, false, $"Timed out: {step.Describe()}");
                if (!step.SuccessCodes.Contains(result.ExitCode))
                    return new(tweak.Id, tweak.Name, false, $"{step.Describe()} exited with code {result.ExitCode}. {Tail(result.Combined)}");
                messages.Add(Tail(result.Output));
                // ERROR_SUCCESS_REBOOT_REQUIRED, e.g. from DISM: it worked, and Windows needs a restart to finish.
                if (result.ExitCode == 3010) messages.Add("Restart Windows to finish.");
            }
            catch (Exception ex)
            {
                Log.Error($"Action {tweak.Id}", ex);
                return new(tweak.Id, tweak.Name, false, Friendly(ex));
            }
        }
        var summary = string.Join(" ", messages.Where(m => !string.IsNullOrWhiteSpace(m)));
        return new(tweak.Id, tweak.Name, true, string.IsNullOrWhiteSpace(summary) ? "Completed" : summary);
    }

    internal static string Tail(string text)
    {
        // sfc writes UTF-16 when its output is redirected; read as UTF-8 that leaves a NUL after every character.
        var lines = text.Replace("\0", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(" ", lines.TakeLast(2));
    }

    public static string Friendly(Exception ex) => ex switch
    {
        UnauthorizedAccessException or System.Security.SecurityException => "Access denied. This change needs administrator rights, or Windows protects this value.",
        _ => ex.Message,
    };
}
