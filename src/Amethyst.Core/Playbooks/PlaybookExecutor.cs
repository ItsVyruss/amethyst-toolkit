using System.ServiceProcess;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Registry;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Playbooks;

public enum ActionOutcome { Applied, Skipped, Failed, Unsupported, Disabled }

public sealed class ActionRunResult
{
    public int Index { get; set; }
    public string Key { get; set; } = "";
    public string Type { get; set; } = "";
    public string Summary { get; set; } = "";
    public ActionOutcome Outcome { get; set; }
    public string Message { get; set; } = "";
    public bool Reversible { get; set; }
}

public sealed class RollbackItem
{
    /// <summary>"registry" (single value), "registryTree" (whole key existed), "keyCreated", "task".</summary>
    public string Kind { get; set; } = "";
    public List<RegistrySnapshot> Values { get; set; } = [];
    public string? Path { get; set; }
    public string? TaskXml { get; set; }
    public bool? TaskEnabled { get; set; }
}

public sealed class PlaybookRun
{
    public string RunId { get; set; } = "";
    public string PlaybookId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Version { get; set; } = "";
    public DateTime Started { get; set; }
    public DateTime Finished { get; set; }
    public List<string> Options { get; set; } = [];
    public List<ActionRunResult> Actions { get; set; } = [];
    public List<RollbackItem> Rollback { get; set; } = [];
    public bool RolledBack { get; set; }
    public string? Error { get; set; }

    public int Count(ActionOutcome o) => Actions.Count(a => a.Outcome == o);
}

/// <summary>
/// Runs a playbook's actions natively. This is not AME Wizard: there is no TrustedInstaller context, so
/// actions run with administrator rights, and the action types below are the supported subset. Anything else
/// is reported as unsupported, never silently skipped. Registry, service and scheduled task changes are
/// backed up for rollback; file deletions, process runs and app removals cannot be undone.
/// </summary>
public sealed class PlaybookExecutor
{
    public static readonly HashSet<string> Supported = new(StringComparer.OrdinalIgnoreCase)
    {
        "registryValue", "registryKey", "service", "scheduledTask", "taskKill", "file", "run", "cmd", "powerShell", "appx", "writeStatus", "status",
    };

    public static readonly HashSet<string> Irreversible = new(StringComparer.OrdinalIgnoreCase)
    {
        "file", "run", "cmd", "powerShell", "appx", "taskKill",
    };

    private readonly RegistryAccess _registry;

    public PlaybookExecutor(RegistryAccess? registry = null) => _registry = registry ?? new RegistryAccess();

    public sealed record Outcome(string RunId, List<TweakResult> Results);

