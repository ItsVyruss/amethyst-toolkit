using System.Diagnostics;
using System.ServiceProcess;
using System.Xml.Linq;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Registry;
using Amethyst.Core.Startup;
using Microsoft.Win32;

namespace Amethyst.Core.Gpu;

/// <summary>An entry under Windows' Uninstall keys.</summary>
public sealed record InstalledProgram(string KeyPath, string KeyName, string DisplayName, string Publisher, string Version,
    string? UninstallString, string? QuietUninstallString, bool WindowsInstaller, bool SystemComponent)
{
    /// <summary>NVIDIA's installer names its keys "{GUID}_PackageId".</summary>
    public string? NvidiaPackageId => KeyName.StartsWith('{') && KeyName.Contains("}_") ? KeyName[(KeyName.IndexOf("}_", StringComparison.Ordinal) + 2)..] : null;
}

/// <summary>A scheduled task as read from "schtasks /query /xml".</summary>
public sealed record ScheduledTaskInfo(string Path, string Author, bool Enabled, string Command)
{
    public string Name => Path[(Path.LastIndexOf('\\') + 1)..];
}

/// <summary>
/// Finds the NVIDIA and AMD software on this PC and matches it against the catalogs. Read-only: it reads the
/// registry, the service list, the startup entries and folder sizes, and runs "schtasks /query /xml" once to list
/// scheduled tasks. Only components that are actually present are returned.
/// </summary>
public static class GpuScanner
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string Uninstall32Key = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    public static async Task<GpuScanResult> ScanAsync(RegistryAccess? registry = null, CancellationToken ct = default)
    {
        registry ??= new RegistryAccess();
        var problems = new List<string>();
        var adapters = GpuDetection.Adapters();
        var programs = Safe(InstalledPrograms, [], "installed programs", problems);
        var tasks = await TasksAsync(problems, ct);
        var startup = Safe(StartupManager.List, [], "startup entries", problems);
        var processes = Safe(() => Process.GetProcesses().Select(p => { using (p) return p.ProcessName; }).ToHashSet(StringComparer.OrdinalIgnoreCase), [], "running programs", problems);

        var installs = new List<GpuInstallation>();
        foreach (var vendor in new[] { GpuVendor.Nvidia, GpuVendor.Amd })
        {
            var vendorPrograms = programs.Where(p => BelongsTo(p, vendor)).ToList();
            var vendorAdapters = adapters.Where(a => a.Vendor == vendor).ToList();
            if (vendorAdapters.Count == 0 && vendorPrograms.Count == 0) continue;
            var components = new List<GpuComponent>();
            foreach (var rule in GpuCatalog.For(vendor))
            {
                try
                {
                    var c = Match(rule, vendorPrograms, tasks, startup, processes, registry);
                    if (c != null) components.Add(c);
                }
                catch (Exception ex) { problems.Add($"{rule.Name}: {ex.Message}"); }
            }
            components.AddRange(Unclassified(vendor, vendorPrograms, tasks, startup, components));
            installs.Add(new GpuInstallation { Vendor = vendor, Adapters = vendorAdapters, Components = components });
        }
        return new GpuScanResult { Adapters = adapters, Installations = installs, Problems = problems };
    }

    // ---------- Matching ----------

    private static GpuComponent? Match(ComponentRule rule, List<InstalledProgram> programs, List<ScheduledTaskInfo> tasks,
        List<StartupEntry> startup, HashSet<string> processes, RegistryAccess registry)
    {
        var running = rule.Processes.Any(processes.Contains);
        switch (rule.Kind)
        {
            case ComponentKind.Software:
            {
                var p = programs.FirstOrDefault(p => MatchesProgram(rule, p));
                if (p == null) return null;
                return Build(rule, p.KeyPath, (string.IsNullOrWhiteSpace(p.Version) ? "Installed" : $"Installed, version {p.Version}") + (running ? ", running" : ""), running);
            }
            case ComponentKind.Service:
            {
                var found = rule.Services.Select(ServiceState).Where(s => s != null).Select(s => s!.Value).ToList();
                if (found.Count == 0) return null;
                var anyRunning = found.Any(s => s.Running);
                var allDisabled = found.All(s => s.Start == 4);
                var status = string.Join("; ", found.Select(s => $"{(found.Count > 1 ? s.Name + ": " : "")}{(s.Running ? "running" : "stopped")}, {StartText(s.Start)}"));
                return Build(rule, string.Join('\n', found.Select(s => s.Name)), Capitalise(status), anyRunning || running, allDisabled);
            }
            case ComponentKind.Task:
            {
                var matched = tasks.Where(t => rule.TaskName!.IsMatch(t.Name) && TaskBelongsTo(t, rule.Vendor)).ToList();
                if (matched.Count == 0) return null;
                var enabled = matched.Count(t => t.Enabled);
                var status = matched.Count == 1 ? (enabled == 1 ? "Enabled" : "Disabled") : $"{matched.Count} tasks, {enabled} enabled";
                return Build(rule, string.Join('\n', matched.Select(t => t.Path)), status + (running ? ", running" : ""), running, enabled == 0);
            }
            case ComponentKind.Startup when rule.Id == "amd.startup.rsx":
            {
                var state = registry.Read(AmdCatalog.RsxStartupKey, "State");
                if (!state.Existed) return null;
                var disabled = state.Data == "1";
                return Build(rule, AmdCatalog.RsxStartupKey, disabled ? "Disabled" : "Enabled", running, disabled);
            }
            case ComponentKind.Startup:
            {
                var matched = startup.Where(e => rule.Startup!.IsMatch(e.Name)).ToList();
                if (matched.Count == 0) return null;
                var enabled = matched.Count(e => e.Enabled);
                return Build(rule, string.Join('\n', matched.Select(StartupTarget)), matched.Count == 1 ? (enabled == 1 ? "Enabled" : "Disabled") : $"{matched.Count} entries, {enabled} enabled", running, enabled == 0);
            }
            case ComponentKind.Setting:
            {
                var present = rule.Settings.Where(s => registry.KeyExists(ParentKey(s.Path))).ToList();
                if (present.Count == 0) return null;
                var set = present.Count(s => RegistryAccess.SameData("dword", registry.Read(s.Path, s.Name).Data, s.Value.ToString()));
                return Build(rule, string.Join('\n', present.Select(s => $"{s.Path}::{s.Name}::{s.Value}")),
                    set == present.Count ? "Already opted out" : set == 0 ? "Not set" : $"{set} of {present.Count} values set", false, set == present.Count);
            }
            case ComponentKind.Files:
            {
                var folders = rule.Folders.Select(Environment.ExpandEnvironmentVariables).Where(Directory.Exists).ToList();
                if (folders.Count == 0) return null;
                var size = folders.Sum(FolderSize);
                if (size == 0 && folders.All(f => !Directory.EnumerateFileSystemEntries(f).Any())) return null;
                return Build(rule, string.Join('\n', folders), $"{Tweaks.Maintenance.FormatBytes(size)} in {string.Join(", ", folders)}", false, size: size);
            }
        }
        return null;
    }

    private static GpuComponent Build(ComponentRule rule, string target, string status, bool running, bool alreadyDone = false, long? size = null) => new()
    {
        Id = rule.Id, Vendor = rule.Vendor, Name = rule.Name, Description = rule.Description, Consequence = rule.Consequence,
        Category = rule.Category, Kind = rule.Kind, Method = rule.Method, Preset = rule.Preset, Restart = rule.Restart,
        KeptReason = rule.KeptReason, Target = target, Status = status, Running = running, AlreadyDone = alreadyDone, Size = size,
    };

    public static bool MatchesProgram(ComponentRule rule, InstalledProgram p) =>
        (p.NvidiaPackageId is { } id && rule.PackageIds.Contains(id, StringComparer.OrdinalIgnoreCase))
        || (rule.DisplayName != null && rule.DisplayName.IsMatch(p.DisplayName));

    /// <summary>
    /// Vendor software that matches no rule. Visible programs and vendor tasks and startup entries are listed so
    /// nothing is hidden, but programs are kept (Amethyst can't know what depends on them). Tasks and startup
    /// entries can be disabled in Custom, since that is reversible.
    /// </summary>
    private static IEnumerable<GpuComponent> Unclassified(GpuVendor vendor, List<InstalledProgram> programs, List<ScheduledTaskInfo> tasks,
        List<StartupEntry> startup, List<GpuComponent> matched)
    {
        var rules = GpuCatalog.For(vendor);
        var prefix = vendor == GpuVendor.Nvidia ? "nv" : "amd";
        var title = vendor == GpuVendor.Nvidia ? "NVIDIA" : "AMD";
        foreach (var p in programs.Where(p => !p.SystemComponent && !rules.Any(r => r.Kind == ComponentKind.Software && MatchesProgram(r, p))))
            yield return new GpuComponent
            {
                Id = $"{prefix}.other.program:{p.KeyName}", Vendor = vendor, Name = p.DisplayName, Kind = ComponentKind.Software,
                Category = ComponentCategory.Optional, Method = RemovalMethod.None, Target = p.KeyPath,
                Description = $"{title} software Amethyst doesn't have information about.",
                Status = string.IsNullOrWhiteSpace(p.Version) ? "Installed" : $"Installed, version {p.Version}",
                KeptReason = "Not classified: Amethyst doesn't know what depends on it, so it's kept. You can uninstall it from Windows Settings.",
            };
        var matchedTasks = matched.Where(c => c.Kind == ComponentKind.Task).SelectMany(c => c.Target.Split('\n')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tasks.Where(t => TaskBelongsTo(t, vendor) && !matchedTasks.Contains(t.Path)))
            yield return new GpuComponent
            {
                Id = $"{prefix}.other.task:{t.Path}", Vendor = vendor, Name = $"Scheduled task {t.Name}", Kind = ComponentKind.Task,
                Category = ComponentCategory.Background, Method = RemovalMethod.DisableTask, Target = t.Path,
                Description = $"A {title} scheduled task Amethyst doesn't have information about. Runs: {t.Command}",
                Consequence = "Unknown. Disabling a task is reversible: restore it here if something stops working.",
                Status = t.Enabled ? "Enabled" : "Disabled", AlreadyDone = !t.Enabled,
            };
        var matchedStartup = matched.Where(c => c.Kind == ComponentKind.Startup).SelectMany(c => c.Target.Split('\n')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var e in startup.Where(e => StartupBelongsTo(e, vendor) && !matchedStartup.Contains(StartupTarget(e))))
            yield return new GpuComponent
            {
                Id = $"{prefix}.other.startup:{e.ApprovedValue}", Vendor = vendor, Name = $"Startup entry {e.Name}", Kind = ComponentKind.Startup,
                Category = ComponentCategory.Background, Method = RemovalMethod.DisableStartup, Target = StartupTarget(e),
                Description = $"Starts at sign-in: {e.Command}",
                Consequence = "Unknown. Disabling a startup entry is reversible.",
                Status = e.Enabled ? "Enabled" : "Disabled", AlreadyDone = !e.Enabled,
            };
    }

    // ---------- Vendor ownership ----------

    public static bool BelongsTo(InstalledProgram p, GpuVendor vendor) => vendor switch
    {
        GpuVendor.Nvidia => p.Publisher.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase),
        GpuVendor.Amd => p.Publisher.StartsWith("Advanced Micro Devices", StringComparison.OrdinalIgnoreCase)
                         && !AmdCatalog.NotGraphics.Any(n => p.DisplayName.Contains(n, StringComparison.OrdinalIgnoreCase)),
        _ => false,
    };

    public static bool TaskBelongsTo(ScheduledTaskInfo t, GpuVendor vendor) => vendor switch
    {
        GpuVendor.Nvidia => t.Author.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || t.Command.Contains(@"\NVIDIA Corporation\", StringComparison.OrdinalIgnoreCase),
        GpuVendor.Amd => (t.Author.Contains("Advanced Micro Devices", StringComparison.OrdinalIgnoreCase) || t.Command.Contains(@"\AMD\", StringComparison.OrdinalIgnoreCase))
                         && !AmdCatalog.NotGraphics.Any(n => t.Name.Contains(n, StringComparison.OrdinalIgnoreCase) || t.Command.Contains(n, StringComparison.OrdinalIgnoreCase)),
        _ => false,
    };

    private static bool StartupBelongsTo(StartupEntry e, GpuVendor vendor) => vendor switch
    {
        GpuVendor.Nvidia => e.Command.Contains(@"\NVIDIA Corporation\", StringComparison.OrdinalIgnoreCase),
        GpuVendor.Amd => e.Command.Contains(@"\AMD\CNext\", StringComparison.OrdinalIgnoreCase) || e.Command.Contains("Radeon", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>Where a startup entry's enabled flag lives: "HKCU\...\StartupApproved\Run::ValueName".</summary>
    public static string StartupTarget(StartupEntry e) => $"{e.ApprovedKey}::{e.ApprovedValue}";

    // ---------- Sources ----------

    public static List<InstalledProgram> InstalledPrograms()
    {
        var list = new List<InstalledProgram>();
        Read(Microsoft.Win32.Registry.LocalMachine, "HKLM", UninstallKey);
        Read(Microsoft.Win32.Registry.LocalMachine, "HKLM", Uninstall32Key);
        Read(Microsoft.Win32.Registry.CurrentUser, "HKCU", UninstallKey);
        return list;

        void Read(RegistryKey root, string hive, string path)
        {
            using var key = root.OpenSubKey(path);
            if (key == null) return;
            foreach (var name in key.GetSubKeyNames())
            {
                using var k = key.OpenSubKey(name);
                if (k?.GetValue("DisplayName") is not string display || string.IsNullOrWhiteSpace(display)) continue;
                list.Add(new InstalledProgram($@"{hive}\{path}\{name}", name, display.Trim(), k.GetValue("Publisher") as string ?? "", k.GetValue("DisplayVersion") as string ?? "",
                    k.GetValue("UninstallString") as string, k.GetValue("QuietUninstallString") as string,
                    k.GetValue("WindowsInstaller") is int wi && wi == 1, k.GetValue("SystemComponent") is int sc && sc == 1));
            }
        }
    }

    public static InstalledProgram? ReadProgram(string keyPath) =>
        InstalledPrograms().FirstOrDefault(p => p.KeyPath.Equals(keyPath, StringComparison.OrdinalIgnoreCase));

    private static async Task<List<ScheduledTaskInfo>> TasksAsync(List<string> problems, CancellationToken ct)
    {
        try
        {
            var r = await ProcessRunner.RunAsync("schtasks.exe", "/query /xml", TimeSpan.FromSeconds(60), ct: ct);
            if (!r.Ok) { problems.Add("Scheduled tasks couldn't be listed: " + r.Combined); return []; }
            return ParseTasks(r.Output);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            problems.Add("Scheduled tasks couldn't be listed: " + ex.Message);
            return [];
        }
    }

    /// <summary>
    /// Parses "schtasks /query /xml": one &lt;Tasks&gt; element with each task's path in a comment before its
    /// &lt;Task&gt;. Unlike the table output it doesn't depend on Windows' display language.
    /// </summary>
    public static List<ScheduledTaskInfo> ParseTasks(string xml)
    {
        var list = new List<ScheduledTaskInfo>();
        var start = xml.IndexOf("<Tasks", StringComparison.Ordinal);
        if (start < 0) return list;
        var doc = XDocument.Parse(xml[start..]);
        string? path = null;
        foreach (var node in doc.Root!.Nodes())
        {
            if (node is XComment c) { path = c.Value.Trim(); continue; }
            if (node is not XElement task || path == null) continue;
            XNamespace ns = task.GetDefaultNamespace();
            var author = task.Element(ns + "RegistrationInfo")?.Element(ns + "Author")?.Value ?? "";
            var enabledText = task.Element(ns + "Settings")?.Element(ns + "Enabled")?.Value;
            var exec = task.Element(ns + "Actions")?.Element(ns + "Exec");
            var command = $"{exec?.Element(ns + "Command")?.Value} {exec?.Element(ns + "Arguments")?.Value}".Trim();
            list.Add(new ScheduledTaskInfo(path, author, enabledText == null || !enabledText.Equals("false", StringComparison.OrdinalIgnoreCase), command));
            path = null;
        }
        return list;
    }

    public readonly record struct ServiceInfo(string Name, int Start, bool Running, int Type);

    public static ServiceInfo? ServiceState(string name)
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}");
        if (key == null) return null;
        var start = key.GetValue("Start") is int s ? s : 3;
        var type = key.GetValue("Type") is int t ? t : 0;
        var running = false;
        try
        {
            using var sc = new ServiceController(name);
            running = sc.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending;
        }
        catch (InvalidOperationException) { }
        return new ServiceInfo(name, start, running, type);
    }

    public static string StartText(int start) => start switch
    {
        0 => "starts at boot",
        1 => "starts with the system",
        2 => "starts automatically",
        3 => "starts when needed",
        4 => "disabled",
        _ => $"start type {start}",
    };

    private static long FolderSize(string folder)
    {
        long total = 0;
        try
        {
            foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                total += f.Length;
        }
        catch (Exception ex) { Log.Warn($"Size of {folder}: {ex.Message}"); }
        return total;
    }

    private static string ParentKey(string path) => path;
    private static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private static T Safe<T>(Func<T> f, T fallback, string what, List<string> problems)
    {
        try { return f(); }
        catch (Exception ex)
        {
            problems.Add($"{Capitalise(what)} couldn't be read: {ex.Message}");
            Log.Warn($"GPU scan, {what}: {ex.Message}");
            return fallback;
        }
    }
}
