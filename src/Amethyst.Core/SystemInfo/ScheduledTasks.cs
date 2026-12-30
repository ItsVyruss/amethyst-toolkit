using System.Runtime.InteropServices;
using System.Xml.Linq;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.SystemInfo;

public sealed record ScheduledTask(string Name, string Folder, bool Enabled, bool Running, string Triggers, string Runs, string Author, string About, DateTime? LastRun, int LastResult, DateTime? NextRun)
{
    /// <summary>Part of Windows, going by its folder.</summary>
    public bool IsWindows => Folder.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase);
}

/// <summary>What runs on a schedule, from the Task Scheduler service. Read-only: Task Scheduler makes changes.</summary>
public static class ScheduledTasks
{
    /// <summary>Tasks this user may see. Some belong to administrators only and are left out by Windows.</summary>
    public static List<ScheduledTask> List()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("The Task Scheduler isn't available.");
        dynamic service = Activator.CreateInstance(type)!;
        var list = new List<ScheduledTask>();
        try
        {
            service.Connect();
            Walk(service.GetFolder("\\"), list);
        }
        finally { Marshal.FinalReleaseComObject(service); }
        return list.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static void Walk(dynamic folder, List<ScheduledTask> list)
    {
        string path = folder.Path;
        foreach (dynamic t in folder.GetTasks(1)) // 1: hidden ones too
        {
            try
            {
                var (triggers, runs, author, about) = Parse((string)t.Xml);
                int state = t.State;
                list.Add(new((string)t.Name, path.EndsWith('\\') ? path : path + "\\", (bool)t.Enabled, state == 4, triggers, runs, author, about, Date((DateTime)t.LastRunTime), (int)t.LastTaskResult, Date((DateTime)t.NextRunTime)));
            }
            catch (Exception ex) { Log.Warn($"Scheduled task in {path}: {ex.Message}"); }
        }
        foreach (dynamic f in folder.GetFolders(0))
        {
            try { Walk(f, list); }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>"Never" is stored as 30 November 1999 or the zero date.</summary>
    private static DateTime? Date(DateTime d) => d.Year < 2000 ? null : d;

    internal static (string Triggers, string Runs, string Author, string About) Parse(string xml)
    {
        var root = XDocument.Parse(xml).Root!;
        var ns = root.Name.Namespace;
        // "$(@%SystemRoot%\x.dll,-1)" points into a resource file: not something to show.
        string Info(string name) => root.Element(ns + "RegistrationInfo")?.Element(ns + name)?.Value.Trim() is { Length: > 0 } v && !v.StartsWith("$(", StringComparison.Ordinal) ? v : "";
        var triggers = (root.Element(ns + "Triggers")?.Elements() ?? []).Select(t => t.Name.LocalName switch
        {
            "LogonTrigger" => "At sign-in", "BootTrigger" => "At startup", "IdleTrigger" => "When idle", "EventTrigger" => "On an event", "RegistrationTrigger" => "When created",
            "SessionStateChangeTrigger" => "On lock, unlock or connect", "TimeTrigger" => t.Element(ns + "Repetition") != null ? "Repeats" : "Once",
            "CalendarTrigger" => t.Element(ns + "ScheduleByDay") != null ? "Daily" : t.Element(ns + "ScheduleByWeek") != null ? "Weekly" : "Monthly",
            _ => "On a system event",
        }).Distinct().ToList();
        var runs = (root.Element(ns + "Actions")?.Elements() ?? []).Select(a => a.Name.LocalName == "Exec"
            ? $"{a.Element(ns + "Command")?.Value} {a.Element(ns + "Arguments")?.Value}".Trim() : "A Windows component").Distinct();
        return (triggers.Count == 0 ? "Only when started by a program" : string.Join(", ", triggers), string.Join("\n", runs), Info("Author"), Info("Description"));
    }

    /// <summary>The last result in words. Only codes with a settled meaning are translated.</summary>
    public static string Result(ScheduledTask t) => t.LastRun == null ? "Has not run" : t.LastResult switch
    {
        0 => "Finished", 0x41301 => "Running", 0x41303 => "Has not run", 0x41306 => "Stopped by a user or by its time limit", unchecked((int)0x80070002) => "Its program wasn't found (0x80070002)",
        unchecked((int)0x800710E0) => "Skipped: its conditions weren't met (0x800710E0)", _ => $"Returned 0x{t.LastResult:X}",
    };
}
