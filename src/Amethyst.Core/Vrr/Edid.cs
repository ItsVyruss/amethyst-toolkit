namespace Amethyst.Core.Vrr;

/// <summary>
/// The refresh range a display reports about itself. Reads two places: the range limits of the base block (EDID 1.4) and
/// the HDMI Forum block of a CTA-861 extension, which holds the range for HDMI variable refresh.
/// </summary>
public static class Edid
{
    public sealed record Range(int Min, int Max, bool IsHdmiVrr);

    public static Range? RangeLimits(ReadOnlySpan<byte> edid)
    {
        if (!HasHeader(edid)) return null;
        for (var at = 54; at <= 108; at += 18)
        {
            var d = edid.Slice(at, 18);
            if (d[0] != 0 || d[1] != 0 || d[2] != 0 || d[3] != 0xFD) continue;
            // Bits 0-1 of the flags add 255 to a limit that doesn't fit in a byte.
            var offsets = d[4] & 3;
            var min = d[5] + (offsets == 3 ? 255 : 0);
            var max = d[6] + (offsets >= 2 ? 255 : 0);
            return min > 0 && max > min ? new(min, max, false) : null;
        }
        return null;
    }

    public static Range? HdmiVrr(ReadOnlySpan<byte> edid)
    {
        if (!HasHeader(edid)) return null;
        for (var start = 128; start + 128 <= edid.Length; start += 128)
        {
            var block = edid.Slice(start, 128);
            if (block[0] != 0x02) continue;
            var end = Math.Min(block[2], (byte)127);
            for (var at = 4; at < end;)
            {
                var length = block[at] & 0x1F;
                if (at + 1 + length > end) break;
                var data = block.Slice(at + 1, length);
                // Vendor block (tag 3) of the HDMI Forum: OUI C4-5D-D8, then version, rate, two flag bytes, one more, the range.
                if (block[at] >> 5 == 3 && length >= 10 && data[0] == 0xD8 && data[1] == 0x5D && data[2] == 0xC4)
                {
                    var min = data[8] & 0x3F;
                    var max = (data[8] & 0xC0) << 2 | data[9];
                    return min > 0 ? new(min, max, true) : null; // a maximum of 0 means "the mode's own rate"
                }
                at += 1 + length;
            }
        }
        return null;
    }

    private static bool HasHeader(ReadOnlySpan<byte> e) => e.Length >= 128 && e[0] == 0 && e[7] == 0 && !e.Slice(1, 6).ContainsAnyExcept((byte)0xFF);
}
