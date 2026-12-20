using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Network;

/// <summary>
/// The system side of network changes, behind an interface so the apply, verify and rollback logic can be tested
/// without touching a real adapter.
/// </summary>
public interface INetworkSystem
{
    Task<NetworkSnapshot> ReadAsync(CancellationToken ct);

    /// <summary>Sets several properties on one adapter, then restarts it once. Returns an error per keyword (null when it worked).</summary>
    Task<Dictionary<string, string?>> SetAdapterPropertiesAsync(NetAdapterInfo adapter, IReadOnlyList<(string Keyword, string Value)> values, CancellationToken ct);

    Task SetTcpGlobalAsync(string key, string value, CancellationToken ct);
    Task SetOffloadGlobalAsync(string key, string value, CancellationToken ct);
    Task SetDnsAsync(NetAdapterInfo adapter, DnsConfig config, CancellationToken ct);
    Task SetConnectionCategoryAsync(NetAdapterInfo adapter, string category, CancellationToken ct);
    Task SetIpv6BindingAsync(NetAdapterInfo adapter, bool enabled, CancellationToken ct);
    Task SetWifiPowerSavingAsync(bool ac, uint value, CancellationToken ct);
    Task SetPowerOffAsync(NetAdapterInfo adapter, bool allowed, CancellationToken ct);
}

