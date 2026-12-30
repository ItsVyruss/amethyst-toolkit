using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Nvidia;

/// <summary>Public, read-only facts about the NVIDIA driver for the UI.</summary>
public static class NvidiaDriver
{
    public static bool IsAvailable(out string reason) => Nvapi.IsAvailable(out reason);

    public static string? Version
    {
        get
        {
            try { return Nvapi.IsAvailable(out _) ? Nvapi.GetDriverVersion() : null; }
            catch (Exception ex) { Log.Warn("NVIDIA driver version: " + ex.Message); return null; }
        }
    }
}
