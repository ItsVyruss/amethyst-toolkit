using Amethyst.Core.Infrastructure;
using Amethyst.Core.Nvidia;

namespace Amethyst.Core.Tests;

/// <summary>Read-only checks against the real driver. They pass trivially on PCs without an NVIDIA GPU.</summary>
public class NvidiaDriverTests
{
    [Fact]
    public void Reads_driver_version_and_base_profile()
    {
        if (!Nvapi.IsAvailable(out _)) return;
        var version = Nvapi.GetDriverVersion();
        Assert.Matches(@"^\d{3}\.\d{2}$", version);
        var session = Nvapi.CreateSession();
        try
        {
            Nvapi.LoadSettings(session);
            var info = Nvapi.GetProfileInfo(session, Nvapi.GetBaseProfile(session));
            Assert.False(string.IsNullOrEmpty(info.Name));
            Assert.Equal(IntPtr.Zero, Nvapi.FindProfileByName(session, "Amethyst profile that does not exist " + Guid.NewGuid()));
        }
        finally { Nvapi.DestroySession(session); }
        var profiles = NvidiaApplier.ReadFromDriver(["Base Profile"]);
        Assert.Single(profiles);
        Console.WriteLine($"Driver {version}, Base Profile has {profiles[0].Settings.Count} user settings, elevated={Admin.IsElevated}");
    }
}