/// <summary>
/// Applies a list of changes safely: re-reads the real state, checks every change against it, records the original
/// value before anything is written, applies, reads everything back and reports only what Windows actually kept.
/// </summary>
public static class NetworkApplier
{
    public static async Task<NetRun> ApplyAsync(INetworkSystem sys, NetRunKind kind, string title, IReadOnlyList<NetChange> changes,
        IProgress<JobProgress>? progress = null, CancellationToken ct = default)
    {
        var run = NetworkBackupStore.NewRun(kind, title);
        progress?.Report(new JobProgress(0, 0, "Reading the current network settings…"));
        var before = await sys.ReadAsync(ct);
        NetworkBackupStore.EnsureBaseline(before);

        // 1. Record every change with the value it really has now, before writing anything.
        var work = new List<(NetChange Change, NetChangeRecord Entry, NetAdapterInfo? Adapter)>();
        foreach (var c in changes)
        {
            var adapter = c.Target.AdapterGuid == null ? null : before.Find(c.Target.AdapterGuid);
            var current = NetValues.Read(before, c.Target);
            var entry = new NetChangeRecord
            {
                Target = c.Target,
                Title = c.Title.Length > 0 ? c.Title : NetValues.Title(before, c.Target),
                AdapterName = adapter?.Name ?? c.AdapterName,
                AdapterDescription = adapter?.Description ?? c.AdapterDescription,
                OriginalValue = current,
                OriginalDisplay = NetValues.Display(before, c.Target, current),
                NewValue = c.To,
                NewDisplay = NetValues.Display(before, c.Target, c.To),
                RevertsRunId = c.RevertsRunId,
                RevertsEntryId = c.RevertsEntryId,
            };
            run.Entries.Add(entry);
            if (NetValues.Validate(c, before) is { } reason)
            {
                entry.Status = adapter == null && c.Target.AdapterGuid != null || current == null ? NetEntryStatus.Unsupported : NetEntryStatus.Failed;
                entry.Message = reason;
                continue;
            }
            if (string.Equals(current, c.To, StringComparison.OrdinalIgnoreCase))
            {
                entry.Status = NetEntryStatus.AlreadySet;
                entry.Message = "Already set; nothing changed.";
                continue;
            }
            work.Add((c, entry, adapter));
        }
        NetworkBackupStore.Save(run);

        // 2. Apply. Adapter properties are grouped per adapter so each adapter restarts only once. Errors are noted, not
        // final: a script can fail after a value was written (the restart, say), so the read-back below decides.
        var errors = new Dictionary<NetChangeRecord, string>();
        var done = 0;
        var total = work.Count;
        foreach (var group in work.Where(w => w.Change.Target.Kind == NetSettingKind.AdapterProperty).GroupBy(w => w.Adapter!.Guid))
        {
            var adapter = group.First().Adapter!;
            progress?.Report(new JobProgress(done, total, $"Changing {adapter.Name} (the adapter restarts, so the connection drops for a few seconds)…"));
            try
            {
                var result = await sys.SetAdapterPropertiesAsync(adapter, group.Select(w => (w.Change.Target.Key, w.Change.To)).ToList(), ct);
                foreach (var w in group)
                    if (result.GetValueOrDefault(w.Change.Target.Key) is { } err) errors[w.Entry] = err;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                foreach (var w in group) errors[w.Entry] = ex.Message;
            }
            done += group.Count();
        }
        foreach (var w in work.Where(w => w.Change.Target.Kind != NetSettingKind.AdapterProperty))
        {
            progress?.Report(new JobProgress(done, total, $"{w.Entry.Title}…"));
            try { await ApplyOneAsync(sys, w.Change, w.Adapter, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { errors[w.Entry] = ex.Message; }
            done++;
        }

        // 3. Verify by reading everything back. Only what Windows reports decides the outcome.
        progress?.Report(new JobProgress(total, total, "Checking what Windows kept…"));
        NetworkSnapshot? after = null;
        try { after = await sys.ReadAsync(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn("Network verify read failed: " + ex.Message); }
        foreach (var (c, entry, _) in work)
        {
            var error = errors.GetValueOrDefault(entry);
            if (after == null)
            {
                // Can't confirm either way. Without an error, record it as applied so it can still be undone.
                if (error != null) Fail(entry, error);
                else { entry.Status = NetEntryStatus.Applied; entry.Message = "Applied, but the settings could not be read back to confirm."; }
                continue;
            }
            var now = NetValues.Read(after, c.Target, entry.AdapterDescription);
            if (string.Equals(now, c.To, StringComparison.OrdinalIgnoreCase))
            {
                entry.Status = NetEntryStatus.Applied;
                entry.Message = error == null ? null : "In place, but Windows also reported: " + error.Trim();
            }
            else if (string.Equals(now, entry.OriginalValue, StringComparison.OrdinalIgnoreCase))
                Fail(entry, error ?? $"Windows did not keep the change; it still reads {NetValues.Display(after, c.Target, now)}.");
            else
            {
                // Something changed, but not to what was asked: record it as applied so it can be rolled back.
                entry.Status = NetEntryStatus.Applied;
                entry.Message = $"Windows now reports {NetValues.Display(after, c.Target, now)} instead of {entry.NewDisplay}." + (error == null ? "" : " " + error.Trim());
            }
        }
        run.Finished = DateTime.Now;
        NetworkBackupStore.Save(run);
        Log.Info($"Network run {run.Id} '{title}': {run.AppliedCount} applied, {run.Entries.Count(e => e.Status == NetEntryStatus.Failed)} failed, {run.Entries.Count(e => e.Status == NetEntryStatus.Unsupported)} unsupported");
        return run;
    }

    private static void Fail(NetChangeRecord e, string message)
    {
        e.Status = NetEntryStatus.Failed;
        e.Message = message.Trim();
    }

    private static Task ApplyOneAsync(INetworkSystem sys, NetChange c, NetAdapterInfo? a, CancellationToken ct) => c.Target.Kind switch
    {
        NetSettingKind.TcpGlobal => sys.SetTcpGlobalAsync(c.Target.Key, c.To, ct),
        NetSettingKind.OffloadGlobal => sys.SetOffloadGlobalAsync(c.Target.Key, c.To, ct),
        NetSettingKind.Dns => sys.SetDnsAsync(a!, DnsConfig.Parse(c.To), ct),
        NetSettingKind.ConnectionProfile => sys.SetConnectionCategoryAsync(a!, c.To, ct),
        NetSettingKind.Ipv6Binding => sys.SetIpv6BindingAsync(a!, c.To == "Enabled", ct),
        NetSettingKind.WifiPowerSaving => sys.SetWifiPowerSavingAsync(c.Target.Key == "ac", uint.Parse(c.To, System.Globalization.CultureInfo.InvariantCulture), ct),
        NetSettingKind.PowerOff => sys.SetPowerOffAsync(a!, c.To == "Enabled", ct),
        _ => throw new InvalidOperationException("Unknown setting kind."),
    };

    /// <summary>Turns a run into the job results shown in the app's results dialog.</summary>
    public static IEnumerable<Tweaks.TweakResult> Results(NetRun run) => run.Entries.Select(e => new Tweaks.TweakResult(
        e.Id,
        (e.AdapterName.Length > 0 ? e.AdapterName + ": " : "") + e.Title,
        e.Status is NetEntryStatus.Applied or NetEntryStatus.AlreadySet,
        e.Status switch
        {
            NetEntryStatus.Applied => $"{e.OriginalDisplay} → {e.NewDisplay}" + (e.Message != null ? $" ({e.Message})" : ""),
            NetEntryStatus.AlreadySet => $"already {e.NewDisplay}",
            NetEntryStatus.Unsupported => "Not supported here: " + e.Message,
            _ => e.Message ?? "Failed",
        }));
}
