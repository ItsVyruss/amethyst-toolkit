using System.Diagnostics;
using System.ServiceProcess;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Registry;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Gpu;

/// <summary>
/// Removes or disables the components the user selected, in the elevated worker. It scans again first and acts
/// only on components it finds now, by id: a stale selection can't make it run anything that isn't there.
/// Disabling (services, tasks, startup entries, registry values) is recorded with the previous state so it can
/// be restored; uninstalls and deleted leftovers can't be undone and are labelled that way.
/// </summary>
public static class GpuDebloater
{
    /// <summary>One GPU operation at a time, across processes (the app and its elevated worker).</summary>
    public const string MutexName = @"Global\AmethystToolkit.GpuDriver";

    public static string RunsFolder => AppPaths.Sub("gpu", "runs");

    /// <summary>Order: reversible switches first, then uninstalls, then leftover files.</summary>
    private static int Order(RemovalMethod m) => m switch
    {
        RemovalMethod.DisableTask => 0,
        RemovalMethod.DisableStartup => 1,
        RemovalMethod.RegistrySetting => 2,
        RemovalMethod.DisableService => 3,
        RemovalMethod.Uninstall => 4,
        RemovalMethod.DeleteFiles => 5,
        _ => 9,
    };

    public static async Task<GpuDebloatRun> ApplyAsync(GpuVendor vendor, IReadOnlyCollection<string> ids, string title, RegistryAccess registry,
        IProgress<JobProgress>? progress = null, CancellationToken ct = default)
    {
        using var gate = Acquire();
        var run = new GpuDebloatRun { RunId = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6], Started = DateTime.Now, Vendor = vendor, Title = title };
        progress?.Report(new JobProgress(0, ids.Count, "Checking what's installed now…"));
        var scan = await GpuScanner.ScanAsync(registry, ct);
        var install = scan.Installations.FirstOrDefault(i => i.Vendor == vendor);
        var found = install?.Components.ToDictionary(c => c.Id) ?? [];
        var selected = ids.Distinct().ToList();
        var disablingServices = selected.Select(id => found.GetValueOrDefault(id)).Where(c => c?.Method == RemovalMethod.DisableService)
            .SelectMany(c => c!.Target.Split('\n')).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var n = 0;
        foreach (var id in selected.OrderBy(id => Order(found.GetValueOrDefault(id)?.Method ?? RemovalMethod.None)))
        {
            ct.ThrowIfCancellationRequested();
            var c = found.GetValueOrDefault(id);
            progress?.Report(new JobProgress(n++, selected.Count, c?.Name ?? id));
            if (c == null)
            {
                run.Changes.Add(new GpuChange { ComponentId = id, Name = GpuCatalog.Find(id)?.Name ?? id, Success = true, Message = "Already absent: nothing to do." });
                continue;
            }
            if (!c.Selectable && !c.AlreadyDone)
            {
                run.Changes.Add(new GpuChange { ComponentId = id, Name = c.Name, Method = c.Method, Success = false, Message = c.KeptReason ?? "This component is protected and wasn't changed." });
                continue;
            }
            if (c.AlreadyDone)
            {
                run.Changes.Add(new GpuChange { ComponentId = id, Name = c.Name, Method = c.Method, Success = true, Message = "Already disabled: nothing to do." });
                continue;
            }
            try
            {
                switch (c.Method)
                {
                    case RemovalMethod.DisableTask: run.Changes.AddRange(await DisableTasksAsync(c, ct)); break;
                    case RemovalMethod.DisableStartup: run.Changes.AddRange(DisableStartup(c, registry)); break;
                    case RemovalMethod.RegistrySetting: run.Changes.AddRange(SetValues(c, registry)); break;
                    case RemovalMethod.DisableService: run.Changes.AddRange(DisableServices(c, registry, disablingServices)); break;
                    case RemovalMethod.Uninstall: run.Changes.Add(await UninstallAsync(c, ct)); break;
                    case RemovalMethod.DeleteFiles: run.Changes.Add(DeleteFolders(c)); break;
                }
            }
            catch (Exception ex)
            {
                Log.Error($"GPU debloat: {c.Name}", ex);
                run.Changes.Add(new GpuChange { ComponentId = id, Name = c.Name, Method = c.Method, Target = c.Target, Success = false, Message = TweakEngine.Friendly(ex) });
            }
            Save(run); // after every component: uninstalls take minutes, and the original values must survive a crash meanwhile
        }
        Save(run);
        foreach (var ch in run.Changes) Log.Info($"GPU debloat {run.RunId}: {ch.Name} [{ch.Method}] {(ch.Success ? "OK" : "FAILED")}: {ch.Message}");
        return run;
    }

    /// <summary>Puts back every reversible change of a run that hasn't been restored yet.</summary>
    public static async Task<GpuDebloatRun> RestoreAsync(string runId, RegistryAccess registry, CancellationToken ct = default)
    {
        using var gate = Acquire();
        var run = Load(runId) ?? throw new InvalidOperationException("That set of changes wasn't found.");
        foreach (var ch in run.Changes.Where(c => c.CanRestore))
        {
            try
            {
                switch (ch.Method)
                {
                    case RemovalMethod.DisableService:
                        if (ch.Snapshot != null) registry.Restore(ch.Snapshot);
                        if (ch.PreviousRunning)
                        {
                            try
                            {
                                using var sc = new ServiceController(ch.Target);
                                if (sc.Status != ServiceControllerStatus.Running) { sc.Start(); sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30)); }
                            }
                            catch (Exception ex) { ch.Message = $"Start type restored; it starts at the next restart ({ex.Message})."; }
                        }
                        break;
                    case RemovalMethod.DisableTask:
                        if (ch.PreviousTaskEnabled == true)
                        {
                            var r = await ProcessRunner.RunAsync("schtasks.exe", $"/Change /TN \"{ch.Target}\" /Enable", TimeSpan.FromSeconds(30), ct: ct);
                            if (!r.Ok) throw new InvalidOperationException(r.Combined);
                        }
                        break;
                    case RemovalMethod.DisableStartup:
                    case RemovalMethod.RegistrySetting:
                        if (ch.Snapshot != null) registry.Restore(ch.Snapshot);
                        break;
                }
                ch.Restored = true;
            }
            catch (Exception ex)
            {
                Log.Error($"GPU restore: {ch.Name}", ex);
                ch.Message = "Restore failed: " + TweakEngine.Friendly(ex);
            }
        }
        Save(run);
        return run;
    }

    // ---------- Operations ----------

    private static async Task<List<GpuChange>> DisableTasksAsync(GpuComponent c, CancellationToken ct)
    {
        var list = new List<GpuChange>();
        var tasks = GpuScanner.ParseTasks((await ProcessRunner.RunAsync("schtasks.exe", "/query /xml", TimeSpan.FromSeconds(60), ct: ct)).Output);
        foreach (var path in c.Target.Split('\n'))
        {
            var task = tasks.FirstOrDefault(t => t.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            var change = new GpuChange { ComponentId = c.Id, Name = $"{c.Name} ({path.TrimStart('\\')})", Method = RemovalMethod.DisableTask, Target = path, PreviousTaskEnabled = task?.Enabled };
            if (task == null) { change.Success = true; change.Message = "Already absent."; }
            else if (!task.Enabled) { change.Success = true; change.Message = "Already disabled."; change.PreviousTaskEnabled = false; }
            else
            {
                var r = await ProcessRunner.RunAsync("schtasks.exe", $"/Change /TN \"{path}\" /Disable", TimeSpan.FromSeconds(30), ct: ct);
                change.Success = r.Ok;
                change.Message = r.Ok ? "Disabled." : "schtasks: " + r.Combined;
            }
            list.Add(change);
        }
        return list;
    }

    private static List<GpuChange> DisableStartup(GpuComponent c, RegistryAccess registry)
    {
        var list = new List<GpuChange>();
        if (c.Id == "amd.startup.rsx")
        {
            var snap = registry.Write(AmdCatalog.RsxStartupKey, "State", "dword", "1");
            list.Add(new GpuChange { ComponentId = c.Id, Name = c.Name, Method = c.Method, Target = c.Target, Snapshot = snap, Success = true, Message = "Disabled. Takes effect at the next sign-in." });
            return list;
        }
        foreach (var target in c.Target.Split('\n'))
        {
            var parts = target.Split("::");
            var snap = registry.Write(parts[0], parts[1], "binary", Convert.ToHexString(Startup.StartupManager.BuildApprovedValue(false)));
            list.Add(new GpuChange { ComponentId = c.Id, Name = $"{c.Name} ({parts[1]})", Method = c.Method, Target = target, Snapshot = snap, Success = true, Message = "Disabled. Takes effect at the next sign-in." });
        }
        return list;
    }

    private static List<GpuChange> SetValues(GpuComponent c, RegistryAccess registry)
    {
        var list = new List<GpuChange>();
        foreach (var target in c.Target.Split('\n'))
        {
            var parts = target.Split("::");
            var snap = registry.Write(parts[0], parts[1], "dword", parts[2]);
            list.Add(new GpuChange { ComponentId = c.Id, Name = $"{c.Name} ({parts[1]})", Method = c.Method, Target = target, Snapshot = snap, Success = true, Message = $"Set to {parts[2]}." });
        }
        return list;
    }

    private static List<GpuChange> DisableServices(GpuComponent c, RegistryAccess registry, HashSet<string> alsoDisabling)
    {
        var list = new List<GpuChange>();
        foreach (var name in c.Target.Split('\n'))
        {
            var state = GpuScanner.ServiceState(name);
            var change = new GpuChange { ComponentId = c.Id, Name = $"{c.Name} ({name})", Method = c.Method, Target = name };
            list.Add(change);
            if (state == null) { change.Success = true; change.Message = "Already absent."; continue; }
            if (state.Value.Start == 4) { change.Success = true; change.Message = "Already disabled."; continue; }

            // Don't break something else: a running service that depends on this one and isn't being disabled too.
            var blockers = DependentsRunning(name).Where(d => !alsoDisabling.Contains(d)).ToList();
            if (blockers.Count > 0)
            {
                change.Success = false;
                change.Message = $"Not changed: {string.Join(", ", blockers)} depend{(blockers.Count == 1 ? "s" : "")} on it and {(blockers.Count == 1 ? "is" : "are")} running.";
                continue;
            }

            change.PreviousStart = state.Value.Start;
            change.PreviousRunning = state.Value.Running;
            change.Snapshot = registry.Write($@"HKLM\SYSTEM\CurrentControlSet\Services\{name}", "Start", "dword", "4");
            change.Success = true;
            if (!state.Value.Running) { change.Message = "Disabled."; continue; }
            var isDriver = (state.Value.Type & 0x3) != 0; // kernel or file system driver
            if (isDriver)
            {
                change.RestartRequired = true;
                change.Message = "Disabled. Drivers stop at the next restart.";
                continue;
            }
            try
            {
                using var sc = new ServiceController(name);
                if (sc.CanStop) { sc.Stop(); sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30)); change.Message = "Disabled and stopped."; }
                else { change.RestartRequired = true; change.Message = "Disabled. It stops at the next restart."; }
            }
            catch (Exception ex)
            {
                change.RestartRequired = true;
                change.Message = $"Disabled. It couldn't be stopped now ({ex.Message}), so it stops at the next restart.";
            }
        }
        return list;
    }

    private static IEnumerable<string> DependentsRunning(string name)
    {
        try
        {
            using var sc = new ServiceController(name);
            return sc.DependentServices.Where(d => d.Status != ServiceControllerStatus.Stopped).Select(d => d.ServiceName).ToList();
        }
        catch (InvalidOperationException) { return []; }
    }

    private static async Task<GpuChange> UninstallAsync(GpuComponent c, CancellationToken ct)
    {
        var change = new GpuChange { ComponentId = c.Id, Name = c.Name, Method = c.Method, Target = c.Target };
        var program = GpuScanner.ReadProgram(c.Target);
        if (program == null) { change.Success = true; change.Message = "Already uninstalled."; return change; }

        int exit;
        if (program.WindowsInstaller && Guid.TryParse(program.KeyName, out var code))
        {
            // Windows Installer packages uninstall silently through msiexec, the documented way.
            var r = await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), $"/x {code:B} /qn /norestart", TimeSpan.FromMinutes(30), ct: ct);
            exit = r.TimedOut ? -1 : r.ExitCode;
        }
        else
        {
            var command = program.QuietUninstallString ?? program.UninstallString;
            if (string.IsNullOrWhiteSpace(command)) { change.Success = false; change.Message = "It has no uninstaller registered with Windows."; return change; }
            var (file, args) = SplitCommand(command);
            if (!File.Exists(file)) { change.Success = false; change.Message = $"Its uninstaller wasn't found: {file}"; return change; }
            // The vendor's own uninstaller, with its own window when it has no silent mode, so the user sees what it does.
            var psi = new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = program.QuietUninstallString != null };
            ReadOnlySession.Guard("start programs");
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("The uninstaller didn't start.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(30));
            try { await p.WaitForExitAsync(timeout.Token); exit = p.ExitCode; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { exit = -1; }
        }

        var still = GpuScanner.ReadProgram(c.Target) != null;
        change.RestartRequired = exit is 3010 or 1641;
        if (exit == -1) { change.Success = false; change.Message = "The uninstaller didn't finish within 30 minutes."; }
        else if (!still) { change.Success = true; change.Message = "Uninstalled" + (change.RestartRequired ? ". Restart to finish." : "."); }
        else if (exit is 0 or 3010 or 1641) { change.Success = false; change.Message = "The uninstaller finished but it's still installed. It may have been cancelled, or it finishes after a restart."; change.RestartRequired = true; }
        else { change.Success = false; change.Message = $"The uninstaller reported error {exit}; it's still installed."; }
        return change;
    }

    /// <summary>Splits a registered command line into the program and its arguments.</summary>
    public static (string File, string Args) SplitCommand(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            if (end > 0) return (command[1..end], command[(end + 1)..].Trim());
        }
        var exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0) return (command[..(exe + 4)], command[(exe + 4)..].Trim());
        var space = command.IndexOf(' ');
        return space > 0 ? (command[..space], command[(space + 1)..]) : (command, "");
    }

    private static GpuChange DeleteFolders(GpuComponent c)
    {
        var change = new GpuChange { ComponentId = c.Id, Name = c.Name, Method = c.Method, Target = c.Target };
        // Only the folders the catalog names, never a path from anywhere else.
        var allowed = GpuCatalog.Find(c.Id)?.Folders.Select(Environment.ExpandEnvironmentVariables).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        long freed = 0, failed = 0;
        foreach (var folder in c.Target.Split('\n'))
        {
            if (!allowed.Contains(folder)) { failed++; Log.Warn($"GPU debloat: refused to delete {folder}, not a catalog folder"); continue; }
            if (!Directory.Exists(folder)) continue;
            foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                try
                {
                    var len = f.Length;
                    f.Attributes = FileAttributes.Normal;
                    f.Delete();
                    freed += len;
                }
                catch { failed++; }
            }
            try { Directory.Delete(folder, recursive: true); } catch { /* files in use stay; reported below */ }
        }
        change.Success = failed == 0;
        change.Message = $"Freed {Maintenance.FormatBytes(freed)}." + (failed > 0 ? $" {failed} file(s) were in use or protected and were left." : "");
        return change;
    }

    // ---------- Records ----------

    public static void Save(GpuDebloatRun run) => Json.Save(Path.Combine(RunsFolder, run.RunId + ".json"), run);

    public static GpuDebloatRun? Load(string runId)
    {
        if (runId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || runId.Contains("..")) return null;
        return Json.LoadStored<GpuDebloatRun>(Path.Combine(RunsFolder, runId + ".json"));
    }

    public static List<GpuDebloatRun> Runs()
    {
        if (!Directory.Exists(RunsFolder)) return [];
        return Directory.EnumerateFiles(RunsFolder, "*.json").Select(f => Json.Load<GpuDebloatRun>(f)).Where(r => r != null).Select(r => r!)
            .OrderByDescending(r => r.Started).ToList();
    }

    /// <summary>
    /// A named semaphore rather than a mutex: the work awaits, so it can finish on a different thread from the one
    /// that took the lock, and a mutex can only be released by its owning thread.
    /// </summary>
    internal static IDisposable Acquire()
    {
        var gate = Open();
        if (gate == null || !gate.WaitOne(TimeSpan.Zero))
        {
            gate?.Dispose();
            throw new InvalidOperationException("Another GPU driver operation is already running. Wait for it to finish.");
        }
        return new Releaser(gate);
    }

    /// <summary>Null when the elevated worker holds it: Windows doesn't let a normal process open what an elevated one made.</summary>
    private static Semaphore? Open()
    {
        try { return new Semaphore(1, 1, MutexName); }
        catch (UnauthorizedAccessException) { return null; }
    }

    public static bool IsBusy()
    {
        using var gate = Open();
        if (gate == null || !gate.WaitOne(TimeSpan.Zero)) return true;
        gate.Release();
        return false;
    }

    private sealed class Releaser(Semaphore gate) : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 1) return;
            try { gate.Release(); } catch (SemaphoreFullException) { }
            gate.Dispose();
        }
    }
}
