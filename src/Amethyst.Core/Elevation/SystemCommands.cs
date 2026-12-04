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
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe") { UseShellExecute = true });
                return new("explorer", "Explorer", true, "Explorer restarted");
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
}
