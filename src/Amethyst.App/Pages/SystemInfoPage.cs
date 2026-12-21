using System.Text;
using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.SystemInfo;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

public sealed class SystemInfoPage : UserControl
{
    private SystemSummary? _info;

    public SystemInfoPage()
    {
        var (root, body, actions) = Layout.Page("System Information", "Hardware and Windows details, read once when you open this page.");
        actions.Children.Add(Layout.Button("Copy to clipboard", "Secondary", (s, _) => { if (_info != null) { Clipboard.SetText(Text(_info)); ((Button)s).Content = "Copied"; } }, "Copy every line as plain text, e.g. for a support request", "\uE8C8"));
        Content = root;
        Loaded += async (_, _) =>
        {
            body.Children.Add(Layout.Empty("Reading this PC…", "\uE895"));
            _info = await Task.Run(SystemInfoService.Collect);
            body.Children.Clear();
            body.Children.Add(Layout.Facts(Rows(_info).ToList()));
        };
    }

    private static IEnumerable<(string Label, string Value)> Rows(SystemSummary s)
    {
        yield return ("Windows", s.Windows);
        yield return ("Edition", s.Edition);
        yield return ("Computer name", s.ComputerName);
        yield return ("Processor", s.Cpu);
        yield return ("Cores / threads", $"{s.Cores} / {s.Threads}");
        yield return ("Memory", Maintenance.FormatBytes(s.MemoryBytes));
        foreach (var d in System.IO.DriveInfo.GetDrives().Where(d => d is { DriveType: System.IO.DriveType.Fixed, IsReady: true }))
            yield return ("Drive " + d.Name.TrimEnd('\\'), $"{Maintenance.FormatBytes(d.AvailableFreeSpace)} free of {Maintenance.FormatBytes(d.TotalSize)} ({d.DriveFormat})");
        foreach (var g in s.Gpus)
            yield return ("Graphics", $"{g.Name}\nDriver {g.DriverVersion}{(g.NvidiaVersion != null ? $" (NVIDIA {g.NvidiaVersion})" : "")}");
        yield return ("Motherboard", s.Motherboard);
        yield return ("BIOS", s.Bios);
        yield return ("Uptime", $"{(int)s.Uptime.TotalDays}d {s.Uptime.Hours}h {s.Uptime.Minutes}m");
        yield return ("Administrator", Admin.IsElevated ? "Yes" : "No");
    }

    private static string Text(SystemSummary s)
    {
        var sb = new StringBuilder();
        foreach (var (l, v) in Rows(s)) sb.AppendLine($"{l}: {v.Replace("\n", " | ")}");
        return sb.ToString();
    }
}
