using System.Management;
using Amethyst.Core.Infrastructure;
using Microsoft.Win32;

namespace Amethyst.Core.Elevation;

public sealed record RestorePointResult(bool Created, string Message);

/// <summary>
/// Creates a System Restore point through WMI (requires administrator rights). Windows silently skips
/// creation if another point was made in the last 24 hours, so the frequency limit is lifted for the call
/// and restored afterwards, and the result is verified by counting restore points.
/// </summary>
public static class RestorePoint
{
    private const string FrequencyKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
    private const string FrequencyValue = "SystemRestorePointCreationFrequency";

    public static RestorePointResult Create(string description)
    {
        if (!Admin.IsElevated) return new(false, "Creating a restore point needs administrator rights.");
        object? previous = null;
        RegistryKey? key = null;
        try
        {
            key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(FrequencyKey, writable: true);
            previous = key?.GetValue(FrequencyValue);
            key?.SetValue(FrequencyValue, 0, RegistryValueKind.DWord);

            var before = CountPoints();
            using var cls = new ManagementClass(new ManagementScope(@"\.\root\default"), new ManagementPath("SystemRestore"), null);
            using var input = cls.GetMethodParameters("CreateRestorePoint");
            input["Description"] = description.Length > 64 ? description[..64] : description;
            input["RestorePointType"] = 12u; // MODIFY_SETTINGS
            input["EventType"] = 100u;       // BEGIN_SYSTEM_CHANGE
            using var output = cls.InvokeMethod("CreateRestorePoint", input, null);
            var code = Convert.ToUInt32(output?["ReturnValue"] ?? 1u);
            if (code != 0)
                return new(false, code == 1058
                    ? "System Protection is turned off for the system drive, so Windows cannot create restore points."
                    : $"Windows refused to create a restore point (error {code}). System Protection may be turned off.");
            var after = CountPoints();
            if (before >= 0 && after >= 0 && after <= before)
                return new(false, "Windows reported success but no new restore point appeared. System Protection may be off or out of space.");
            Log.Info($"Restore point created: {description}");
            return new(true, "Restore point created.");
        }
        catch (Exception ex)
        {
            Log.Error("Restore point failed", ex);
            return new(false, "Could not create a restore point: " + ex.Message);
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

    private static int CountPoints()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\default", "SELECT SequenceNumber FROM SystemRestore");
            return searcher.Get().Count;
        }
        catch { return -1; }
    }
}
