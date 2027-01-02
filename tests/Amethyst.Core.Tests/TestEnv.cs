using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Tests;

/// <summary>
/// Before any test runs: the data folder is a temporary one, so a test that forgets <see cref="TestEnv"/> can't read or
/// change the backups and settings of an Amethyst installed on this PC.
/// </summary>
internal static class NeverTheRealDataFolder
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Set()
    {
        AppPaths.OverrideDataRoot(Path.Combine(Path.GetTempPath(), "amethyst-tests", "shared-" + Environment.ProcessId));
        // AMETHYST_TESTS_READONLY=1: for a PC that must not be touched at all. Tests that write to their own registry key or
        // start a program then fail with "This is a read-only preview" instead of doing it.
        if (Environment.GetEnvironmentVariable("AMETHYST_TESTS_READONLY") == "1") ReadOnlySession.Begin();
    }
}

/// <summary>Points the data folder at a temp directory and gives each test a private HKCU key.</summary>
public sealed class TestEnv : IDisposable
{
    public string DataDir { get; }
    public string RegKey { get; }

    public TestEnv()
    {
        DataDir = Path.Combine(Path.GetTempPath(), "amethyst-tests", Guid.NewGuid().ToString("N"));
        AppPaths.OverrideDataRoot(DataDir);
        RegKey = $@"HKCU\Software\AmethystToolkitTests\{Guid.NewGuid():N}";
    }

    public void Dispose()
    {
        // Only this test's own key: another test run may be using its neighbours.
        if (!ReadOnlySession.Active) Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(RegKey["HKCU\\".Length..], false);
        try { Directory.Delete(DataDir, true); } catch { }
    }
}
