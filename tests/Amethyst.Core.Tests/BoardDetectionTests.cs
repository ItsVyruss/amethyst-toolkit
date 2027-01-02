using System.Text;
using Amethyst.Core.Bios;

namespace Amethyst.Core.Tests;

public class BoardDetectionTests
{
    internal static BoardFacts Am5(string maker = "ASUSTeK COMPUTER INC.", string model = "TUF GAMING B650-PLUS WIFI", string bios = "3042") => new()
    {
        Maker = maker, Model = model, Revision = "Rev 1.xx", BiosVendor = "American Megatrends Inc.", BiosVersion = bios, BiosDate = "2026-08-01", CpuName = "AMD Ryzen 7 7800X3D", CpuVendor = "AMD",
        CpuIdentifier = "AMD64 Family 25 Model 97 Stepping 2", SocketCode = 0x49,
    };

    internal static BoardFacts Z790() => new()
    {
        Maker = "Micro-Star International Co., Ltd.", Model = "MPG Z790 EDGE WIFI (MS-7D91)", Revision = "1.0", BiosVendor = "American Megatrends International, LLC.", BiosVersion = "1.E3", CpuName = "Intel Core i7-14700K", CpuVendor = "Intel",
        CpuIdentifier = "Intel64 Family 6 Model 183 Stepping 1", SocketCode = 0x40, IntelPci = ["7A04", "1533"],
    };

    [Theory]
    [InlineData("ASUSTeK COMPUTER INC.", "ASUS")]
    [InlineData("ASUS", "ASUS")]
    [InlineData("ASRock", "ASRock")]
    [InlineData("Micro-Star International Co., Ltd.", "MSI")]
    [InlineData("MSI", "MSI")]
    [InlineData("Gigabyte Technology Co., Ltd.", "Gigabyte")]
    [InlineData("GIGA-BYTE TECHNOLOGY CO., LTD.", "Gigabyte")]
    [InlineData("BIOSTAR Group", "Biostar")]
    [InlineData("Example Boards Co., Ltd.", "Example Boards")]
    [InlineData("Default string", "")]
    [InlineData("To Be Filled By O.E.M.", "")]
    public void Makers_are_written_one_way(string raw, string expected) => Assert.Equal(expected, BoardDetection.NormalizeMaker(raw));

    [Fact]
    public void Model_keys_ignore_spelling_but_never_merge_two_boards()
    {
        Assert.Equal(BoardDetection.ModelKey("TUF GAMING B650-PLUS WIFI"), BoardDetection.ModelKey("tuf gaming  b650 plus wifi"));
        Assert.NotEqual(BoardDetection.ModelKey("TUF GAMING B650-PLUS WIFI"), BoardDetection.ModelKey("TUF GAMING B650-PLUS"));
        Assert.NotEqual(BoardDetection.ModelKey("B650M Pro RS"), BoardDetection.ModelKey("B650 Pro RS"));
        Assert.Equal(("MPG Z790 EDGE WIFI", "MS-7D91"), BoardDetection.NormalizeModel("MPG Z790 EDGE WIFI (MS-7D91)"));
    }

    [Fact]
    public void Amd_and_intel_boards_are_recognised()
    {
        var a = BoardDetection.Identify(Am5());
        Assert.Equal(("ASUS", "B650", "AM5", "Zen 4", ""), (a.Maker, a.Chipset, a.Platform, a.CpuArchitecture, a.Revision));
        Assert.False(a.Ambiguous);
        var i = BoardDetection.Identify(Z790());
        Assert.Equal(("MSI", "Z790", "LGA1700", "Raptor Lake", "MS-7D91", "1.0"), (i.Maker, i.Chipset, i.Platform, i.CpuArchitecture, i.BoardCode, i.Revision));
        Assert.Contains("own id", i.ChipsetSource);
    }

    [Theory]
    [InlineData("X670E Taichi", "X670E", "AM5")]
    [InlineData("ROG STRIX X670E-E GAMING WIFI", "X670E", "AM5")]
    [InlineData("B650E AORUS ELITE X AX ICE", "B650E", "AM5")]
    [InlineData("B650M Pro RS", "B650", "AM5")]
    [InlineData("X870E Nova WiFi", "X870E", "AM5")]
    public void Similar_chipset_names_are_kept_apart(string model, string chipset, string platform)
    {
        var id = BoardDetection.Identify(Am5("ASRock", model));
        Assert.Equal((chipset, platform), (id.Chipset, id.Platform));
    }

