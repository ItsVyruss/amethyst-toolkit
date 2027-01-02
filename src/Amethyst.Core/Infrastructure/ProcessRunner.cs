using System.Diagnostics;
using System.Text;

namespace Amethyst.Core.Infrastructure;

public sealed record ProcessResult(int ExitCode, string Output, string Error, bool TimedOut)
{
    public bool Ok => !TimedOut && ExitCode == 0;
    public string Combined => (Output + "\n" + Error).Trim();

    /// <summary>Windows' own words for "access denied", in the language Windows uses, or in English.</summary>
    public bool AccessDenied => Combined.Contains("Access is denied", StringComparison.OrdinalIgnoreCase) || Combined.Contains(AccessDeniedText, StringComparison.OrdinalIgnoreCase);

    private static readonly string AccessDeniedText = new System.ComponentModel.Win32Exception(5).Message.Trim().TrimEnd('.');
}

public static class ProcessRunner
{
    /// <summary>How long to wait for the last output once a program has ended. See <see cref="RunAsync(ProcessStartInfo, TimeSpan?, CancellationToken)"/>.</summary>
    private static readonly TimeSpan OutputGrace = TimeSpan.FromSeconds(3);

    /// <summary>
    /// What Windows' console programs (schtasks, netsh, DISM…) write in: the PC's OEM code page, not UTF-8. Read as UTF-8,
    /// every accented letter of a French or German message is lost.
    /// </summary>
    private static readonly Encoding ConsoleEncoding = Oem();

    private static Encoding Oem()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding((int)GetOEMCP());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return Encoding.UTF8; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    /// <param name="output">What the program writes its output in, when it isn't the PC's console code page.</param>
    public static async Task<ProcessResult> RunAsync(string file, string arguments, TimeSpan? timeout = null, string? workingDirectory = null, Encoding? output = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(file, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = output ?? ConsoleEncoding,
            StandardErrorEncoding = output ?? ConsoleEncoding,
        };
        if (workingDirectory != null) psi.WorkingDirectory = workingDirectory;
        return await RunAsync(psi, timeout, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs a program and collects what it prints. A bare name is resolved by <see cref="SystemPaths"/>. When
    /// <paramref name="timeout"/> passes, the program and everything it started are ended and the result says
    /// TimedOut; when <paramref name="ct"/> is cancelled they are ended too and this throws.
    /// </summary>
    public static async Task<ProcessResult> RunAsync(ProcessStartInfo psi, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ReadOnlySession.Guard("start programs");
        psi.FileName = SystemPaths.Resolve(psi.FileName);
        Log.Info($"Run: {psi.FileName} {psi.Arguments}");
        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        static string Text(StringBuilder b) { lock (b) return b.ToString(); }
        process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (stdout) stdout.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (stderr) stderr.AppendLine(e.Data); };
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        process.Exited += (_, _) => exited.TrySetResult();
        process.Start();
        if (psi.RedirectStandardOutput) process.BeginOutputReadLine();
        if (psi.RedirectStandardError) process.BeginErrorReadLine();
        // Tools that may wait for a key get end-of-input instead of hanging.
        if (psi.RedirectStandardInput) process.StandardInput.Close();

        try
        {
            // No need to come back to the caller's thread here; also keeps callers that block on this from deadlocking.
            await exited.Task.WaitAsync(timeout ?? Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception kex) when (kex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { Log.Warn($"Ending {psi.FileName}: {kex.Message}"); }
            // Its files stay locked until it is really gone; callers delete work folders right after this.
            process.WaitForExit(5000);
            Log.Warn($"{(ex is TimeoutException ? "Timed out" : "Cancelled")}: {psi.FileName}");
            ct.ThrowIfCancellationRequested();
            return new ProcessResult(-1, Text(stdout), Text(stderr), true);
        }
        // The program has ended, but something it started in the background may still hold its output open ("cmd /c
        // start …"). Waiting for the end of the output would then last until that ends too, so it gets a moment only.
        using (var grace = new CancellationTokenSource(OutputGrace))
        {
            try { await process.WaitForExitAsync(grace.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { Log.Info($"{psi.FileName} ended; something it started is still running"); }
        }
        var result = new ProcessResult(process.ExitCode, Text(stdout), Text(stderr), false);
        Log.Info($"Exit {result.ExitCode}: {psi.FileName}");
        return result;
    }

    /// <summary>Starts a program and doesn't wait for it.</summary>
    public static void Start(string file, string arguments, string? workingDirectory = null)
    {
        ReadOnlySession.Guard("start programs");
        var path = SystemPaths.Resolve(file);
        Log.Info($"Start: {path} {arguments}");
        using var _ = Process.Start(new ProcessStartInfo(path, arguments) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workingDirectory ?? "" });
    }

    /// <summary>Runs a PowerShell script without loading the user's profile.</summary>
    public static Task<ProcessResult> PowerShellAsync(string script, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes("$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.Encoding]::UTF8;" + script));
        return RunAsync("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}", timeout, output: Encoding.UTF8, ct: ct);
    }
}
