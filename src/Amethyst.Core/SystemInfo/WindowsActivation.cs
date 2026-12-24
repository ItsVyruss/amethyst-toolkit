using System.Runtime.InteropServices;

namespace Amethyst.Core.SystemInfo;

/// <summary>Whether this copy of Windows is activated, as Windows' own licensing service reports it. Read-only.</summary>
public static class WindowsActivation
{
    private static readonly Guid WindowsApp = new("55c92734-d682-4d71-983e-d6ec3f16059f");

    [DllImport("slc.dll")] private static extern int SLOpen(out IntPtr handle);
    [DllImport("slc.dll")] private static extern int SLClose(IntPtr handle);
    [DllImport("slc.dll", CharSet = CharSet.Unicode)]
    private static extern int SLGetLicensingStatusInformation(IntPtr handle, ref Guid app, IntPtr product, string? rightName, out uint count, out IntPtr statuses);

    public static string Read()
    {
        if (SLOpen(out var h) != 0) return "Unknown";
        try
        {
            var app = WindowsApp;
            if (SLGetLicensingStatusInformation(h, ref app, IntPtr.Zero, null, out var count, out var list) != 0) return "Unknown";
            try
            {
                // SL_LICENSING_STATUS is 40 bytes: a GUID, then the status. Editions that aren't installed say 0.
                var states = Enumerable.Range(0, (int)count).Select(i => Marshal.ReadInt32(list, i * 40 + 16)).ToList();
                return Describe(states);
            }
            finally { Marshal.FreeHGlobal(list); }
        }
        finally { SLClose(h); }
    }

    internal static string Describe(IReadOnlyCollection<int> states) =>
        states.Contains(1) ? "Activated" : states.Contains(2) ? "Not activated yet (grace period)" : states.Contains(3) ? "Not activated" : states.Count == 0 ? "Unknown" : "Not activated";
}
