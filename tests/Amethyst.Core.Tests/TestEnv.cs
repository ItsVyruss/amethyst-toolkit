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
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\AmethystToolkitTests", false);
        try { Directory.Delete(DataDir, true); } catch { }
    }
}
