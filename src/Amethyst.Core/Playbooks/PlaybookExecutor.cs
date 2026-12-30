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
    /// <summary>For skipped actions: "condition" (option or build rules), "missing" (not on this PC) or "protected"
    /// (Windows refused the change). Older runs leave it empty, which means "condition".</summary>
    public string? SkipKind { get; set; }
    /// <summary>What the PC should look like while this change is still in place (used by "Check now").</summary>
    public List<StateCheck>? Checks { get; set; }
    /// <summary>Result of the last check of this action: "inPlace", "changed", "unreadable" or "notCheckable".
    /// Empty until the run is checked.</summary>
    public string? State { get; set; }
    public string? StateDetail { get; set; }

    public bool SkippedOnThisPc => Outcome == ActionOutcome.Skipped && SkipKind is "missing" or "protected";
}

/// <summary>One thing an applied action left behind, re-read later to see if it is still there.</summary>
public sealed class StateCheck
{
    /// <summary>value, valueAbsent, key, keyAbsent, taskEnabled, taskDisabled, taskAbsent.</summary>
    public string Kind { get; set; } = "";
    public string Path { get; set; } = "";
    public string? Name { get; set; }
    public string? ValueKind { get; set; }
    public string? Data { get; set; }
}

public sealed class StateReport
{
    public DateTime Checked { get; set; }
    /// <summary>Applied actions that could be checked.</summary>
    public int Total { get; set; }
    public int InPlace { get; set; }
    public List<string> Reverted { get; set; } = [];
    public List<string> Unknown { get; set; } = [];
    /// <summary>Applied actions that leave nothing to re-read (commands, file and app removals).</summary>
    public int NotCheckable { get; set; }
}

/// <summary>Thrown by an action when there is nothing to change on this PC, or Windows will not allow the change.
/// The action is recorded as skipped, not failed, and nothing is added to the rollback.</summary>
public sealed class ActionSkippedException(string kind, string message) : Exception(message)
{
    public string Kind { get; } = kind;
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
    /// <summary>The run never finished: this was put together afterwards from its journal.</summary>
    public bool Interrupted { get; set; }
    public StateReport? LastCheck { get; set; }
    /// <summary>Set when PC Checker put back single entries, rather than applying the playbook. It has the same undo, but isn't proof that the playbook ran.</summary>
    public bool Repair { get; set; }

    public int Count(ActionOutcome o) => Actions.Count(a => a.Outcome == o);
}