    [Fact]
    public void Am4_board()
    {
        var id = BoardDetection.Identify(Am5("Gigabyte Technology Co., Ltd.", "B550 AORUS ELITE V2") with { CpuIdentifier = "AMD64 Family 25 Model 33 Stepping 2", SocketCode = 0x31 });
        Assert.Equal(("Gigabyte", "B550", "AM4", "Zen 3", false), (id.Maker, id.Chipset, id.Platform, id.CpuArchitecture, id.Ambiguous));
    }

    [Fact]
    public void Contradictions_stop_the_automatic_choice()
    {
        // The name says Z790, the chipset itself says B760.
        var id = BoardDetection.Identify(Z790() with { IntelPci = ["7A06"] });
        Assert.True(id.Ambiguous);
        Assert.Equal(["B760", "Z790"], id.Candidates.Order());
        Assert.Equal("", id.Chipset);
        // The user's answer settles it; an answer that isn't a candidate doesn't.
        Assert.Equal(("B760", false), (BoardDetection.Identify(id.Facts, "B760").Chipset, BoardDetection.Identify(id.Facts, "B760").Ambiguous));
        Assert.True(BoardDetection.Identify(id.Facts, "X870").Ambiguous);
        // An AM5 name with an AM4 socket.
        Assert.True(BoardDetection.Identify(Am5() with { SocketCode = 0x31 }).Ambiguous);
    }

    [Fact]
    public void An_unknown_board_is_unknown_and_not_guessed()
    {
        var id = BoardDetection.Identify(new BoardFacts { Maker = "Default string", Model = "Default string", CpuVendor = "AMD", CpuIdentifier = "AMD64 Family 99 Model 1 Stepping 0" });
        Assert.Equal(("", "", "", "", "", false), (id.Maker, id.Model, id.Chipset, id.Platform, id.CpuArchitecture, id.Ambiguous));
    }

    [Theory]
    [InlineData("ASUS", "1003", "3042", -1)]
    [InlineData("ASUS", "0805", "805", 0)]
    [InlineData("ASRock", "3.20", "3.15", 1)]
    [InlineData("ASRock", "3.20", "3.3", null)]
    [InlineData("Gigabyte", "F32", "F32b", 1)]
    [InlineData("Gigabyte", "F9", "F10", -1)]
    [InlineData("Gigabyte", "FA", "F10", null)]
    [InlineData("MSI", "1.90", "1.E3", -1)]
    [InlineData("MSI", "1.E31", "1.E3", null)]
    [InlineData("Example", "1.2.3", "1.2", null)]
    [InlineData("Example", "abc", "abd", null)]
    public void Bios_versions_are_compared_the_makers_way_or_not_at_all(string maker, string a, string b, int? expected)
    {
        var r = BiosVersions.Compare(maker, a, b);
        Assert.Equal(expected, r is { } n ? Math.Sign(n) : null);
    }

    [Fact]
    public void The_smbios_table_fills_in_what_windows_left_out()
    {
        static byte[] Structure(byte type, byte[] body, params string[] strings) => [type, (byte)(body.Length + 4), 1, 0, .. body, .. strings.SelectMany(s => Encoding.ASCII.GetBytes(s + "\0")), .. (strings.Length == 0 ? new byte[] { 0, 0 } : [0])];
        var cpu = new byte[0x1A - 4];
        cpu[0x19 - 4] = 0x49;
        byte[] table = [.. Structure(0, [1, 2, 0, 0, 3], "American Megatrends Inc.", "3042", "08/01/2026"), .. Structure(2, [1, 2, 3], "ASUSTeK COMPUTER INC.", "TUF GAMING B650-PLUS", "Rev 1.xx"), .. Structure(4, cpu), .. Structure(127, [])];
        var f = BoardDetection.Merge(new BoardFacts { Model = "From Windows" }, table);
        Assert.Equal(("ASUSTeK COMPUTER INC.", "From Windows", "3042", 0x49), (f.Maker, f.Model, f.BiosVersion, f.SocketCode));
        // Cut off in the middle: what was read so far, and no exception.
        for (var n = 0; n < table.Length; n++) BoardDetection.Merge(new BoardFacts(), table.AsSpan(0, n));
    }
}
