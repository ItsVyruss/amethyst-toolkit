using System.Diagnostics;
using System.Text;

namespace Amethyst.Core.Infrastructure;

public sealed record ProcessResult(int ExitCode, string Output, string Error, bool TimedOut)
{
    public bool Ok => !TimedOut && ExitCode == 0;
    public string Combined => (Output + "\n" + Error).Trim();
}

public static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(string file, string arguments, TimeSpan? timeout = null, string? workingDirectory = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(file, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (workingDirectory != null) psi.WorkingDirectory = workingDirectory;
        return await RunAsync(psi, timeout, ct).ConfigureAwait(false);
    }

    public static async Task<ProcessResult> RunAsync(ProcessStartInfo psi, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        Log.Info($"Run: {psi.FileName} {psi.Arguments}");
        using var process = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (stdout) stdout.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (stderr) stderr.AppendLine(e.Data); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        // Tools that may wait for a key get end-of-input instead of hanging.
        if (psi.RedirectStandardInput) process.StandardInput.Close();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeout != null) cts.CancelAfter(timeout.Value);
        try
        {
            // No need to come back to the caller's thread here; also keeps callers that block on this from deadlocking.
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            Log.Warn($"Timed out or cancelled: {psi.FileName}");
            return new ProcessResult(-1, stdout.ToString(), stderr.ToString(), true);
        }
        process.WaitForExit();
        var result = new ProcessResult(process.ExitCode, stdout.ToString(), stderr.ToString(), false);
        Log.Info($"Exit {result.ExitCode}: {psi.FileName}");
        return result;
    }

    /// <summary>Runs a PowerShell script without loading the user's profile.</summary>
    public static Task<ProcessResult> PowerShellAsync(string script, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes("$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.Encoding]::UTF8;" + script));
        return RunAsync("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}", timeout, ct: ct);
    }
}
