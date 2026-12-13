using Amethyst.Core.Bios;

namespace Amethyst.Core.Tests;

/// <summary>The bundled AMD profile, and the overclock guard it relies on (see docs/AMD_BIOS_PROFILE.md).</summary>
public class AmdProfileTests
{
    private static readonly BiosHardware Ryzen = new() { CpuVendor = "AMD", CpuName = "AMD Ryzen 7 9800X3D 8-Core Processor", BiosVendor = "American Megatrends International, LLC." };

    private static BiosPreset Profile() => BiosPresets.Bundled().Single(p => p.Id == "amd");

    [Fact]
    public void The_AMD_profile_never_lists_an_overclocking_or_security_setting()
    {
        var p = Profile();
        Assert.True(p.PreserveOverclocks);
        Assert.Equal("AMD", p.Platform);
        Assert.All(p.Settings, e => Assert.False(BiosRisks.IsOverclock(e.Name), e.Name));
        Assert.All(p.Settings, e => Assert.False(BiosRisks.IsSecurity(e.Name), e.Name));
        Assert.Equal(p.Settings.Count, p.Settings.Select(e => BiosPresets.Normal(e.Name)).Distinct().Count());
    }

    [Fact]
    public void The_AMD_profile_leaves_boot_mode_onboard_devices_and_idle_states_alone()
    {
        var names = Profile().Settings.Select(e => e.Name.ToLowerInvariant()).ToList();
        foreach (var banned in new[] { "sata mode", "csm", "fast boot", "secure boot", "tpm", "integrated graphics", "hd audio", "azalia",
                                       "wi-fi", "usb support", "global c-state control", "power supply idle control", "srat", "sync flood",
                                       "maximum payload", "maximum read request", "target speed", "gen mode", "gen switch" })
            Assert.DoesNotContain(names, n => n.Contains(banned));
    }

    [Fact]
    public void Resizable_BAR_starts_unticked()
    {
        var p = Profile();
        Assert.All(p.Settings.Where(e => e.Section?.Contains("Resizable BAR") == true), e => Assert.True(e.OptIn, e.Name));
        Assert.Equal(2, p.Settings.Count(e => e.OptIn));
    }

    [Theory]
    [InlineData("CPU Base Clock")]
    [InlineData("BCLK Clock")]
    [InlineData("Precision Boost Overdrive")]
    [InlineData("PBO Limits")]
    [InlineData("Curve Optimizer Magnitude")]
    [InlineData("CPU Core Ratio")]
    [InlineData("CPU Core Voltage")]
    [InlineData("CPU LLC")]
    [InlineData("VDDIO Voltage")]
    [InlineData("SoC/Uncore OC Voltage (VDD_SOC)")]
    [InlineData("DRAM Frequency")]
    [InlineData("Infinity Fabric Frequency and Dividers")]
    [InlineData("FCLK Frequency")]
    [InlineData("UCLK DIV1 MODE")]
    [InlineData("EXPO Profile")]
    [InlineData("Extreme Memory Profile(X.M.P)")]
    [InlineData("Tcl")]
    [InlineData("Trfc1")]
    [InlineData("DRAM Timing Control")]
    [InlineData("Memory Context Restore")]
    [InlineData("Power Down Enable")]
    [InlineData("Core Performance Boost")]
    [InlineData("APBDIS")]
    [InlineData("FCH Spread Spectrum")]
    public void Overclocking_and_memory_training_settings_are_recognised(string name) => Assert.True(BiosRisks.IsOverclock(name), name);

    [Theory]
    [InlineData("CPPC")]
    [InlineData("DF Cstates")]
    [InlineData("ASPM")]
    [InlineData("PSPP Policy")]
    [InlineData("Re-Size BAR Support")]
    [InlineData("Clock Power Management(CLKREQ#)")]
    [InlineData("Network Stack Driver Support")]
    public void Profile_settings_are_not_mistaken_for_overclocking(string name) => Assert.False(BiosRisks.IsOverclock(name), name);

    [Fact]
    public void A_preset_that_preserves_overclocks_skips_one_even_if_it_lists_it()
    {
        var current = NvramScript.Parse(BiosTests.Fixture());
        var preset = new BiosPreset
        {
            Platform = "AMD", PreserveOverclocks = true,
            Settings = [new() { Name = "CPU Base Clock", Value = "101" }, new() { Name = "Global C-state Control", Value = "Disabled" }],
        };
        var check = BiosPresets.Check(preset, current, Ryzen);
        Assert.Equal(PresetEntryStatus.NotEditable, check.Entries[0].Status);
        Assert.Empty(check.Entries[0].Changes);
        Assert.Equal(PresetEntryStatus.WillChange, check.Entries[1].Status);
        Assert.DoesNotContain(check.Changes, c => c.Name == "CPU Base Clock");

        // Without the flag the same entry would be changed, so the guard is what stops it.
        preset.PreserveOverclocks = false;
        Assert.Contains(BiosPresets.Check(preset, current, Ryzen).Changes, c => c.Name == "CPU Base Clock");
    }

    [Fact]
    public void An_imported_preset_offers_overclocking_settings_unticked_with_a_reason()
    {
        var current = NvramScript.Parse(BiosTests.Fixture());
        var preset = new BiosPreset
        {
            Platform = "AMD",
            Settings = [new() { Name = "CPU Base Clock", Value = "101" }, new() { Name = "Global C-state Control", Value = "Disabled" }],
        };
        var changes = BiosPresets.Check(preset, current, Ryzen).Changes;
        var clock = Assert.Single(changes, c => c.Name == "CPU Base Clock");
        Assert.False(clock.Include);
        Assert.True(clock.OptIn);
        Assert.Equal(BiosPresets.OverclockOptIn, clock.OptInReason);
        Assert.All(changes.Where(c => c.Name != "CPU Base Clock"), c => Assert.True(c.Include));

        // Bundled presets were reviewed setting by setting: the broad match doesn't untick their entries.
        preset.Bundled = true;
        Assert.True(BiosPresets.Check(preset, current, Ryzen).Changes.Single(c => c.Name == "CPU Base Clock").Include);
    }

    [Fact]
    public void An_opt_in_entry_is_offered_unticked()
    {
        var current = NvramScript.Parse(BiosTests.Fixture());
        var preset = new BiosPreset { Platform = "AMD", Settings = [new() { Name = "Power Down Enable", Value = "Enabled", OptIn = true }] };
        var changes = BiosPresets.Check(preset, current, Ryzen).Changes;
        Assert.NotEmpty(changes);
        Assert.All(changes, c => Assert.True(c.OptIn && !c.Include));
    }

    [Fact]
    public void Against_a_BIOS_without_these_settings_the_profile_changes_nothing()
    {
        // The test fixture has none of the profile's settings: every entry must be reported as not found, never guessed.
        var check = BiosPresets.Check(Profile(), NvramScript.Parse(BiosTests.Fixture()), Ryzen);
        Assert.Empty(check.Changes);
        Assert.All(check.Entries, e => Assert.Equal(PresetEntryStatus.NotFound, e.Status));
        Assert.Equal(PresetFit.Incompatible, check.Fit);
    }
}