/// <summary>
/// Runs a playbook's actions natively. This is not AME Wizard: there is no TrustedInstaller context, so
/// actions run with administrator rights, and the action types below are the supported subset. Anything else
/// is reported as unsupported, never silently skipped. Registry, service and scheduled task changes are
/// backed up for rollback; file deletions, process runs and app removals cannot be undone.
/// </summary>
public sealed partial class PlaybookExecutor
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

    public async Task<Outcome> ApplyAsync(PlaybookApplyJob job, CancellationToken ct = default, IProgress<JobProgress>? progress = null)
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
        using var journal = PlaybookJournal.Begin(run);
        var rollback = new RollbackLog(run.Rollback, journal);
        try
        {
            var total = parsed.Actions.Count;
            var done = 0;
            foreach (var action in parsed.Actions)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new JobProgress(done++, total, action.Summary));
                var r = new ActionRunResult { Index = action.Index, Key = action.Key, Type = action.Type, Summary = action.Summary, Reversible = !Irreversible.Contains(action.Type) };
                run.Actions.Add(r);
                if (disabled.Contains(action.Key)) { r.Outcome = ActionOutcome.Disabled; r.Message = "Turned off by you"; continue; }
                if (!PlaybookParser.Applies(action, selected, build, out var reason)) { r.Outcome = ActionOutcome.Skipped; r.SkipKind = "condition"; r.Message = reason ?? ""; continue; }
                if (!Supported.Contains(action.Type)) { r.Outcome = ActionOutcome.Unsupported; r.Message = $"'{action.Type}' actions are not supported by Amethyst Toolkit"; continue; }
                try
                {
                    // Until it says otherwise: an action the run is stopped in the middle of did not succeed.
                    r.Outcome = ActionOutcome.Failed;
                    r.Message = "Not finished";
                    var checks = new List<StateCheck>();
                    r.Message = await RunAction(action, exeDir, rollback, checks, ct);
                    r.Outcome = ActionOutcome.Applied;
                    if (checks.Count > 0) r.Checks = checks;
                }
                catch (ActionSkippedException skip)
                {
                    r.Outcome = ActionOutcome.Skipped;
                    r.SkipKind = skip.Kind;
                    r.Message = skip.Message;
                }
                catch (Exception ex) when (ex is not JournalException && !(ex is OperationCanceledException && ct.IsCancellationRequested))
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
                try { journal.Add(r); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new JournalException(ex); }
            }
        }
        catch (OperationCanceledException)
        {
            run.Error = "Cancelled.";
        }
        catch (JournalException ex)
        {
            Log.Error("Playbook run stopped", ex);
            run.Error = ex.Message;
        }
        progress?.Report(new JobProgress(parsed.Actions.Count, parsed.Actions.Count, "Saving the run…"));
        run.Finished = DateTime.Now;
        Json.Save(Path.Combine(PlaybookLibrary.RunsDir(entry.Id), run.RunId + ".json"), run);
        journal.Complete();
        entry.LastApplied = run.Finished;
        PlaybookLibrary.Update(entry.Id, e => e.LastApplied = run.Finished);

        var applied = run.Count(ActionOutcome.Applied);
        var failed = run.Count(ActionOutcome.Failed);
        var unsupported = run.Count(ActionOutcome.Unsupported);
        var outcome = ResultOf(run);
        var summary = Summarize(run);
        OperationHistory.Add("Playbooks", $"Applied {entry.Title} {job.Version}", outcome, summary);
        return new Outcome(run.RunId, [new TweakResult(entry.Id, entry.Title, outcome == OperationOutcome.Success, run.Error ?? summary)]);
    }

    /// <summary>Success only when every action that should have run did. Unsupported actions mean the PC did not get
    /// the whole playbook, so they make the result Partial (or Failed when nothing was applied at all).</summary>
    public static OperationOutcome ResultOf(PlaybookRun run)
    {
        var problems = run.Count(ActionOutcome.Failed) + run.Count(ActionOutcome.Unsupported) + (run.Error != null ? 1 : 0);
        if (problems == 0) return OperationOutcome.Success;
        return run.Count(ActionOutcome.Applied) > 0 ? OperationOutcome.Partial : OperationOutcome.Failed;
    }

    public static string Summarize(PlaybookRun run)
    {
        var parts = new List<string> { $"{run.Count(ActionOutcome.Applied)} applied" };
        void Add(int n, string text) { if (n > 0) parts.Add($"{n} {text}"); }
        Add(run.Count(ActionOutcome.Failed), "failed");
        Add(run.Count(ActionOutcome.Unsupported), "unsupported");
        Add(run.Actions.Count(a => a.SkippedOnThisPc), "skipped (not found or protected)");
        Add(run.Actions.Count(a => a.Outcome == ActionOutcome.Skipped && !a.SkippedOnThisPc), "skipped by conditions");
        return string.Join(", ", parts);
    }

    private static ActionSkippedException Missing(string what) => new("missing", $"Skipped: {what} not found on this PC");

    private static ActionSkippedException Protected(string path) => new("protected", $"Skipped: Windows does not allow changing {path}");

    /// <summary>Access denied, or a key Windows locks: registry APIs report these as one of these three.</summary>
    private static bool IsRefused(Exception ex) => ex is UnauthorizedAccessException or System.Security.SecurityException or IOException;

    private static T Guarded<T>(string path, Func<T> f)
    {
        try { return f(); }
        catch (Exception ex) when (IsRefused(ex)) { throw Protected(path); }
    }

    private async Task<string> RunAction(PlaybookAction a, string exeDir, RollbackLog rollback, List<StateCheck> checks, CancellationToken ct)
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
                var label = $"{path}\\{(name.Length == 0 ? "(Default)" : name)}";
                if ((a.P("operation") ?? "add").Equals("delete", StringComparison.OrdinalIgnoreCase))
                {
                    var original = Guarded(path, () => _registry.Read(path, name));
                    if (!original.Existed) throw Missing("value " + label);
                    rollback.Around(new RollbackItem { Kind = "registry", Values = [original] }, () => Guarded(path, () => _registry.Delete(path, name)));
                    checks.Add(new StateCheck { Kind = "valueAbsent", Path = path, Name = name });
                    return "Value deleted" + note;
                }
                var kind = a.P("type") ?? "REG_SZ";
                var data = RegistryData(a);
                RegistryAccess.Decode(RegistryAccess.TextToKind(kind), data); // a malformed value is the playbook's fault: fail, don't skip
                var snap = Guarded(path, () => _registry.Capture(path, name));
                rollback.Around(new RollbackItem { Kind = "registry", Values = [snap] }, () => Guarded(path, () => _registry.Write(path, name, kind, data)));
                checks.Add(new StateCheck { Kind = "value", Path = path, Name = name, ValueKind = kind, Data = data });
                return "Done" + note;
            }
            case "registryKey":
            {
                var path = Need("path");
                if (a.DeletesKey)
                {
                    if (!Guarded(path, () => _registry.KeyExists(path))) throw Missing("key " + path);
                    var tree = Guarded(path, () => _registry.ExportTree(path));
                    var partly = rollback.Around(new RollbackItem { Kind = "registryTree", Path = path, Values = tree }, () =>
                    {
                        try { _registry.DeleteKeyTree(path); return false; }
                        catch (Exception ex) when (IsRefused(ex))
                        {
                            // Subkeys go one by one, so a locked one can stop it partway. Keep the backup if anything went.
                            var left = _registry.KeyExists(path) ? _registry.ExportTree(path) : [];
                            if (left.Count == tree.Count) throw Protected(path);
                            return true;
                        }
                    });
                    if (partly) throw new InvalidOperationException($"Only part of {path} could be deleted: Windows protects a subkey. Roll back restores what was removed.");
                    checks.Add(new StateCheck { Kind = "keyAbsent", Path = path });
                    return "Key deleted (backed up)";
                }
                var existed = Guarded(path, () => _registry.KeyExists(path));
                if (!existed) rollback.Around(new RollbackItem { Kind = "keyCreated", Path = Guarded(path, () => _registry.Capture(path, "")).CreatedKey ?? path }, () => Guarded(path, () => { _registry.CreateKey(path); return true; }));
                checks.Add(new StateCheck { Kind = "key", Path = path });
                return existed ? "Key already existed" : "Key created";
            }
            case "service":
            {
                var name = Need("name");
                var key = $@"HKLM\SYSTEM\CurrentControlSet\Services\{name}";
                if (!_registry.KeyExists(key)) throw Missing("service " + name);
                var messages = new List<string>();
                if (a.P("startup") is { Length: > 0 } startup)
                {
                    var snap = Guarded(key, () => _registry.Capture(key, "Start"));
                    rollback.Around(new RollbackItem { Kind = "registry", Values = [snap] }, () => Guarded(key, () => _registry.Write(key, "Start", "dword", startup)));
                    checks.Add(new StateCheck { Kind = "value", Path = key, Name = "Start", ValueKind = "dword", Data = startup });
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
                var path = NoQuotes(Need("path"));
                var op = (a.P("operation") ?? "").ToLowerInvariant();
                var query = await ProcessRunner.RunAsync("schtasks.exe", $"/Query /TN \"{path}\" /XML", TimeSpan.FromSeconds(30), ct: ct);
                if (!query.Ok) throw Missing("scheduled task " + path);
                var wasEnabled = TaskEnabled(query.Output);
                var args = op switch
                {
                    "disable" => $"/Change /TN \"{path}\" /Disable",
                    "enable" => $"/Change /TN \"{path}\" /Enable",
                    "delete" => $"/Delete /TN \"{path}\" /F",
                    _ => throw new NotSupportedException($"Scheduled task operation '{op}' is not supported"),
                };
                await rollback.AroundAsync(new RollbackItem { Kind = "task", Path = path, TaskXml = op == "delete" ? query.Output : null, TaskEnabled = wasEnabled }, async () =>
                {
                    var r = await ProcessRunner.RunAsync("schtasks.exe", args, TimeSpan.FromSeconds(30), ct: ct);
                    if (r.TimedOut) throw new System.TimeoutException("Windows didn't answer in time");
                    if (!r.Ok && r.AccessDenied) throw Protected("task " + path);
                    return r.Ok ? true : throw new InvalidOperationException(r.Combined);
                });
                checks.Add(new StateCheck { Kind = op switch { "delete" => "taskAbsent", "disable" => "taskDisabled", _ => "taskEnabled" }, Path = path });
                return op switch { "delete" => "Deleted (definition backed up)", "disable" => "Disabled", _ => "Enabled" };
            }
            case "taskKill":
            {
                var name = NoQuotes(Need("name"));
                if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name += ".exe";
                var r = await ProcessRunner.RunAsync("taskkill.exe", $"/F /IM \"{name}\"", TimeSpan.FromSeconds(30), ct: ct);
                if (r.Ok) return "Ended";
                if (r.ExitCode == 128) return "Was not running"; // taskkill: no such process
                if (r.TimedOut) throw new System.TimeoutException("taskkill did not finish");
                throw new InvalidOperationException($"Could not end {name}: {Tail(r.Combined)}");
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

    /// <summary>Values that go inside quotes on a command line can't contain quotes themselves.</summary>
    private static string NoQuotes(string value) =>
        value.Contains('"') ? throw new InvalidDataException($"Invalid name (contains a quote): {value}") : value;

    private static async Task<string> Execute(string file, string args, PlaybookAction a, string? workingDir, TimeSpan timeout, CancellationToken ct)
    {
        if (!a.Flag("wait", true))
        {
            ProcessRunner.Start(file, args, workingDir);
            return "Started (not waited for)";
        }
        var r = await ProcessRunner.RunAsync(file, args, timeout, workingDir, ct: ct);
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
                        // A protected subkey that survived the original delete can't be removed now either; restore around it.
                        try { _registry.DeleteKeyTree(item.Path!); } catch (Exception ex) when (IsRefused(ex)) { }
                        _registry.CreateKey(item.Path!);
                        foreach (var s in item.Values)
                        {
                            if (s.Kind == "key") _registry.CreateKey(s.Path);
                            else _registry.Write(s.Path, s.Name, s.Kind!, s.Data ?? "");
                        }
                        break;
                    case "keyCreated":
                        // What the run itself wrote in it is gone by now. A value that is still there came from something else.
                        if (_registry.HasValues(item.Path!)) Log.Info($"Kept {item.Path}: something else has stored values in it since");
                        else _registry.DeleteKeyIfEmpty(item.Path!);
                        break;
                    case "task":
                        if (item.TaskXml != null)
                        {
                            var xmlFile = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".xml");
                            ProcessResult r;
                            try
                            {
                                File.WriteAllText(xmlFile, item.TaskXml, System.Text.Encoding.Unicode);
                                r = ProcessRunner.RunAsync("schtasks.exe", $"/Create /TN \"{item.Path}\" /XML \"{xmlFile}\" /F", TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
                            }
                            finally
                            {
                                try { File.Delete(xmlFile); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Temporary task file: " + ex.Message); }
                            }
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

    /// <summary>
    /// Re-reads what a run changed and reports how much of it is still in place. Read-only: nothing is changed.
    /// Runs saved before checks were recorded fall back to the playbook's own action definitions.
    /// </summary>
    public async Task<StateReport> CheckAsync(string runId, CancellationToken ct = default)
    {
        var (_, run, path) = FindRun(runId);
        if (run == null) throw new InvalidOperationException("Run not found.");
        Dictionary<int, PlaybookAction>? definitions = null;
        var report = new StateReport { Checked = DateTime.Now };
        foreach (var action in run.Actions.Where(a => a.Outcome == ActionOutcome.Applied))
        {
            ct.ThrowIfCancellationRequested();
            var checks = action.Checks;
            if (checks == null)
            {
                definitions ??= LoadDefinitions(run);
                checks = definitions.TryGetValue(action.Index, out var def) ? ExpectedState(def, action.Message) : [];
            }
            if (checks.Count == 0) { report.NotCheckable++; action.State = "notCheckable"; action.StateDetail = null; continue; }
            report.Total++;
            try
            {
                var off = new List<string>();
                foreach (var c in checks)
                    if (await Describe(c, ct) is { } problem) off.Add(problem);
                if (off.Count == 0) { report.InPlace++; action.State = "inPlace"; action.StateDetail = null; }
                else
                {
                    report.Reverted.Add($"{action.Summary}: {string.Join("; ", off)}");
                    action.State = "changed";
                    action.StateDetail = string.Join("; ", off);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                report.Unknown.Add($"{action.Summary}: couldn't read it ({TweakEngine.Friendly(ex)})");
                action.State = "unreadable";
                action.StateDetail = TweakEngine.Friendly(ex);
            }
        }
        run.LastCheck = report;
        Json.Save(path!, run);
        return report;
    }

    /// <summary>Null when the check holds, otherwise what is different now.</summary>
    private async Task<string?> Describe(StateCheck c, CancellationToken ct)
    {
        switch (c.Kind)
        {
            case "value":
            {
                var now = _registry.Read(c.Path, c.Name ?? "");
                if (!now.Existed) return "value is gone";
                var same = RegistryAccess.TextToKind(now.Kind!) == RegistryAccess.TextToKind(c.ValueKind!) && RegistryAccess.SameData(c.ValueKind!, c.Data, now.Data);
                return same ? null : $"value is now {Shorten(now.Data)}, expected {Shorten(c.Data)}";
            }
            case "valueAbsent":
                return _registry.Read(c.Path, c.Name ?? "").Existed ? "deleted value is back" : null;
            case "key":
                return _registry.KeyExists(c.Path) ? null : "key is gone";
            case "keyAbsent":
                return _registry.KeyExists(c.Path) ? "deleted key is back" : null;
            case "taskEnabled" or "taskDisabled" or "taskAbsent":
            {
                var q = await ProcessRunner.RunAsync("schtasks.exe", $"/Query /TN \"{c.Path}\" /XML", TimeSpan.FromSeconds(30), ct: ct);
                if (c.Kind == "taskAbsent") return q.Ok ? "deleted task is back" : null;
                if (!q.Ok)
                {
                    if (q.AccessDenied) throw new UnauthorizedAccessException("access denied");
                    return "task is gone";
                }
                var enabled = TaskEnabled(q.Output);
                return enabled == (c.Kind == "taskEnabled") ? null : (enabled ? "task is enabled again" : "task is disabled");
            }
            default:
                return null;
        }
    }

    private static string Shorten(string? data)
    {
        if (data == null) return "(none)";
        var text = data.Replace('\0', ',');
        return text.Length > 40 ? text[..40] + "…" : text;
    }

    private static Dictionary<int, PlaybookAction> LoadDefinitions(PlaybookRun run)
    {
        try { return PlaybookLibrary.Load(run.PlaybookId, run.Version).Actions.ToDictionary(a => a.Index); }
        catch (Exception ex)
        {
            Log.Warn($"Check: could not load {run.Title} {run.Version}: {ex.Message}");
            return [];
        }
    }

    /// <summary>The expected state for runs saved before checks were recorded, from the action definition and
    /// the message the run recorded (older runs reported "not present" as applied).</summary>
    internal static List<StateCheck> ExpectedState(PlaybookAction a, string message)
    {
        if (message.Contains("not present", StringComparison.OrdinalIgnoreCase) || message.Contains("did not exist", StringComparison.OrdinalIgnoreCase)
            || message.Contains("No change requested", StringComparison.OrdinalIgnoreCase)) return [];
        string? Path() => a.P("path") is { Length: > 0 } v ? Environment.ExpandEnvironmentVariables(v) : null;
        var delete = (a.P("operation") ?? "add").Equals("delete", StringComparison.OrdinalIgnoreCase);
        switch (a.Type)
        {
            case "registryValue" when Path() is { } path:
                return [delete
                    ? new StateCheck { Kind = "valueAbsent", Path = path, Name = a.P("value") ?? "" }
                    : new StateCheck { Kind = "value", Path = path, Name = a.P("value") ?? "", ValueKind = a.P("type") ?? "REG_SZ", Data = RegistryData(a) }];
            case "registryKey" when Path() is { } path:
                return [new StateCheck { Kind = a.DeletesKey ? "keyAbsent" : "key", Path = path }];
            case "service" when a.P("name") is { Length: > 0 } name && a.P("startup") is { Length: > 0 } startup:
                return [new StateCheck { Kind = "value", Path = $@"HKLM\SYSTEM\CurrentControlSet\Services\{name}", Name = "Start", ValueKind = "dword", Data = startup }];
            case "scheduledTask" when Path() is { } path:
                return (a.P("operation") ?? "").ToLowerInvariant() switch
                {
                    "delete" => [new StateCheck { Kind = "taskAbsent", Path = path }],
                    "disable" => [new StateCheck { Kind = "taskDisabled", Path = path }],
                    "enable" => [new StateCheck { Kind = "taskEnabled", Path = path }],
                    _ => [],
                };
            default:
                return [];
        }
    }

    /// <summary>Whether a task is on, from its XML. A switched-off trigger has the same element and says nothing about the task.</summary>
    internal static bool TaskEnabled(string xml)
    {
        try
        {
            var root = System.Xml.Linq.XDocument.Parse(xml.Trim()).Root!;
            var ns = root.Name.Namespace;
            return !string.Equals(root.Element(ns + "Settings")?.Element(ns + "Enabled")?.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase);
        }
        catch (System.Xml.XmlException) { return !xml.Contains("<Enabled>false</Enabled>", StringComparison.OrdinalIgnoreCase); }
    }

    public static List<PlaybookRun> Runs(string playbookId) => NewestFirst(playbookId).OrderByDescending(r => r.Started).ToList();

    /// <summary>
    /// Runs one at a time, newest first going by the file name, which starts with the time. A run holds every original
    /// value and can be over a megabyte, so whoever needs only the latest doesn't read them all.
    /// </summary>
    private static IEnumerable<PlaybookRun> NewestFirst(string playbookId, DateTime? since = null)
    {
        PlaybookJournal.Recover(playbookId);
        return Directory.EnumerateFiles(PlaybookLibrary.RunsDir(playbookId), "*.json").Where(f => since == null || File.GetLastWriteTime(f) >= since)
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal).Select(Json.Load<PlaybookRun>).OfType<PlaybookRun>().Where(r => since == null || r.Finished >= since || r.Interrupted);
    }

    /// <summary>The latest run of the whole playbook that is still in place. Repairs of single entries don't count.</summary>
    /// <param name="since">Only a run that finished after this. Older files aren't even opened.</param>
    public static PlaybookRun? LatestRun(string playbookId, string? version = null, DateTime? since = null) =>
        NewestFirst(playbookId, since).FirstOrDefault(r => !r.RolledBack && !r.Repair && (version == null || r.Version == version));

    private static (PlaybookEntry?, PlaybookRun?, string?) FindRun(string runId)
    {
        foreach (var entry in PlaybookLibrary.All())
        {
            PlaybookJournal.Recover(entry.Id);
            var path = Path.Combine(PlaybookLibrary.RunsDir(entry.Id), runId + ".json");
            if (File.Exists(path)) return (entry, Json.LoadStored<PlaybookRun>(path), path);
        }
        return (null, null, null);
    }
}
