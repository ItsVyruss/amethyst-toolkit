using Amethyst.Core.Infrastructure;
using Amethyst.Core.Network;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Elevation;

/// <summary>Fixed commands that may need elevation. Arguments are validated, never passed through raw.</summary>
public static class SystemCommands
{
    public static async Task<TweakResult> RunAsync(string kind, Dictionary<string, string> args, CancellationToken ct)
    {
        switch (kind)
        {
            case "setDns":
            {
                var index = int.Parse(args["interfaceIndex"]);
                var servers = (args.GetValueOrDefault("servers") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                await DnsService.SetAsync(index, servers);
                var label = servers.Length == 0 ? "automatic (DHCP)" : string.Join(", ", servers);
                return new("dns", "DNS servers", true, $"DNS set to {label}");
            }
            case "restartExplorer":
            {
                await ProcessRunner.RunAsync("taskkill.exe", "/f /im explorer.exe", TimeSpan.FromSeconds(20), ct: ct);
                if (!Admin.IsElevated)
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe") { UseShellExecute = true });
                    return new("explorer", "Explorer", true, "Explorer restarted");
                }
                return await RestartShellUnelevatedAsync(ct);
            }
            case "startupToggle":
            {
                var entry = Startup.StartupManager.List().FirstOrDefault(e => e.ApprovedKey == args["approvedKey"] && e.ApprovedValue == args["approvedValue"])
                            ?? throw new InvalidOperationException("That startup entry no longer exists.");
                var enable = args["enabled"] == "true";
                Startup.StartupManager.SetEnabled(entry, enable);
                var now = Startup.StartupManager.List().First(e => e.ApprovedKey == entry.ApprovedKey && e.ApprovedValue == entry.ApprovedValue);
                return new("startup", entry.Name, now.Enabled == enable, now.Enabled == enable ? (enable ? "Enabled" : "Disabled") : "Windows did not keep the change");
            }
            default:
                return new(kind, kind, false, "Unknown command");
        }
    }

    private const string ShellTask = "Amethyst Toolkit Restart Explorer";

    /// <summary>
    /// Amethyst is running as administrator, so an explorer.exe started from here would be an elevated shell, and
    /// every program opened from the taskbar or Start would run as administrator too. Windows restarts a shell
    /// that was ended (Winlogon's AutoRestartShell) at the user's normal level, so wait for that first; if it
    /// doesn't happen, start Explorer through a one-off scheduled task that runs with limited rights.
    /// </summary>
    private static async Task<TweakResult> RestartShellUnelevatedAsync(CancellationToken ct)
    {
        if (await WaitForShellAsync(TimeSpan.FromSeconds(8), ct))
            return new("explorer", "Explorer", true, "Explorer restarted");

        var user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
        if (!user.Contains('"'))
        {
            var created = await ProcessRunner.RunAsync("schtasks.exe",
                $"/create /f /tn \"{ShellTask}\" /tr explorer.exe /sc once /st 00:00 /it /rl limited /ru \"{user}\"", TimeSpan.FromSeconds(20), ct: ct);
            if (created.Ok)
            {
                try
                {
                    var run = await ProcessRunner.RunAsync("schtasks.exe", $"/run /tn \"{ShellTask}\"", TimeSpan.FromSeconds(20), ct: ct);
                    if (run.Ok && await WaitForShellAsync(TimeSpan.FromSeconds(8), ct))
                        return new("explorer", "Explorer", true, "Explorer restarted");
                }
                finally
                {
                    await ProcessRunner.RunAsync("schtasks.exe", $"/delete /f /tn \"{ShellTask}\"", TimeSpan.FromSeconds(20));
                }
            }
            else Log.Warn("Could not create the Explorer restart task: " + created.Combined);
        }

        // Last resort: a desktop is better than none, but say why it may be elevated.
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe") { UseShellExecute = true });
        return new("explorer", "Explorer", true,
            "Explorer restarted, but from an administrator window, so it may be running as administrator. Sign out and back in to return it to normal.");
    }

    private static async Task<bool> WaitForShellAsync(TimeSpan timeout, CancellationToken ct)
    {
        var session = System.Diagnostics.Process.GetCurrentProcess().SessionId;
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            var running = System.Diagnostics.Process.GetProcessesByName("explorer");
            var found = running.Any(p => p.SessionId == session);
            foreach (var p in running) p.Dispose();
            if (found) return true;
            await Task.Delay(250, ct);
        }
        return false;
    }
}
