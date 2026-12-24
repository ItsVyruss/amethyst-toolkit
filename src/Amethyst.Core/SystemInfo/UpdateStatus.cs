using System.Globalization;
using System.Runtime.InteropServices;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.SystemInfo;

public enum UpdateOutcome { Installed, InstalledWithErrors, Failed, Other }

public sealed record UpdateEvent(DateTime Date, string Title, UpdateOutcome Outcome, int Error);

/// <param name="PausedUntil">Null when updates aren't paused.</param>
public sealed record UpdateState(DateTime? LastCheck, DateTime? LastInstall, DateTime? PausedUntil, List<UpdateEvent> History);

/// <summary>What Windows Update did, from its own records on this PC. Looking never starts a check or a download.</summary>
public static class UpdateStatus
{
    public static UpdateState Read(int max = 40)
    {
        DateTime? check = null, install = null;
        var history = new List<UpdateEvent>();
        dynamic? auto = Create("Microsoft.Update.AutoUpdate"), session = Create("Microsoft.Update.Session");
        try
        {
            if (auto != null)
            {
                check = Utc(auto.Results.LastSearchSuccessDate as object);
                install = Utc(auto.Results.LastInstallationSuccessDate as object);
            }
            if (session != null)
            {
                dynamic searcher = session.CreateUpdateSearcher();
                int count = Math.Min(max, (int)searcher.GetTotalHistoryCount());
                if (count > 0)
                    foreach (dynamic h in searcher.QueryHistory(0, count))
                    {
                        if ((int)h.Operation != 1 || h.Title is not string { Length: > 0 } title) continue; // 1: installation
                        history.Add(new(Utc((object)h.Date) ?? default, title, Outcome((int)h.ResultCode), (int)h.HResult));
                    }
            }
        }
        finally
        {
            if (auto != null) Marshal.FinalReleaseComObject(auto);
            if (session != null) Marshal.FinalReleaseComObject(session);
        }
        return new(check, install, Paused(), history);
    }

    private static object? Create(string progId) => Type.GetTypeFromProgID(progId) is { } t ? Activator.CreateInstance(t) : null;

    /// <summary>Windows Update stores UTC without saying so.</summary>
    private static DateTime? Utc(object? d) => d is DateTime { Year: > 2000 } t ? DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime() : null;

    internal static UpdateOutcome Outcome(int code) => code switch { 2 => UpdateOutcome.Installed, 3 => UpdateOutcome.InstalledWithErrors, 4 or 5 => UpdateOutcome.Failed, _ => UpdateOutcome.Other };

    private static DateTime? Paused()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings");
            return ParsePause(k?.GetValue("PauseUpdatesExpiryTime") as string, DateTime.Now);
        }
        catch (Exception ex) { Log.Warn("Windows Update pause: " + ex.Message); return null; }
    }

    internal static DateTime? ParsePause(string? text, DateTime now) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) && d.LocalDateTime > now ? d.LocalDateTime : null;

    /// <summary>What a failed update's code means and what to try. Codes without a documented, common cause are shown as they are.</summary>
    public static string Explain(int error) => unchecked((uint)error) switch
    {
        0 => "Windows gave no error code.",
        0x80070070 => "There wasn't enough free space (0x80070070). Free some space, then try again.",
        0x80070020 => "Another program was using a file it needed (0x80070020). Restart and try again.",
        0x80070005 => "Windows was denied access to a file or setting (0x80070005). Restart and try again; if it stays, run Repair the Windows image.",
        0x800F0922 => "It couldn't finish, often because the recovery or system partition is too small or a VPN was on (0x800F0922).",
        0x800F081F or 0x80073712 or 0x800F0831 => $"Windows' own repair files are damaged or missing (0x{error:X8}). Run Repair the Windows image on the Repair page, then try again.",
        0x80240034 or 0x80246007 or 0x80248007 => $"The download was incomplete or damaged (0x{error:X8}). Clear the Windows Update download cache, then try again.",
        0x80072EE2 or 0x80072EFD or 0x80072EFE or 0x80072EE7 or 0x8024402C => $"Windows couldn't reach the update servers (0x{error:X8}). Check the connection, then try again.",
        0x8024200B or 0x80242016 => $"The update's installer failed or was interrupted (0x{error:X8}). Restart and try again.",
        0x80240017 => "The update doesn't apply to this PC (0x80240017).",
        _ => $"Error 0x{error:X8}. Searching for this code together with \"Windows Update\" usually finds the cause.",
    };
}
