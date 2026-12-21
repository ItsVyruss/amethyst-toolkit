using System.Runtime.InteropServices;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Diagnostics;

/// <summary>
/// Gaming Mode: while a game has the screen, Amethyst starts no checks, downloads or installs and opens nothing on
/// top of it. Detection is one call that asks Windows whether notifications should be held back. It doesn't look at,
/// open, or change any other process, and nothing polls: the question is asked only when Amethyst is about to do
/// something by itself.
/// </summary>
public static class QuietMode
{
    private enum State { NotPresent = 1, Busy = 2, RunningD3DFullScreen = 3, PresentationMode = 4, AcceptsNotifications = 5, QuietTime = 6, App = 7 }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out State state);

    /// <summary>For tests: replaces the question to Windows.</summary>
    internal static Func<bool>? FullScreenOverride { get; set; }

    /// <summary>A full-screen game or app, or presentation mode, is active.</summary>
    public static bool FullScreenAppActive
    {
        get
        {
            if (FullScreenOverride != null) return FullScreenOverride();
            try { return SHQueryUserNotificationState(out var s) == 0 && s is State.Busy or State.RunningD3DFullScreen or State.PresentationMode; }
            catch (Exception ex) { Log.Warn("Gaming Mode: " + ex.Message); return false; }
        }
    }

    public static bool Active => AppSettings.Current.GamingMode switch { "on" => true, "off" => false, _ => FullScreenAppActive };

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottling { public uint Version, ControlMask, StateMask; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr process, int infoClass, ref PowerThrottling info, uint size);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    /// <summary>
    /// Runs Amethyst itself in Windows' efficiency mode while it is in the background, so anything it still does
    /// yields to the app in front. Affects this process only. Not available on older Windows 10, where it does nothing.
    /// </summary>
    public static void SetEfficiency(bool on)
    {
        // Mask 1: execution speed. Setting the control bit without the state bit asks for normal speed.
        var info = new PowerThrottling { Version = 1, ControlMask = 1, StateMask = on ? 1u : 0u };
        SetProcessInformation(GetCurrentProcess(), 4, ref info, (uint)Marshal.SizeOf<PowerThrottling>());
    }
}
