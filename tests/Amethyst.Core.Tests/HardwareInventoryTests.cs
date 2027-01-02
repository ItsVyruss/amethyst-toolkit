using Amethyst.Core.Gpu;
using Amethyst.Core.HardwareInfo;
using Amethyst.Core.SystemInfo;

namespace Amethyst.Core.Tests;

/// <summary>Hardware detection on made-up PCs, and one read-only pass over the PC the tests run on.</summary>
public class HardwareInventoryTests
{
    private static string Fact(HwCard c, string label) => c.Facts.Concat(c.More).Single(f => f.Label == label).Text;

    [Fact]
    public void Nothing_reported_is_said_and_never_guessed()
    {
        HwCard[] empty = [HardwareInventory.CpuCard(new()), HardwareInventory.GpuCard(new() { Name = "Card" }), HardwareInventory.DisplayCard(new()), HardwareInventory.BoardCard(new()), .. HardwareInventory.MemoryCards(0, ([], 0), null),
            HardwareInventory.StorageCard(new(0, "Disk", "Drive", "", 0, "", DiskHealth.Unknown, "The drive didn't answer", null)), HardwareInventory.NetworkCard(new("NIC", "", "", false, null, null, null, null, null, null))];
        foreach (var c in empty)
        {
            Assert.NotEmpty(c.Title);
            Assert.All(c.Facts.Concat(c.More), f => Assert.NotEmpty(f.Text));
            Assert.DoesNotContain(c.Facts, f => f.Text.StartsWith("0 ") || f.Text.Contains("Unknown,"));
        }
        Assert.Equal("Not reported", Fact(empty[0], "Cores"));
        Assert.Contains("kernel driver", Fact(empty[4], "Timings"));
    }

    [Fact]
    public void A_known_pc_reads_well()
    {
        var gpu = HardwareInventory.GpuCard(new() { Name = "NVIDIA GeForce RTX 5070 Ti", Vendor = GpuVendor.Nvidia, VideoMemory = 16L << 30, DriverVersion = "617.14", WindowsDriverVersion = "32.0.16.1714", Link = (1, 16), MaxLink = (5, 16) });
        Assert.Equal("NVIDIA", Fact(gpu, "Manufacturer"));
        Assert.Contains("617.14", gpu.Summary);
        Assert.Contains("PCIe 5.0 x16", Fact(gpu, "Connection"));
        var amd = HardwareInventory.GpuCard(new() { Name = "AMD Radeon RX 9070 XT", Vendor = GpuVendor.Amd, Architecture = "RDNA 4", ArchitectureFromName = true });
        Assert.Contains("from the product name", Fact(amd, "Architecture"));
        Assert.Contains("NVIDIA's driver", Fact(amd, "Video BIOS"));
        var memory = HardwareInventory.MemoryCards(32L << 30, ([new("DIMM_A2", 16L << 30, "DDR5", 6000, "Maker", "Part"), new("DIMM_B2", 16L << 30, "DDR5", 6000, "Maker", "Part")], 4), 256L << 30).ToList();
        Assert.Equal(3, memory.Count);
        Assert.Equal("2 of 4 used", Fact(memory[0], "Slots"));
        Assert.Equal("6000 MT/s", Fact(memory[0], "Speed"));
    }

    [Theory]
    [InlineData("ROG STRIX X870E-E GAMING WIFI", "X870E", "from the board's name")]
    [InlineData("MAG B650 TOMAHAWK WIFI", "B650", "from the board's name")]
    [InlineData("0KM92T", null, null)]
    public void The_chipset_says_where_it_came_from(string board, string? chipset, string? source) => Assert.Equal((chipset, source), HardwareInventory.FindChipset(board, ["AMD SMBus"]));

    [Fact]
    public void Intels_chipset_comes_from_the_pci_bus() => Assert.Equal(("Intel Z790", "from its PCI devices"), HardwareInventory.FindChipset("Board", ["Intel(R) LPC Controller/eSPI Controller (Z790) - 7A04"]));

    [Fact]
    public void A_part_that_fails_leaves_the_others_alone()
    {
        var s = HardwareInventory.Read("x", "X", () => throw new InvalidOperationException("no answer"));
        Assert.Equal("no answer", s.Error);
        Assert.Empty(s.Cards);
    }

    [Fact]
    public void Firmware_fields_past_the_end_are_missing_not_zero()
    {
        // One structure: type 2, 8 bytes, maker "Acme", product "To Be Filled By O.E.M.", then the end marker.
        var s = Smbios.Parse([2, 8, 1, 0, 1, 2, 0, 9, .. "Acme\0To Be Filled By O.E.M.\0\0"u8, 127, 4, 2, 0, 0, 0]);
        var b = s.Single(x => x.Type == 2);
        Assert.Equal("Acme", b.Text(4));
        Assert.Null(b.Text(5)); // filler
        Assert.Null(b.Text(6)); // none
        Assert.Null(b.Text(7)); // points past the strings
        Assert.Null(b.DWord(6));
        Assert.Empty(Smbios.Parse([2, 200, 1])); // cut short
    }

    private static byte[] Edid()
    {
        var e = new byte[128];
        new byte[] { 0, 255, 255, 255, 255, 255, 255, 0 }.CopyTo(e, 0);
        (e[8], e[9]) = (0x04, 0x72); // "ACR"
        e[17] = 34; // 2024
        (e[21], e[22]) = (60, 34);
        byte[] name = [0, 0, 0, 0xFC, 0, .. "Test 27\n     "u8], range = [0, 0, 0, 0xFD, 0, 48, 165, 30, 250, 60, 0, 10, 32, 32, 32, 32, 32, 32];
        name.CopyTo(e, 54);
        range.CopyTo(e, 72);
        e[127] = (byte)-e.Sum(b => b);
        return e;
    }

    [Fact]
    public void A_screens_own_description_is_read()
    {
        var i = EdidInfo.Parse(Edid())!;
        Assert.Equal("Test 27", i.Name);
        Assert.Equal(2024, i.Year);
        Assert.Equal((48, 165), i.Range);
        Assert.Null(i.Vrr); // a range alone isn't variable refresh
        Assert.InRange(i.DiagonalInches!.Value, 27, 27.5);
        Assert.Null(EdidInfo.Parse(null));
        Assert.Null(EdidInfo.Parse(new byte[10]));
    }

    [Theory]
    [InlineData("PCI\\VEN_10DE&DEV_2C05&SUBSYS_1", 0x10DE, 0x2C05)]
    [InlineData("ROOT\\BasicDisplay", null, null)]
    public void Pci_ids(string id, int? vendor, int? device) => Assert.Equal((vendor, device), GpuReader.PciIds(id));

    [Fact]
    public void This_pc_is_read_without_errors()
    {
        var i = HardwareInventory.Get(refresh: true);
        Assert.Equal(["cpu", "gpu", "memory", "board", "storage", "network", "windows"], i.Sections.Select(s => s.Key));
        Assert.All(i.Sections, s => Assert.Null(s.Error));
        Assert.NotEqual("Not reported", Fact(i.Section("cpu").Cards[0], "Threads"));
        Assert.Contains("Processor", i.ToText());
        _ = BuildHardware.Detect();
        _ = InstalledDriver.ReadNvidia();
    }
}
