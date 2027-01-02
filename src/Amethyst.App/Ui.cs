using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Amethyst.Core;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Tweaks;

namespace Amethyst.App;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

public static class Brushes2
{
    public static Brush Get(string key) => (Brush)Application.Current.Resources[key];
    public static Brush Ok => Get("Status.Ok");
    public static Brush Warn => Get("Status.Warn");
    public static Brush Bad => Get("Status.Bad");
    public static Brush Muted => Get("Text.Muted");
    public static Brush Accent => Get("Accent.Text");
}

public static class Native
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Dark native title bar, coloured to match the sidebar on Windows 11.</summary>
    public static void DarkTitleBar(Window window)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        var on = 1;
        DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));      // DWMWA_USE_IMMERSIVE_DARK_MODE
        var caption = 0x000C0A0A;                                  // COLORREF for #0A0A0C
        DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int)); // DWMWA_CAPTION_COLOR (Win11; ignored on Win10)
        var border = 0x002E2727;                                   // #27272E
        DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int));  // DWMWA_BORDER_COLOR
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    /// <summary>Physical memory in use and in total, read once (no polling). Null if Windows won't say.</summary>
    public static (ulong Used, ulong Total)? Memory()
    {
        var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref m) && m.TotalPhys > 0 ? (m.TotalPhys - m.AvailPhys, m.TotalPhys) : null;
    }

    public static void Open(string target)
    {
        try { ReadOnlySession.Guard("open other programs"); Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { Dialog.Show(null, "Could not open", ex.Message, DialogKind.Error); }
    }

    /// <summary>
    /// Opens a Windows Settings page, or a program from System32 by its full path so nothing else with that name can
    /// be started instead.
    /// </summary>
    public static void Open(Amethyst.Core.Library.Tool t)
    {
        if (t.Kind == Amethyst.Core.Library.ToolKind.WindowsSettings) { Open(t.Target); return; }
        try { ReadOnlySession.Guard("open other programs"); Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, t.Target), t.Args ?? "") { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { } // the administrator prompt was declined
        catch (Exception ex) { Dialog.Show(null, "Could not open " + t.Name, ex.Message, DialogKind.Error); }
    }

    public static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        Open(folder);
    }
}

public static class ClipboardText
{
    /// <summary>Another program can hold the clipboard for a moment, which makes WPF throw. Says so instead of failing silently.</summary>
    public static bool Copy(Window owner, string text)
    {
        try { Clipboard.SetDataObject(text, true); return true; }
        catch (ExternalException ex)
        {
            Log.Warn("Clipboard: " + ex.Message);
            Dialog.Show(owner, "Couldn't copy", "Another program is using the clipboard. Try again in a moment.", DialogKind.Warning);
            return false;
        }
    }
}

/// <summary>Shared flow for running a job: confirm restore point, elevate if needed, show honest results.</summary>
public static class Jobs
{
    public static async Task<JobResult?> RunAsync(Window? owner, OperationJob job, bool needsAdmin, bool wantsRestorePoint, IProgress<JobProgress>? progress = null)
    {
        job.CreateRestorePoint = false;
        if (wantsRestorePoint && AppSettings.Current.CreateRestorePoints)
        {
            var choice = Dialog.Ask(owner, "Create a restore point first?",
                "A System Restore point lets you undo this with Windows' own tools. It can take a minute or two, and some PCs and virtual machines can't create one. Amethyst keeps its own backup of every value it changes either way.",
                "Create restore point", "Skip");
            if (choice == null) return null;
            job.CreateRestorePoint = choice.Value;
        }
        try
        {
            var result = await Elevated.RunAsync(job, needsAdmin || job.CreateRestorePoint, progress: progress);
            if (result.RestorePointFailed)
            {
                var go = Dialog.Confirm(owner, "Restore point not created",
                    (result.RestorePointMessage ?? "Windows could not create a restore point.") +
                    "\n\nNothing has been changed yet. Amethyst still keeps its own backup of every value it changes. Continue without a restore point?",
                    "Continue", DialogKind.Warning);
                if (!go) return null;
                job.CreateRestorePoint = false;
                result = await Elevated.RunAsync(job, needsAdmin, progress: progress);
            }
            return result;
        }
        catch (ElevationCancelledException ex)
        {
            Dialog.Show(owner, "Cancelled", ex.Message, DialogKind.Info);
            return null;
        }
        catch (Exception ex)
        {
            // E.g. the worker couldn't be started or its files written. Reported here, so every caller gets its
            // controls back instead of the error escaping mid-way.
            Log.Error($"Running '{job.Title}' failed", ex);
            Dialog.Show(owner, job.Title, "It could not be run: " + ex.Message + "\n\nNothing was reported as changed. Details are in the log.", DialogKind.Error);
            return null;
        }
    }

    /// <summary>Shows a results dialog only listing failures in detail; successes are summarised.</summary>
    public static void ShowResults(Window? owner, string title, JobResult result, string? extra = null)
    {
        if (result.Error != null)
        {
            Dialog.Show(owner, title, result.Error, DialogKind.Error);
            return;
        }
        var ok = result.Results.Where(r => r.Success).ToList();
        var failed = result.Results.Where(r => !r.Success).ToList();
        var lines = new List<string>();
        if (result.RestorePointMessage != null && !result.RestorePointFailed) lines.Add(result.RestorePointMessage);
        lines.AddRange(failed.Select(f => $"Failed: {f.Name}. {f.Message}"));
        lines.AddRange(ok.Select(s => $"{s.Name}: {(string.IsNullOrEmpty(s.Message) ? "done" : s.Message)}"));
        if (extra != null) lines.Add(extra);
        var heading = failed.Count == 0 ? $"{ok.Count} change{(ok.Count == 1 ? "" : "s")} completed." : $"{failed.Count} of {result.Results.Count} did not complete.";
        Dialog.Show(owner, title, heading, failed.Count == 0 ? DialogKind.Success : DialogKind.Warning, lines);
    }

    public static string RestartNote(IEnumerable<Tweak> tweaks)
    {
        var r = tweaks.Select(t => t.Restart).Where(x => x != RestartRequirement.None).Distinct().ToList();
        if (r.Contains(RestartRequirement.Reboot)) return "Restart your PC for every change to take effect.";
        if (r.Contains(RestartRequirement.SignOut)) return "Sign out and back in for every change to take effect.";
        if (r.Contains(RestartRequirement.Explorer)) return "Restart Explorer (button at the top of the page) to see every change.";
        if (r.Contains(RestartRequirement.App)) return "Restart the app for changes to take effect.";
        return "";
    }
}