    public async Task<Outcome> ApplyAsync(PlaybookApplyJob job, CancellationToken ct = default)
    {
        var entry = PlaybookLibrary.Get(job.PlaybookId) ?? throw new InvalidOperationException("Playbook not found.");
        var parsed = PlaybookLibrary.Load(job.PlaybookId, job.Version);
        var run = new PlaybookRun
        {
            RunId = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6], PlaybookId = entry.Id, Title = entry.Title, Version = job.Version,
            Started = DateTime.Now, Options = job.Options,
        };
        var selected = new HashSet<string>(job.Options, StringComparer.OrdinalIgnoreCase);
        var disabled = new HashSet<string>(job.DisabledActions);
        var exeDir = Path.Combine(parsed.Root, "Executables");
        var build = WindowsVersion.Build;
        try
        {
            foreach (var action in parsed.Actions)
            {
                ct.ThrowIfCancellationRequested();
                var r = new ActionRunResult { Index = action.Index, Key = action.Key, Type = action.Type, Summary = action.Summary, Reversible = !Irreversible.Contains(action.Type) };
                run.Actions.Add(r);
                if (disabled.Contains(action.Key)) { r.Outcome = ActionOutcome.Disabled; r.Message = "Turned off by you"; continue; }
                if (!PlaybookParser.Applies(action, selected, build, out var reason)) { r.Outcome = ActionOutcome.Skipped; r.Message = reason ?? ""; continue; }
                if (!Supported.Contains(action.Type)) { r.Outcome = ActionOutcome.Unsupported; r.Message = $"'{action.Type}' actions are not supported by Amethyst Toolkit"; continue; }
                try
                {
                    r.Message = await RunAction(action, exeDir, run.Rollback, ct);
                    r.Outcome = ActionOutcome.Applied;
                }
                catch (Exception ex)
                {
                    r.Outcome = ActionOutcome.Failed;
                    r.Message = TweakEngine.Friendly(ex);
                    var errorAction = action.P("errorAction") ?? "";
                    Log.Warn($"Playbook action {action.Index} ({action.Summary}) failed: {ex.Message}");
                    if (errorAction.Equals("Halt", StringComparison.OrdinalIgnoreCase))
                    {
                        run.Error = $"Stopped: action {action.Index + 1} failed and the playbook says to halt on error.";
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            run.Error = "Cancelled.";
        }
        run.Finished = DateTime.Now;
        Json.Save(Path.Combine(PlaybookLibrary.RunsDir(entry.Id), run.RunId + ".json"), run);
        entry.LastApplied = run.Finished;
        PlaybookLibrary.Save(entry);

        var applied = run.Count(ActionOutcome.Applied);
        var failed = run.Count(ActionOutcome.Failed);
        var unsupported = run.Count(ActionOutcome.Unsupported);
        var outcome = run.Error != null || failed > 0 ? (applied > 0 ? OperationOutcome.Partial : OperationOutcome.Failed) : OperationOutcome.Success;
        var summary = $"{applied} applied, {failed} failed, {unsupported} unsupported, {run.Count(ActionOutcome.Skipped)} skipped by conditions";
        OperationHistory.Add("Playbooks", $"Applied {entry.Title} {job.Version}", outcome, summary);
        return new Outcome(run.RunId, [new TweakResult(entry.Id, entry.Title, outcome == OperationOutcome.Success, run.Error ?? summary)]);
    }

    private async Task<string> RunAction(PlaybookAction a, string exeDir, List<RollbackItem> rollback, CancellationToken ct)
    {
        string Need(string p) => a.P(p) is { Length: > 0 } v ? Environment.ExpandEnvironmentVariables(v) : throw new InvalidDataException($"Missing '{p}'");
        var timeout = int.TryParse(a.P("timeout"), out var ms) && ms > 0 ? TimeSpan.FromMilliseconds(ms) : TimeSpan.FromMinutes(10);
        switch (a.Type)
        {
            case "registryValue":
            {
                var path = Need("path");
                var name = a.P("value") ?? "";
                var note = a.P("scope") is { } scope && !scope.Equals("currentUser", StringComparison.OrdinalIgnoreCase) && path.StartsWith("HKCU", StringComparison.OrdinalIgnoreCase)
                    ? $" (scope '{scope}' applied to the current user only)" : "";
                var snap = (a.P("operation") ?? "add").Equals("delete", StringComparison.OrdinalIgnoreCase)
                    ? _registry.Delete(path, name)
                    : _registry.Write(path, name, a.P("type") ?? "REG_SZ", RegistryData(a));
                rollback.Add(new RollbackItem { Kind = "registry", Values = [snap] });
                return "Done" + note;
            }
            case "registryKey":
            {
                var path = Need("path");
                if ((a.P("operation") ?? "add").Equals("delete", StringComparison.OrdinalIgnoreCase))
                {
                    var tree = _registry.ExportTree(path);
                    if (tree.Count == 0 && !_registry.KeyExists(path)) return "Key did not exist";
                    _registry.DeleteKeyTree(path);
                    rollback.Add(new RollbackItem { Kind = "registryTree", Path = path, Values = tree });
                    return "Key deleted (backed up)";
                }
                var existed = _registry.KeyExists(path);
                _registry.CreateKey(path);
                if (!existed) rollback.Add(new RollbackItem { Kind = "keyCreated", Path = path });
                return existed ? "Key already existed" : "Key created";
            }
            case "service":
            {
                var name = Need("name");
                var key = $@"HKLM\SYSTEM\CurrentControlSet\Services\{name}";
                if (!_registry.KeyExists(key)) return "Service not present on this PC";
                var messages = new List<string>();
                if (a.P("startup") is { Length: > 0 } startup)
                {
                    var snap = _registry.Write(key, "Start", "dword", startup);
                    rollback.Add(new RollbackItem { Kind = "registry", Values = [snap] });
                    messages.Add($"startup set to {startup}");
                }
                var op = (a.P("operation") ?? "").ToLowerInvariant();
                if (op is "stop" or "start")
                {
                    using var sc = new ServiceController(name);
                    if (op == "stop" && sc.Status != ServiceControllerStatus.Stopped) { sc.Stop(); sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30)); }
                    if (op == "start" && sc.Status != ServiceControllerStatus.Running) { sc.Start(); sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30)); }
                    messages.Add(op == "stop" ? "stopped" : "started");
                }
                else if (op == "delete")
                {
                    throw new NotSupportedException("Deleting services is not supported because it cannot be undone. Use startup: 4 to disable it instead.");
                }
                return messages.Count == 0 ? "No change requested" : string.Join(", ", messages);
            }
            case "scheduledTask":
            {
                var path = Need("path");
                var op = (a.P("operation") ?? "").ToLowerInvariant();
                var query = await ProcessRunner.RunAsync("schtasks.exe", $"/Query /TN \"{path}\" /XML", TimeSpan.FromSeconds(30), ct: ct);
                if (!query.Ok) return "Task not present on this PC";
                var wasEnabled = !query.Output.Contains("<Enabled>false</Enabled>", StringComparison.OrdinalIgnoreCase);
                var args = op switch
                {
                    "disable" => $"/Change /TN \"{path}\" /Disable",
                    "enable" => $"/Change /TN \"{path}\" /Enable",
                    "delete" => $"/Delete /TN \"{path}\" /F",
                    _ => throw new NotSupportedException($"Scheduled task operation '{op}' is not supported"),
                };
                var r = await ProcessRunner.RunAsync("schtasks.exe", args, TimeSpan.FromSeconds(30), ct: ct);
                if (!r.Ok) throw new InvalidOperationException(r.Combined);
                rollback.Add(new RollbackItem { Kind = "task", Path = path, TaskXml = op == "delete" ? query.Output : null, TaskEnabled = wasEnabled });
                return op switch { "delete" => "Deleted (definition backed up)", "disable" => "Disabled", _ => "Enabled" };
            }
            case "taskKill":
            {
                var name = Need("name");
                if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name += ".exe";
                var r = await ProcessRunner.RunAsync("taskkill.exe", $"/F /IM \"{name}\"", TimeSpan.FromSeconds(30), ct: ct);
                return r.Ok ? "Ended" : "Was not running";
            }
            case "file":
            {
                var path = Need("path");
                if (IsProtectedPath(path)) throw new InvalidOperationException($"Refusing to delete a critical location: {path}");
                if (File.Exists(path)) { File.SetAttributes(path, FileAttributes.Normal); File.Delete(path); return "File deleted"; }
                if (Directory.Exists(path)) { Directory.Delete(path, true); return "Folder deleted"; }
                return "Did not exist";
            }
            case "run":
            {
                var exe = Need("exe");
                var useExeDir = a.Flag("exeDir") || (!Path.IsPathRooted(exe) && File.Exists(Path.Combine(exeDir, exe)));
                var file = useExeDir ? Path.Combine(exeDir, exe) : exe;
                var args = Environment.ExpandEnvironmentVariables(a.P("args") ?? "");
                return await Execute(file, args, a, useExeDir ? exeDir : null, timeout, ct);
            }
            case "cmd":
                return await Execute("cmd.exe", "/c " + Need("command"), a, a.Flag("exeDir") ? exeDir : null, timeout, ct);
            case "powerShell":
            {
                var command = Need("command");
                var wd = a.Flag("exeDir") ? $"Set-Location -LiteralPath '{exeDir.Replace("'", "''")}';" : "";
                var r = await ProcessRunner.PowerShellAsync(wd + command, timeout, ct);
                if (r.TimedOut) throw new System.TimeoutException("Timed out");
                if (!r.Ok && !Accepts(a, r.ExitCode)) throw new InvalidOperationException($"Exit code {r.ExitCode}: {Tail(r.Combined)}");
                return $"Exit code {r.ExitCode}";
            }
            case "appx":
            {
                var name = Need("name").Replace("'", "''");
                var op = (a.P("operation") ?? "remove").ToLowerInvariant();
                if (op != "remove") throw new NotSupportedException($"appx operation '{op}' is not supported");
                var filter = (a.P("type") ?? "app").ToLowerInvariant() == "family" ? "PackageFamilyName" : "Name";
                var script = $"$p = Get-AppxPackage -AllUsers | Where-Object {{ $_.{filter} -like '{name}' }}; " +
                             "if (-not $p) { 'none'; exit 0 }; $p | Remove-AppxPackage -AllUsers -ErrorAction Stop; \"removed $(@($p).Count)\"";
                var r = await ProcessRunner.PowerShellAsync(script, timeout, ct);
                if (!r.Ok) throw new InvalidOperationException(Tail(r.Combined));
                return r.Output.Contains("none") ? "Not installed" : "Removed";
            }
            case "writeStatus":
            case "status":
                return a.P("status") ?? "";
            default:
                throw new NotSupportedException(a.Type);
        }
    }

    private static async Task<string> Execute(string file, string args, PlaybookAction a, string? workingDir, TimeSpan timeout, CancellationToken ct)
    {
        if (!a.Flag("wait", true))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workingDir ?? "" });
            return "Started (not waited for)";
        }
        var r = await ProcessRunner.RunAsync(file, args, timeout, workingDir, ct);
        if (r.TimedOut) throw new System.TimeoutException("Timed out");
        if (!r.Ok && !Accepts(a, r.ExitCode)) throw new InvalidOperationException($"Exit code {r.ExitCode}: {Tail(r.Combined)}");
        return $"Exit code {r.ExitCode}";
    }

    /// <summary>Playbooks often ignore exit codes; only treat non-zero as failure when errorAction asks for it.</summary>
    private static bool Accepts(PlaybookAction a, int code)
    {
        var errorAction = a.P("errorAction") ?? "";
        return !(errorAction.Equals("Halt", StringComparison.OrdinalIgnoreCase) || errorAction.Equals("Notify", StringComparison.OrdinalIgnoreCase) || a.Flag("handleExitCodes"));
    }

    private static string RegistryData(PlaybookAction a)
    {
        if (a.ListParams.TryGetValue("data", out var list)) return string.Join('\0', list);
        var data = a.P("data") ?? "";
        var type = (a.P("type") ?? "").ToUpperInvariant();
        if (type is "REG_BINARY" or "REG_NONE") return data.Replace(",", "").Replace(" ", "");
        return data;
    }

    private static string Tail(string s)
    {
        var lines = s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var t = string.Join(" ", lines.TakeLast(3));
        return t.Length > 300 ? t[..300] : t;
    }

    public static bool IsProtectedPath(string path)
    {
        string full;
        try { full = Path.GetFullPath(path).TrimEnd('\\'); } catch { return true; }
        var protectedRoots = new[]
        {
            Path.GetPathRoot(full)!.TrimEnd('\\'),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Path.Combine(Path.GetPathRoot(full)!, "Users"),
        };
        return protectedRoots.Any(r => r.Length > 0 && string.Equals(full, r.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
    }

    public List<TweakResult> Rollback(string runId)
    {
        var (entry, run, path) = FindRun(runId);
        if (run == null) return [new("playbook", "Rollback", false, "Run not found.")];
        if (run.RolledBack) return [new("playbook", "Rollback", false, "This run was already rolled back.")];
        var failures = new List<string>();
        var done = 0;
        foreach (var item in Enumerable.Reverse(run.Rollback))
        {
            try
            {
                switch (item.Kind)
                {
                    case "registry":
                        foreach (var s in item.Values) _registry.Restore(s);
                        break;
                    case "registryTree":
                        _registry.DeleteKeyTree(item.Path!);
                        _registry.CreateKey(item.Path!);
                        foreach (var s in item.Values)
                        {
                            if (s.Kind == "key") _registry.CreateKey(s.Path);
                            else _registry.Write(s.Path, s.Name, s.Kind!, s.Data ?? "");
                        }
                        break;
                    case "keyCreated":
                        _registry.DeleteKeyTree(item.Path!);
                        break;
                    case "task":
                        if (item.TaskXml != null)
                        {
                            var xmlFile = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".xml");
                            File.WriteAllText(xmlFile, item.TaskXml, System.Text.Encoding.Unicode);
                            var r = ProcessRunner.RunAsync("schtasks.exe", $"/Create /TN \"{item.Path}\" /XML \"{xmlFile}\" /F", TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
                            File.Delete(xmlFile);
                            if (!r.Ok) throw new InvalidOperationException(r.Combined);
                        }
                        else
                        {
                            var r = ProcessRunner.RunAsync("schtasks.exe", $"/Change /TN \"{item.Path}\" {(item.TaskEnabled == false ? "/Disable" : "/Enable")}", TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
                            if (!r.Ok) throw new InvalidOperationException(r.Combined);
                        }
                        break;
                }
                done++;
            }
            catch (Exception ex)
            {
                failures.Add($"{item.Kind} {item.Path ?? item.Values.FirstOrDefault()?.Path}: {ex.Message}");
            }
        }
        if (failures.Count == 0) { run.RolledBack = true; Json.Save(path!, run); }
        var irreversible = run.Actions.Count(x => x.Outcome == ActionOutcome.Applied && !x.Reversible);
        var message = $"Restored {done} change(s)." + (irreversible > 0 ? $" {irreversible} action(s) (commands, file or app removals) cannot be undone." : "")
                      + (failures.Count > 0 ? " Failed: " + string.Join("; ", failures) : "");
        OperationHistory.Add("Playbooks", $"Rolled back {run.Title} {run.Version}", failures.Count == 0 ? OperationOutcome.Success : OperationOutcome.Partial, message);
        return [new(entry?.Id ?? "playbook", run.Title, failures.Count == 0, message)];
    }

    public static List<PlaybookRun> Runs(string playbookId) =>
        Directory.EnumerateFiles(PlaybookLibrary.RunsDir(playbookId), "*.json")
            .Select(Json.Load<PlaybookRun>).Where(r => r != null).Cast<PlaybookRun>()
            .OrderByDescending(r => r.Started).ToList();

    private static (PlaybookEntry?, PlaybookRun?, string?) FindRun(string runId)
    {
        foreach (var entry in PlaybookLibrary.All())
        {
            var path = Path.Combine(PlaybookLibrary.RunsDir(entry.Id), runId + ".json");
            if (File.Exists(path)) return (entry, Json.Load<PlaybookRun>(path), path);
        }
        return (null, null, null);
    }
}
