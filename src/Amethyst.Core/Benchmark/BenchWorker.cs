using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Benchmark;

public interface IBenchExecutor
{
    Task<BenchResult> RunAsync(BenchStep step, Action<BenchProgress> report, CancellationToken ct);
}

/// <summary>A line from the test process to the app: progress, or the result at the end.</summary>
internal sealed record WorkerMessage(BenchProgress? Progress, BenchResult? Result);

/// <summary>
/// Runs each test in a process of its own: another copy of Amethyst, without a window. A driver crash or a faulty overclock then ends that
/// process and not the app, memory is given back at once, and every test starts from the same state. The process belongs to a job that Windows
/// closes with the app, so nothing keeps running when Amethyst is closed or crashes.
/// </summary>
public sealed class BenchProcess : IBenchExecutor
{
    public const string Argument = "--bench-worker";
    private readonly string _exe, _arguments;

    public BenchProcess() : this(AppPaths.ExePath!, Argument) { }
    internal BenchProcess(string exe, string arguments) => (_exe, _arguments) = (exe, arguments);

    /// <summary>How long it may stay silent before it counts as hung. Every test reports at least once per measurement.</summary>
    internal static TimeSpan Silence(BenchStep step)
    {
        var s = BenchCatalog.Clamp(step);
        return TimeSpan.FromSeconds(90 + (BenchCatalog.Find(s.TestId)!.Sustained ? 0 : s.Seconds!.Value * 2));
    }

    public async Task<BenchResult> RunAsync(BenchStep step, Action<BenchProgress> report, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo(_exe, _arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
        };
        using var job = new KillWithApp();
        ReadOnlySession.Guard("start programs");
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("The test process couldn't be started.");
        job.Add(p);
        BenchResult? result = null;
        var stopped = false;
        string? hung = null;
        try
        {
            await p.StandardInput.WriteLineAsync(JsonSerializer.Serialize(step, Json.Compact));
            await p.StandardInput.FlushAsync(CancellationToken.None);
            var silence = Silence(step);
            while (true)
            {
                var line = p.StandardOutput.ReadLineAsync(CancellationToken.None).AsTask();
                try { await line.WaitAsync(stopped ? TimeSpan.FromSeconds(8) : silence, stopped ? CancellationToken.None : ct); }
                catch (OperationCanceledException)
                {
                    // Asked nicely first, so that it can clean up after itself. The read that is under way goes on.
                    stopped = true;
                    try { await p.StandardInput.WriteLineAsync("stop"); await p.StandardInput.FlushAsync(CancellationToken.None); } catch (IOException) { }
                    try { await line.WaitAsync(TimeSpan.FromSeconds(8), CancellationToken.None); } catch (TimeoutException) { break; }
                }
                catch (TimeoutException) { hung = stopped ? null : $"The test didn't respond for {silence.TotalSeconds:0} seconds and was ended."; break; }
                if (line.Result is not { } text) break;
                WorkerMessage? m;
                try { m = JsonSerializer.Deserialize<WorkerMessage>(text, Json.Compact); } catch (JsonException) { continue; }
                if (m?.Progress is { } progress && !stopped) report(progress);
                if (m?.Result is { } r) { result = r; break; }
            }
            if (result != null || hung == null && !stopped) await p.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException) { Log.Warn("Test process: " + ex.Message); }
        finally
        {
            if (!p.HasExited) try { p.Kill(true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { Log.Warn("Ending the test process: " + ex.Message); }
        }
        if (result != null) return result;
        p.WaitForExit(5000);
        var t = BenchCatalog.Find(step.TestId)!;
        var status = stopped ? ResultStatus.Cancelled : ResultStatus.Failed;
        var message = stopped ? "Stopped before it finished." : hung ?? $"The test process ended unexpectedly (code 0x{(p.HasExited ? p.ExitCode : 0):X8}). A crash like this can come from a driver, or from an unstable overclock or undervolt.";
        if (!stopped) Log.Error($"Benchmark {step.TestId}: {message}");
        return new BenchResult { TestId = t.Id, Category = t.Category, Title = t.Title, EngineVersion = t.Version, Status = status, Message = message };
    }

    // ---------- Inside the test process ----------

    /// <summary>What "--bench-worker" runs. Takes one step from its input, writes lines of JSON to its output and ends.</summary>
    public static int WorkerMain()
    {
        SetErrorMode(0x3); // no crash windows
        // Full speed even if Amethyst's window is in the background, and no sleep in the middle of a long run.
        Diagnostics.QuietMode.SetEfficiency(false);
        SetThreadExecutionState(0x80000003); // continuous, system and display required
        try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Normal; } catch (System.ComponentModel.Win32Exception) { }
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        return Serve(input, output);
    }

    internal static int Serve(TextReader input, TextWriter output)
    {
        BenchStep? step;
        try { step = JsonSerializer.Deserialize<BenchStep>(input.ReadLine() ?? "", Json.Compact); } catch (JsonException) { return 2; }
        if (step == null || BenchCatalog.Find(step.TestId) is not { Runnable: true }) return 2;
        var stop = new CancellationTokenSource();
        // "stop", or the end of the input because the app is gone.
        new Thread(() => { try { input.ReadLine(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException) { } stop.Cancel(); }) { IsBackground = true }.Start();
        var gate = new object();
        void Send(WorkerMessage m)
        {
            lock (gate)
                try { output.WriteLine(JsonSerializer.Serialize(m, Json.Compact)); } catch (Exception ex) when (ex is IOException or ObjectDisposedException) { stop.Cancel(); }
        }
        var result = BenchEngines.Run(step, p => Send(new(p.Value is { } v && !double.IsFinite(v) ? p with { Value = null } : p, null)), stop.Token);
        Send(new(null, result));
        return 0;
    }

    [DllImport("kernel32.dll")] private static extern uint SetErrorMode(uint mode);
    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint state);
}

/// <summary>A Windows job whose processes are ended when its handle closes, whichever way that happens.</summary>
internal sealed class KillWithApp : IDisposable
{
    private IntPtr _job;

    public KillWithApp()
    {
        _job = CreateJobObjectW(IntPtr.Zero, null);
        var info = new ExtendedLimit { Basic = { Flags = 0x2000 } }; // kill on close
        if (_job != IntPtr.Zero && !SetInformationJobObject(_job, 9, ref info, (uint)Marshal.SizeOf<ExtendedLimit>())) Log.Warn("Benchmark job: error " + Marshal.GetLastWin32Error());
    }

    public void Add(Process p)
    {
        if (_job == IntPtr.Zero || !AssignProcessToJobObject(_job, p.Handle)) Log.Warn("Benchmark job: error " + Marshal.GetLastWin32Error());
    }

    public void Dispose() { if (_job != IntPtr.Zero) CloseHandle(_job); _job = IntPtr.Zero; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimit { public long ProcessTime, JobTime; public uint Flags; public nuint MinSet, MaxSet; public uint Active; public nuint Affinity; public uint Priority, Scheduling; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimit { public BasicLimit Basic; public ulong R1, W1, O1, R2, W2, O2; public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObjectW(IntPtr security, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimit info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
