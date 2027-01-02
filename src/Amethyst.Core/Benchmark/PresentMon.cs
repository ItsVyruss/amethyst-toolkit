using System.Diagnostics;
using System.Security.Principal;
using Amethyst.Core.Elevation;
using Amethyst.Core.Gpu;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Benchmark;

public sealed record RunningGame(int ProcessId, string Name, string Title);

/// <summary>Records a game's frame times with PresentMon. The worker finds the program and checks its signature again for itself.</summary>
public sealed class FrameCaptureJob : OperationJob
{
    /// <summary>Path of PresentMon's console program, chosen by the user.</summary>
    public string PresentMon { get; set; } = "";
    public int ProcessId { get; set; }
    public int Seconds { get; set; }
    /// <summary>Time to get back into the game before recording starts.</summary>
    public int Delay { get; set; }
    /// <summary>Names the output and the file that asks it to stop.</summary>
    public string CaptureId { get; set; } = "";
}

/// <summary>
/// PresentMon (Intel, MIT licence) watches the events Windows itself writes when a program shows a frame, and puts nothing into the game.
/// It isn't shipped with Amethyst: the user downloads it and picks the file. Only a copy signed by Intel is run.
/// </summary>
public static class PresentMonCapture
{
    public const string Website = "https://github.com/GameTechDev/PresentMon/releases", Signer = "Intel Corporation";
    private const string Session = "AmethystCapture";
    public const int MinSeconds = 10, MaxSeconds = 1800;

    /// <summary>Windows lets administrators and members of Performance Log Users listen to these events.</summary>
    public static bool NeedsAdmin
    {
        get
        {
            using var me = WindowsIdentity.GetCurrent();
            return !Admin.IsElevated && !new WindowsPrincipal(me).IsInRole(new SecurityIdentifier("S-1-5-32-559"));
        }
    }

    /// <summary>Programs with a window, which a game has.</summary>
    public static List<RunningGame> Programs()
    {
        var list = new List<RunningGame>();
        foreach (var p in Process.GetProcesses())
            using (p)
                try { if (p.Id != Environment.ProcessId && p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle is { Length: > 0 } t) list.Add(new(p.Id, p.ProcessName, t)); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return list.OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    internal static string FileFor(string id, string extension) =>
        Guid.TryParseExact(id, "N", out _) ? Path.Combine(BenchStore.Captures, id + extension) : throw new ArgumentException("Invalid capture id.");

    internal static string Arguments(int processId, int seconds, int delay, string output) =>
        $"--process_id {processId} --output_file \"{output}\" --delay {delay} --timed {seconds} --terminate_after_timed --terminate_on_proc_exit --session_name {Session} --stop_existing_session --no_console_stats";

    public static async Task<FrameCapture> RecordAsync(string presentMon, RunningGame game, int seconds, int delay, CancellationToken ct)
    {
        var job = new FrameCaptureJob { Title = "Record frame times", PresentMon = presentMon, ProcessId = game.ProcessId, Seconds = Math.Clamp(seconds, MinSeconds, MaxSeconds), Delay = Math.Clamp(delay, 0, 60), CaptureId = Guid.NewGuid().ToString("N") };
        string csv = FileFor(job.CaptureId, ".csv"), stop = FileFor(job.CaptureId, ".stop");
        try
        {
            // The worker may run with administrator rights, where this side can't end it. A file tells it to.
            using var _ = ct.Register(() => { try { File.WriteAllText(stop, ""); } catch (IOException ex) { Log.Warn("Stopping the recording: " + ex.Message); } });
            var r = await Elevated.RunAsync(job, NeedsAdmin, CancellationToken.None);
            ct.ThrowIfCancellationRequested();
            if (r.Error != null) throw new InvalidOperationException(r.Error);
            if (!File.Exists(csv)) throw new InvalidOperationException("PresentMon recorded no frames. The game has to be running and drawing while it records.");
            var c = await Task.Run(() => CaptureFile.Read(csv), CancellationToken.None);
            return new FrameCapture { Application = c.Application.Length > 0 ? c.Application : game.Name + ".exe", Source = "PresentMon", FrameMs = c.FrameMs, Details = c.Details, Sensors = c.Sensors };
        }
        finally
        {
            foreach (var f in new[] { csv, stop }) try { File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Recording: " + ex.Message); }
        }
    }

    /// <summary>Runs in the worker.</summary>
    internal static async Task<TweakResult> RunJobAsync(FrameCaptureJob job)
    {
        string csv = FileFor(job.CaptureId, ".csv"), stop = FileFor(job.CaptureId, ".stop");
        int seconds = Math.Clamp(job.Seconds, MinSeconds, MaxSeconds), delay = Math.Clamp(job.Delay, 0, 60);
        var work = Path.Combine(AppPaths.Sub("benchmarks", "work"), job.CaptureId);
        // Run from a copy in a folder of its own, so that nothing placed next to the original is loaded with it.
        FileGuard.CreatePrivateFolder(work);
        try
        {
            var exe = Path.Combine(work, "PresentMon.exe");
            File.Copy(job.PresentMon, exe);
            using var guard = new FileGuard([exe]);
            if (Authenticode.Verify(exe, Signer) is { Valid: false } bad) throw new InvalidOperationException("PresentMon wasn't run. " + bad.Message);
            var output = Path.Combine(work, "frames.csv");
            using var ended = new CancellationTokenSource();
            var run = ProcessRunner.RunAsync(new ProcessStartInfo(exe, Arguments(job.ProcessId, seconds, delay, output)) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true }, TimeSpan.FromSeconds(seconds + delay + 30), ended.Token);
            while (await Task.WhenAny(run, Task.Delay(500)) != run)
            {
                if (!File.Exists(stop)) continue;
                // Ending PresentMon by force would leave its recording running in Windows, so a second one closes it properly.
                await CloseSessionAsync(exe, work);
                if (await Task.WhenAny(run, Task.Delay(5000)) != run) ended.Cancel();
                break;
            }
            ProcessResult r;
            try { r = await run; } catch (OperationCanceledException) { return new("capture", "Recording", false, "Stopped."); }
            if (r.TimedOut) await CloseSessionAsync(exe, work);
            if (!File.Exists(output)) throw new InvalidOperationException("PresentMon recorded nothing. " + (r.Combined.Length > 0 ? r.Combined : $"It ended with code {r.ExitCode}."));
            File.Copy(output, csv);
            return new("capture", "Recording", true, "");
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Recording folder: " + ex.Message); }
        }
    }

    private static Task<ProcessResult> CloseSessionAsync(string exe, string work) =>
        ProcessRunner.RunAsync(new ProcessStartInfo(exe, $"--terminate_existing_session --session_name {Session}") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true }, TimeSpan.FromSeconds(10));
}
