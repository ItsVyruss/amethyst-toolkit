namespace Amethyst.Core.HardwareInfo;

/// <summary>What a screen says about itself. Null: it doesn't say.</summary>
public sealed record EdidInfo
{
    public string? Maker { get; init; }
    public string? Name { get; init; }
    public int? Year { get; init; }
    public int? WidthCm { get; init; }
    public int? HeightCm { get; init; }
    /// <summary>The range of refresh rates the screen accepts. Accepting a range is not the same as variable refresh.</summary>
    public (int Min, int Max)? Range { get; init; }
    /// <summary>Variable refresh the screen announces, with how: "HDMI VRR", "AMD FreeSync" or "Adaptive-Sync".</summary>
    public (string How, int? Min, int? Max)? Vrr { get; init; }
    /// <summary>It accepts HDR10 (the PQ curve).</summary>
    public bool? Hdr10 { get; init; }

    public double? DiagonalInches => WidthCm is > 0 and var w && HeightCm is > 0 and var h ? Math.Sqrt(w * w + h * h) / 2.54 : null;

    /// <summary>Parses an EDID block and its CTA-861 and DisplayID extensions. Null when it isn't one. Serial numbers are skipped.</summary>
    public static EdidInfo? Parse(byte[]? e)
    {
        if (e is not { Length: >= 128 } || !e.AsSpan(0, 8).SequenceEqual(new byte[] { 0, 255, 255, 255, 255, 255, 255, 0 })) return null;
        string? name = null;
        (int, int)? range = null;
        for (var at = 54; at + 18 <= 126; at += 18)
        {
            if (e[at] != 0 || e[at + 1] != 0) continue; // a timing, not a description
            if (e[at + 3] == 0xFC) name = System.Text.Encoding.ASCII.GetString(e, at + 5, 13).Split('\n')[0].Trim();
            if (e[at + 3] == 0xFD)
            {
                int min = e[at + 5] + ((e[at + 4] & 3) == 3 ? 255 : 0), max = e[at + 6] + ((e[at + 4] & 2) != 0 ? 255 : 0);
                if (min > 0 && max >= min) range = (min, max);
            }
        }
        var id = e[8] << 8 | e[9];
        char Letter(int shift) => (char)('A' - 1 + (id >> shift & 31));
        (string, int?, int?)? vrr = null;
        bool? hdr = null;
        for (var x = 128; x + 128 <= e.Length; x += 128)
        {
            var block = e.AsSpan(x, 128);
            if (block[0] == 0x02) ReadCta(block, ref vrr, ref hdr);
            else if (block[0] == 0x70 && block[1] >= 0x20) ReadDisplayId(block, ref vrr);
        }
        return new EdidInfo
        {
            Maker = MakerName($"{Letter(10)}{Letter(5)}{Letter(0)}"), Name = string.IsNullOrEmpty(name) ? null : name, Year = e[17] > 0 ? 1990 + e[17] : null,
            WidthCm = e[21] > 0 && e[22] > 0 ? e[21] : null, HeightCm = e[21] > 0 && e[22] > 0 ? e[22] : null, Range = range, Vrr = vrr, Hdr10 = hdr,
        };
    }

    private static void ReadCta(ReadOnlySpan<byte> block, ref (string, int?, int?)? vrr, ref bool? hdr)
    {
        var end = Math.Min((int)block[2], 127);
        hdr ??= false;
        for (var at = 4; at < end;)
        {
            int tag = block[at] >> 5, length = block[at] & 31;
            if (at + 1 + length > end) break;
            var d = block.Slice(at + 1, length);
            if (tag == 7 && length >= 3 && d[0] == 0x06) hdr = (d[1] & 0b100) != 0;
            var hdmi = length >= 10 && (tag == 3 && d[0] == 0xD8 && d[1] == 0x5D && d[2] == 0xC4 || tag == 7 && d[0] == 0x79);
            if (hdmi && (d[8] & 0x3F) is > 0 and var min)
            {
                var max = (d[8] & 0xC0) << 2 | d[9];
                vrr = ("HDMI VRR", min, max > 0 ? max : null);
            }
            if (vrr == null && tag == 3 && length >= 7 && d[0] == 0x1A && d[1] == 0 && d[2] == 0 && d[5] > 0 && d[6] > d[5]) vrr = ("AMD FreeSync", d[5], d[6]);
            at += 1 + length;
        }
    }

    private static void ReadDisplayId(ReadOnlySpan<byte> block, ref (string, int?, int?)? vrr)
    {
        var end = Math.Min(5 + block[2], 127);
        for (var at = 5; at + 3 <= end;)
        {
            int tag = block[at], length = block[at + 2];
            if (tag == 0 || at + 3 + length > end) break;
            if (tag == 0x2B && length >= 6)
            {
                int min = block[at + 5], max = (block[at + 6] | (block[at + 7] & 3) << 8) + 1;
                vrr ??= ("Adaptive-Sync", min > 0 ? min : null, max > min ? max : null);
            }
            at += 3 + length;
        }
    }

    private static string MakerName(string id) => id switch
    {
        "GSM" => "LG", "SAM" => "Samsung", "DEL" => "Dell", "AUS" or "ACI" => "ASUS", "ACR" => "Acer", "AOC" => "AOC", "MSI" => "MSI", "BNQ" => "BenQ", "GBT" => "Gigabyte", "HWP" or "HPN" => "HP", "LEN" => "Lenovo",
        "PHL" => "Philips", "VSC" => "ViewSonic", "SNY" => "Sony", "IVM" => "iiyama", "ENC" => "EIZO", "APP" => "Apple", "AUO" => "AU Optronics", "BOE" => "BOE", "CMN" => "Innolux", "SDC" => "Samsung Display", "LGD" => "LG Display", _ => id,
    };
}
