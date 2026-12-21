using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Tests;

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
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(RegKey["HKCU\\".Length..], false);
        try { Directory.Delete(DataDir, true); } catch { }
    }
}
