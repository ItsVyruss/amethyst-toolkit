namespace Amethyst.Core.Infrastructure;

/// <summary>
/// For tools that draw the interface without being allowed to touch the PC (see tools/UiSnap). Once on, everything that
/// could change Windows refuses: registry writes, jobs, the administrator worker, starting programs and the NVIDIA driver
/// interface. It can't be turned off again, and the app itself never turns it on.
/// </summary>
public static class ReadOnlySession
{
    public static bool Active { get; private set; }

    public static void Begin() => Active = true;

    /// <exception cref="InvalidOperationException">This session may only look.</exception>
    public static void Guard(string what)
    {
        if (Active) throw new InvalidOperationException($"This is a read-only preview, so it doesn't {what}.");
    }
}
