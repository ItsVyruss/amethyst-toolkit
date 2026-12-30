using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Amethyst.Core.Diagnostics;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.SystemInfo;

public sealed record ReportRow(string Label, string Value);
public sealed record ReportSection(string Title, List<ReportRow> Rows);

/// <summary>
/// Everything the System Information page shows, as sections of label and value, so the page, the clipboard and both export
/// formats can't disagree. It holds no computer name, user name, serial number or address: it's meant to be posted.
/// </summary>
public sealed class SystemReport
{
    public DateTime Taken { get; init; } = DateTime.Now;
    public List<ReportSection> Sections { get; init; } = [];

    public static SystemReport Read()
    {
        var s = SystemInfoService.Collect();
        return new SystemReport
        {
            Sections = new[]
            {
                Section("Windows", () => WindowsRows(s)), Section("Processor", () => Processor(s)), Section("Memory", () => Memory(s)), Section("Graphics", () => Graphics(s)), Section("Screens", Screens),
                Section("Storage", Storage), Section("Motherboard and BIOS", () => Board(s)), Section("Checks", Checks), Section("Amethyst", Amethyst),
            }.Where(x => x.Rows.Count > 0).ToList(),
        };
    }

    /// <summary>One part that can't be read says so and leaves the rest alone.</summary>
    private static ReportSection Section(string title, Func<IEnumerable<ReportRow?>> read)
    {
        try { return new(title, read().OfType<ReportRow>().Where(r => r.Value.Length > 0).ToList()); }
        catch (Exception ex)
        {
            Log.Warn($"System report, {title}: {ex.Message}");
            return new(title, [new("Couldn't be read", ex.Message)]);
        }
    }

    private static IEnumerable<ReportRow?> WindowsRows(SystemSummary s)
    {
        yield return new("Version", s.Windows);
        yield return new("Edition", s.Edition);
        yield return new("Architecture", RuntimeInformation.OSArchitecture switch { Architecture.X64 => "64-bit (x64)", Architecture.Arm64 => "64-bit (ARM64)", Architecture.X86 => "32-bit (x86)", var a => a.ToString() });
        yield return new("Activation", WindowsActivation.Read());
        yield return new("Uptime", $"{(int)s.Uptime.TotalDays}d {s.Uptime.Hours}h {s.Uptime.Minutes}m");
    }

    private static IEnumerable<ReportRow?> Processor(SystemSummary s)
    {
        yield return new("Model", s.Cpu);
        yield return new("Cores and threads", $"{s.Cores} cores, {s.Threads} threads");
        yield return new("Base speed", Hardware.CpuMhz is { } mhz ? $"{mhz / 1000.0:0.0} GHz" : "");
        yield return new("Identifier", $"{Hardware.CpuIdentifier}");
    }

    private static IEnumerable<ReportRow?> Memory(SystemSummary s)
    {
        yield return new("Installed", Maintenance.FormatBytes(s.MemoryBytes));
        var (modules, slots) = MemoryModules.Read();
        if (modules.Count == 0) yield break;
        yield return new("Slots", $"{modules.Count} of {slots} used");
        foreach (var m in modules)
            yield return new(m.Slot.Length > 0 ? m.Slot : "Module", string.Join(", ", new[] { $"{Maintenance.FormatBytes(m.Bytes)} {m.Type}".Trim(), m.SpeedMts is { } v ? $"running at {v} MT/s" : "", $"{m.Maker} {m.Part}".Trim() }.Where(x => x.Length > 0)));
    }

    private static IEnumerable<ReportRow?> Graphics(SystemSummary s)
    {
        if (s.Gpus.Count == 0) yield return new("Graphics card", "Not detected");
        foreach (var g in s.Gpus)
            yield return new(g.Name, $"Driver {(g.NvidiaVersion != null ? $"{g.NvidiaVersion} ({g.DriverVersion})" : g.DriverVersion)}" + (g.DriverDate.Length > 0 ? $" from {g.DriverDate}" : "") + (g.MemoryBytes is > 0 and var m ? $", {Maintenance.FormatBytes(m)} memory" : ""));
        if (GpuSensors.Read() is { TemperatureC: { } t }) yield return new(s.Gpus.Count > 1 ? "Temperature, hottest" : "Temperature", $"{t:0} °C when this was read");
    }

    private static IEnumerable<ReportRow?> Screens() => Checkup.SystemChecks.Displays().Select(d => new ReportRow(char.ToUpperInvariant(d.Name[0]) + d.Name[1..],
        $"{d.Width} × {d.Height} at {d.Hz} Hz{(d.Hz + 1 < d.MaxHz ? $" (can show {d.MaxHz} Hz at this resolution)" : "")}"));

    private static IEnumerable<ReportRow?> Storage()
    {
        foreach (var d in StorageDevices.List())
            yield return new($"Disk {d.Number}", $"{d.Model}, {d.Kind}, {Maintenance.FormatBytes(d.Bytes)}{(d.Letters.Length > 0 ? $" ({d.Letters})" : "")}. Health: {d.Health.ToString().ToLowerInvariant()}");
        foreach (var d in DriveInfo.GetDrives().Where(d => d is { DriveType: DriveType.Fixed, IsReady: true }))
            yield return new("Drive " + d.Name[..1], $"{Maintenance.FormatBytes(d.AvailableFreeSpace)} free of {Maintenance.FormatBytes(d.TotalSize)} ({d.DriveFormat})");
    }

    private static IEnumerable<ReportRow?> Board(SystemSummary s)
    {
        yield return new("Motherboard", s.Motherboard);
        yield return new("BIOS", $"{s.Bios}{(Hardware.Bios("BIOSReleaseDate") is { Length: > 0 } d ? $" ({Bios.BiosHardware.IsoDate(d)})" : "")}");
        yield return new("Secure Boot", Hardware.SecureBoot switch { true => "On", false => "Off", _ => "Not supported, or the PC starts in legacy mode" });
    }

    private static IEnumerable<ReportRow?> Checks() => HealthChecks.Read().Select(c => new ReportRow(c.Title, c.Detail));

    private static IEnumerable<ReportRow?> Amethyst()
    {
        yield return new("Version", AppInfo.Version + (AppPaths.IsPortable ? " (portable)" : ""));
        yield return new("Administrator", Admin.IsElevated ? "Yes" : "No");
        var engine = new TweakEngine();
        var applied = DefinitionCatalog.Default.Categories.SelectMany(c => c.Tweaks).Where(t => t.Kind == TweakKind.Toggle && !t.Retired && engine.Evaluate(t).Status == TweakStatus.Applied).Select(t => t.Name).ToList();
        yield return new("Tweaks in place", applied.Count == 0 ? "None" : $"{applied.Count}: {string.Join(", ", applied)}");
    }

    public string ToText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Amethyst Toolkit system report, {Taken:yyyy-MM-dd HH:mm}");
        foreach (var s in Sections)
        {
            sb.AppendLine().AppendLine(s.Title);
            foreach (var r in s.Rows) sb.AppendLine($"  {r.Label}: {r.Value.ReplaceLineEndings(" ")}");
        }
        return sb.ToString();
    }

    public string ToJson() => JsonSerializer.Serialize(new
    {
        app = "Amethyst Toolkit", version = AppInfo.Version, taken = Taken.ToString("s"),
        sections = Sections.Select(s => new { title = s.Title, items = s.Rows.Select(r => new { name = r.Label, value = r.Value }) }),
    }, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
}
