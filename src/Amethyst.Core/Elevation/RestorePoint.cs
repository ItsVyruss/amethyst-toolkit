using System.Management;
using Amethyst.Core.Infrastructure;
using Microsoft.Win32;

namespace Amethyst.Core.Elevation;

public sealed record RestorePointResult(bool Created, string Message);

/// <summary>
/// Creates a System Restore point through WMI (requires administrator rights). Windows silently skips
/// creation if another point was made in the last 24 hours, so the frequency limit is lifted for the call
/// and restored afterwards, and the result is judged by whether a new restore point actually exists: some Windows builds report an
/// error (such as "Invalid parameter") for a point they did create, and occasionally success for one they didn't.
/// </summary>
public static class RestorePoint
{
    private const string FrequencyKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
    private const string FrequencyValue = "SystemRestorePointCreationFrequency";

    public static RestorePointResult Create(string description)
    {
        ReadOnlySession.Guard("create restore points");
        if (!Admin.IsElevated) return new(false, "Creating a restore point needs administrator rights.");
        object? previous = null;
        RegistryKey? key = null;
        try
        {
            key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(FrequencyKey, writable: true);
            previous = key?.GetValue(FrequencyValue);
            key?.SetValue(FrequencyValue, 0, RegistryValueKind.DWord);

            // On some PCs and virtual machines Windows never answers. Stop waiting after Timeout so the job can
            // go on (the caller asks whether to continue without one); the call keeps running in the background.
            var work = Task.Run(() => CreateCore(description));
            if (!work.Wait(Timeout))
            {
                Log.Warn($"Restore point: no answer from Windows after {Timeout.TotalMinutes:0} minutes, stopped waiting");
                return new(false, $"Windows didn't finish creating a restore point within {Timeout.TotalMinutes:0} minutes, so Amethyst stopped waiting. System Restore may be unavailable on this PC (common on virtual machines).");
            }
            return work.Result;
        }
        catch (Exception ex)
        {
            Log.Error("Restore point failed", ex);
            return new(false, "Could not create a restore point: " + (ex is AggregateException { InnerException: { } inner } ? inner.Message : ex.Message));
        }
        finally
        {
            try
            {
                if (key != null)
                {
                    if (previous == null) key.DeleteValue(FrequencyValue, false);
                    else key.SetValue(FrequencyValue, previous, RegistryValueKind.DWord);
                }
            }
            catch (Exception ex) { Log.Error("Could not restore restore-point frequency setting", ex); }
            key?.Dispose();
        }
    }

    /// <summary>How long to wait for Windows to create a restore point.</summary>
    public static TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(2);

    private static RestorePointResult CreateCore(string description)
    {
        var started = DateTime.Now;
        var before = Points();
        var name = description.Length > 64 ? description[..64] : description;
        uint? code = null;
        Exception? error = null;
        try
        {
            using var cls = new ManagementClass(new ManagementScope(@"\\.\root\default"), new ManagementPath("SystemRestore"), null);
            using var input = cls.GetMethodParameters("CreateRestorePoint");
            input["Description"] = name;
            input["RestorePointType"] = 12u; // MODIFY_SETTINGS
            input["EventType"] = 100u;       // BEGIN_SYSTEM_CHANGE
            using var output = cls.InvokeMethod("CreateRestorePoint", input, null);
            code = Convert.ToUInt32(output?["ReturnValue"] ?? 1u);
        }
        catch (Exception ex)
        {
            // Some Windows builds report an error (e.g. "Invalid parameter") even though the point was made,
            // so the outcome is decided by what's actually there, below.
            error = ex;
            Log.Warn($"CreateRestorePoint reported: {ex.Message} (0x{ex.HResult:X8})");
        }

        if (code == 1058)
            return new(false, "System Protection is turned off for the system drive, so Windows cannot create restore points.");
        if (Appeared(before, name, started)) // the point exists: that's success, whatever WMI said
        {
            if (error != null || code != 0) Log.Info($"Restore point exists despite WMI reporting {(error?.Message ?? "error " + code)}");
            Log.Info($"Restore point created: {name}");
            return new(true, "Restore point created.");
        }
        if (error != null) return new(false, "Could not create a restore point: " + error.Message.Trim());
        if (code != 0) return new(false, $"Windows refused to create a restore point (error {code}). System Protection may be turned off.");
        return before == null
            ? new(true, "Restore point requested. Windows didn't let Amethyst list restore points to confirm it.")
            : new(false, "Windows reported success but no new restore point appeared. System Protection may be off or out of space.");
    }

    private sealed record Point(uint Sequence, string Description, DateTime? Created);

    /// <summary>
    /// Whether a new restore point is there: one with a sequence number not seen before, preferably with our
    /// description. Windows can take a moment to list it, so this looks a few times.
    /// </summary>
    private static bool Appeared(List<Point>? before, string description, DateTime started)
    {
        if (before == null) return false;
        var known = before.Select(p => p.Sequence).ToHashSet();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var now = Points();
            if (now == null) return false;
            var fresh = now.Where(p => !known.Contains(p.Sequence)).ToList();
            if (fresh.Any(p => p.Description == description || p.Created is null || p.Created >= started.AddMinutes(-2))) return true;
            Thread.Sleep(1000);
        }
        return false;
    }

    private static List<Point>? Points()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\default", "SELECT SequenceNumber, Description, CreationTime FROM SystemRestore");
            return searcher.Get().Cast<ManagementObject>().Select(o =>
            {
                using (o)
                {
                    DateTime? created = null;
                    try { if (o["CreationTime"] is string t) created = ManagementDateTimeConverter.ToDateTime(t); } catch { }
                    return new Point(Convert.ToUInt32(o["SequenceNumber"]), o["Description"] as string ?? "", created);
                }
            }).ToList();
        }
        catch { return null; }
    }
}
