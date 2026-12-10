using System.Runtime.InteropServices;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Power;

public static partial class PowerService
{
    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr rootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadFriendlyName(IntPtr rootPowerKey, ref Guid schemeGuid, IntPtr subGroup, IntPtr setting, byte[]? buffer, ref uint bufferSize);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr mem);

    /// <summary>
    /// The active power plan, read through the power API (no powercfg.exe). Null if Windows won't say, which a
    /// caller shows as unknown.
    /// </summary>
    public static PowerPlan? ActivePlan()
    {
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0 || ptr == IntPtr.Zero) return null;
            Guid id;
            try { id = Marshal.PtrToStructure<Guid>(ptr); }
            finally { LocalFree(ptr); }

            uint size = 0;
            PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, null, ref size);
            var name = BuiltIn.GetValueOrDefault(id);
            if (size > 0)
            {
                var buffer = new byte[size];
                if (PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, buffer, ref size) == 0)
                    name = System.Text.Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd('\0');
            }
            return new PowerPlan(id, string.IsNullOrWhiteSpace(name) ? id.ToString() : name, true);
        }
        catch (Exception ex)
        {
            Log.Warn("Active power plan: " + ex.Message);
            return null;
        }
    }
}
