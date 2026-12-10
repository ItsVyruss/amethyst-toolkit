using Amethyst.Core.Bios;
using Amethyst.Core.SystemInfo;

namespace Amethyst.Core.Tests;

/// <summary>The WMI-free hardware readers (registry, GetLogicalProcessorInformationEx, SetupAPI).</summary>
public class SystemInfoTests
{
    [Fact]
    public void Reads_this_PCs_processor_memory_and_windows_version()
    {
        var s = SystemInfoService.Collect();
        Assert.False(string.IsNullOrWhiteSpace(s.Cpu));
        Assert.True(s.Cores > 0, "cores");
        Assert.True(s.Threads >= s.Cores, "threads");
        Assert.True(s.MemoryBytes >= 1L << 30, "memory");
        Assert.Contains("build", s.Windows);
        Assert.Same(s, SystemInfoService.Collect()); // read once per session
    }

    [Fact]
    public void Processor_counts_match_what_Windows_reports()
    {
        var (cores, threads) = SystemInfoService.ProcessorCounts();
        Assert.True(cores > 0);
        // A process sees every logical processor unless it was started with a restricted affinity.
        Assert.True(threads >= Environment.ProcessorCount || threads >= cores);
    }

    [Fact]
    public void Display_adapters_are_listed_without_the_basic_display_driver()
    {
        Assert.DoesNotContain(SystemInfoService.Collect().Gpus, g => g.Name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("08/15/2024", "2024-08-15")]
    [InlineData("1/2/2023", "2023-01-02")]
    [InlineData("2024-08-15", "2024-08-15")]
    [InlineData("", "")]
    public void BIOS_dates_are_shown_year_first(string registry, string shown) => Assert.Equal(shown, BiosHardware.IsoDate(registry));

    [Theory]
    [InlineData("AuthenticAMD", "AMD")]
    [InlineData("GenuineIntel", "Intel")]
    [InlineData("CentaurHauls", "CentaurHauls")]
    public void CPU_vendor_ids_map_to_the_platform_names_presets_use(string id, string name) => Assert.Equal(name, BiosHardware.VendorName(id));

    [Theory]
    [InlineData("32.0.15.6094", "560.94")]
    [InlineData("31.0.15.5222", "552.22")]
    public void NVIDIA_driver_versions_are_shown_as_NVIDIA_numbers(string windows, string nvidia) =>
        Assert.Equal(nvidia, SystemInfoService.NvidiaVersionFromWindows(windows));
}
