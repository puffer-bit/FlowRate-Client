namespace Client.GStreamer.Video;

/// <summary>
/// Lowers max_dec_frame_buffering in the SPS of an H.264 access unit to the number of references.
/// VA writes 2 there even with one reference, and VideoToolbox (vtdec) holds back that many frames of
/// any profile but Baseline before it shows one: 14 ms at 144 fps. Only the VUI field changes; an SPS
/// without a bitstream restriction, or one this does not read, is left as it is.
/// </summary>
internal static partial class H264SpsBuffering
{
    private const int NalSps = 7;

    // The SPS last rewritten and what it became: an encoder repeats the same one before every keyframe
    private static readonly Lock CacheLock = new();
    private static byte[]? _cachedInput;
    private static byte[]? _cachedOutput;

    /// <summary>
    /// The access unit with its SPS rewritten, or null when there was nothing to change.
    /// </summary>
    public static byte[]? Rewrite(ReadOnlySpan<byte> accessUnit)
    {
        var (start, end) = FindSps(accessUnit);

        if (start < 0)
            return null;

        var sps = accessUnit[start..end];
        byte[]? rewritten;

        lock (CacheLock)
        {
            if (_cachedInput != null && sps.SequenceEqual(_cachedInput))
                rewritten = _cachedOutput;
            else
            {
                rewritten = RewriteSps(sps);
                _cachedInput = sps.ToArray();
                _cachedOutput = rewritten;
            }
        }

        if (rewritten == null)
            return null;

        var result = new byte[accessUnit.Length - sps.Length + rewritten.Length];
        accessUnit[..start].CopyTo(result);
        rewritten.CopyTo(result.AsSpan(start));
        accessUnit[end..].CopyTo(result.AsSpan(start + rewritten.Length));
        return result;
    }

    // The NAL unit of the SPS, its header included, between Annex B start codes
    private static (int Start, int End) FindSps(ReadOnlySpan<byte> data)
    {
        var start = -1;

        for (var i = 0; i + 2 < data.Length; i++)
        {
            if (data[i] != 0 || data[i + 1] != 0 || data[i + 2] != 1)
                continue;

            if (start >= 0)
            {
                // A zero before the start code belongs to the four-byte form
                var end = i > start && data[i - 1] == 0 ? i - 1 : i;
                return (start, end);
            }

            if (i + 3 < data.Length && (data[i + 3] & 0x1F) == NalSps)
                start = i + 3;

            i += 2;
        }

        return start >= 0 ? (start, data.Length) : (-1, -1);
    }

    internal static byte[]? RewriteSps(ReadOnlySpan<byte> nal)
    {
        if (nal.Length < 4)
            return null;

        var rbsp = Unescape(nal[1..]);
        var reader = new BitReader(rbsp);

        try
        {
            var profile = reader.Bits(8);
            reader.Bits(16);
            reader.Ue();

            if (profile is 100 or 110 or 122 or 244 or 44 or 83 or 86 or 118 or 128 or 138 or 139 or 134 or 135)
            {
                if (reader.Ue() == 3)
                    reader.Bits(1);

                reader.Ue();
                reader.Ue();
                reader.Bits(1);

                // Scaling lists are not read
                if (reader.Bits(1) != 0)
                    return null;
            }

            reader.Ue();

            switch (reader.Ue())
            {
                case 0:
                    reader.Ue();
                    break;
                case 1:
                    return null;
            }

            var references = reader.Ue();
            reader.Bits(1);
            reader.Ue();
            reader.Ue();

            if (reader.Bits(1) == 0)
                reader.Bits(1);

            reader.Bits(1);

            if (reader.Bits(1) != 0)
            {
                reader.Ue();
                reader.Ue();
                reader.Ue();
                reader.Ue();
            }

            if (reader.Bits(1) == 0)
                return null;

            // VUI
            if (reader.Bits(1) != 0 && reader.Bits(8) == 255)
                reader.Bits(32);

            if (reader.Bits(1) != 0)
                reader.Bits(1);

            if (reader.Bits(1) != 0)
            {
                reader.Bits(4);

                if (reader.Bits(1) != 0)
                    reader.Bits(24);
            }

            if (reader.Bits(1) != 0)
            {
                reader.Ue();
                reader.Ue();
            }

            if (reader.Bits(1) != 0)
            {
                reader.Bits(32);
                reader.Bits(32);
                reader.Bits(1);
            }

            var nalHrd = reader.Bits(1) != 0;

            if (nalHrd)
                SkipHrd(ref reader);

            var vclHrd = reader.Bits(1) != 0;

            if (vclHrd)
                SkipHrd(ref reader);

            if (nalHrd || vclHrd)
                reader.Bits(1);

            reader.Bits(1);

            if (reader.Bits(1) == 0)
                return null;

            reader.Bits(1);
            reader.Ue();
            reader.Ue();
            reader.Ue();
            reader.Ue();
            reader.Ue();

            var fieldStart = reader.Position;
            var buffering = reader.Ue();
            var fieldEnd = reader.Position;
            var wanted = Math.Max(1, references);

            if (buffering <= wanted)
                return null;

            // Everything after the field up to the stop bit, the last 1 of the RBSP
            var stop = LastSetBit(rbsp);

            if (stop < fieldEnd)
                return null;

            var writer = new BitWriter(rbsp.Length + 1);
            writer.CopyBits(rbsp, 0, fieldStart);
            writer.Ue(wanted);
            writer.CopyBits(rbsp, fieldEnd, stop - fieldEnd);
            writer.Bits(1, 1);
            writer.AlignZero();

            var escaped = Escape(writer.ToArray());
            var result = new byte[escaped.Length + 1];
            result[0] = nal[0];
            escaped.CopyTo(result, 1);
            return result;
        }
        catch (IndexOutOfRangeException)
        {
            return null;
        }
    }

    private static void SkipHrd(ref BitReader reader)
    {
        var count = reader.Ue();
        reader.Bits(8);

        for (var i = 0; i <= count; i++)
        {
            reader.Ue();
            reader.Ue();
            reader.Bits(1);
        }

        reader.Bits(20);
    }

}
