using Amethyst.Core.Bios;

namespace Amethyst.Core.Tests;

/// <summary>What stops an imported or saved BIOS preset from changing risky settings unnoticed.</summary>
public class BiosPresetGuardTests
{
    private static readonly BiosHardware Ryzen = new() { CpuVendor = "AMD", CpuName = "AMD Ryzen 7 9800X3D 8-Core Processor", BiosVendor = "American Megatrends International, LLC." };

    /// <summary>
    /// Amethyst ships no BIOS presets: every one comes from the user. The BIOS data in the app is the chipset table, the list of
    /// documented values and the optimizer's baseline profiles, which hold no clock, voltage, limit or timing.
    /// </summary>
    [Fact]
    public void No_BIOS_preset_is_built_into_the_app()
    {
        string[] known = ["bios/known-values.json", "bios/chipsets.json", "bios/profiles/"];
        Assert.All(typeof(BiosPresets).Assembly.GetManifestResourceNames().Where(n => n.Contains("bios", StringComparison.OrdinalIgnoreCase)), n => Assert.Contains(known, k => n.Replace('\\', '/').Contains(k, StringComparison.Ordinal)));
        // The maker's own boost may be recommended on, one at a time. Nothing else that counts as overclocking has a value.
        foreach (var s in BiosProfiles.BuiltIn.SelectMany(p => p.Settings).Where(s => s.Values.Count > 0 && s.Names.Any(BiosRisks.IsOverclock)))
        {
            Assert.Equal(BiosPolicy.Review, s.Policy);
            Assert.All(s.Values, v => Assert.Contains(v, new[] { "Enabled", "Enable", "Auto" }));
        }
        Assert.All(BiosPresets.Custom(), p => Assert.True(File.Exists(p.FilePath)));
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
    public void Ordinary_settings_are_not_mistaken_for_overclocking(string name) => Assert.False(BiosRisks.IsOverclock(name), name);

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
}
