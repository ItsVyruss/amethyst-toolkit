using System.Text.Json;
using System.Text.RegularExpressions;
using Amethyst.Core.Bios;

namespace Amethyst.Core.Tests;

/// <summary>The AM5 preset never touches memory, voltages or an existing overclock (see docs/AM5_PROFILES.md).</summary>
public class Am5ProfileTests
{
    private static BiosPreset Profile() => BiosPresets.Bundled().Single(p => p.Id == "am5-extreme");

    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AmethystToolkit.sln"))) dir = dir.Parent;
        return Path.Combine([dir!.FullName, .. parts]);
    }

    [Fact]
    public void Lists_no_protected_or_security_setting()
    {
        using var policy = JsonDocument.Parse(File.ReadAllText(RepoFile("tools", "bios", "am5-policy.json")));
        var isProtected = new Regex(policy.RootElement.GetProperty("protectedName").GetString()!, RegexOptions.IgnoreCase);
        foreach (var name in new[] { "DRAM Frequency", "Tcl", "TrdrdScL", "FCLK Frequency", "VDDG IOD Voltage", "VDD_SOC", "CPU LLC", "EXPO Profile", "Memory Context Restore", "DF Cstates", "Precision Boost Overdrive", "Address Hash Bank", "TX DFE Taps", "RX2D_TrainOpt", "tCCD_L", "Tref", "Read Drift Adjustment P0", "PHY VrefDAC0 P0", "BankSwapMode", "CPU Spread Spectrum Clocking" })
            Assert.Matches(isProtected, name);

        var p = Profile();
        // Off so FCH Spread Spectrum can be changed: the app-wide guard refuses it. It is the only exception.
        Assert.False(p.PreserveOverclocks);
        Assert.All(p.Settings, e =>
        {
            Assert.DoesNotMatch(isProtected, e.Name);
            Assert.Equal(e.Name == "FCH Spread Spectrum", BiosRisks.IsOverclock(e.Name));
            Assert.False(BiosRisks.IsSecurity(e.Name), e.Name);
            Assert.False(string.IsNullOrWhiteSpace(e.Note) || string.IsNullOrWhiteSpace(e.Section), e.Name);
        });
        Assert.Equal(p.Settings.Count, p.Settings.Select(e => BiosPresets.Normal(e.Name)).Distinct().Count());
    }

    [Theory]
    [InlineData("AMD Ryzen 7 7800X3D 8-Core Processor", true)]
    [InlineData("AMD Ryzen 9 9950X3D 16-Core Processor", true)]
    [InlineData("AMD Ryzen 5 7500F 6-Core Processor", true)]
    [InlineData("AMD Ryzen 7 5800X3D 8-Core Processor", false)]
    [InlineData("AMD Ryzen 7 7840HS w/ Radeon 780M Graphics", false)]
    public void Fits_AM5_desktop_processors_only(string cpu, bool fits)
    {
        var script = NvramScript.Parse("Setup Question\t= PM L1 SS\r\nToken\t=01\r\nOffset\t=01\r\nWidth\t=01\r\nOptions\t=[00]Disabled\r\n         *[0F]Auto\r\n");
        var check = BiosPresets.Check(Profile(), script, new BiosHardware { CpuVendor = "AMD", CpuName = cpu });
        Assert.Equal(fits, check.Blocker == null);
        if (fits) Assert.Equal("PM L1 SS: Auto → Disabled", Assert.Single(check.Changes).Describe());
    }
}
