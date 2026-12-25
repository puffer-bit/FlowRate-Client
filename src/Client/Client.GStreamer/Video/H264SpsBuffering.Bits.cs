namespace Client.GStreamer.Video;

// The bits of the SPS: escaping of the NAL unit and the reader and writer of its fields
internal static partial class H264SpsBuffering
{
    private static int LastSetBit(byte[] data)
    {
        for (var i = data.Length - 1; i >= 0; i--)
        {
            if (data[i] == 0)
                continue;

            var bit = 7;

            while ((data[i] & (1 << (7 - bit))) == 0)
                bit--;

            return i * 8 + bit;
        }

        return -1;
    }

    private static byte[] Unescape(ReadOnlySpan<byte> data)
    {
        var result = new List<byte>(data.Length);
        var zeros = 0;

        foreach (var value in data)
        {
            if (zeros >= 2 && value == 3)
            {
                zeros = 0;
                continue;
            }

            result.Add(value);
            zeros = value == 0 ? zeros + 1 : 0;
        }

        return result.ToArray();
    }

    private static byte[] Escape(byte[] data)
    {
        var result = new List<byte>(data.Length + 4);
        var zeros = 0;

        foreach (var value in data)
        {
            if (zeros >= 2 && value <= 3)
            {
                result.Add(3);
                zeros = 0;
            }

            result.Add(value);
            zeros = value == 0 ? zeros + 1 : 0;
        }

        return result.ToArray();
    }

    private ref struct BitReader(byte[] data)
    {
        private readonly byte[] _data = data;

        public int Position { get; private set; }

        public uint Bits(int count)
        {
            uint value = 0;

            for (var i = 0; i < count; i++, Position++)
                value = (value << 1) | (uint)((_data[Position >> 3] >> (7 - (Position & 7))) & 1);

            return value;
        }

        public int Ue()
        {
            var zeros = 0;

            while (Bits(1) == 0)
            {
                if (++zeros > 31)
                    throw new IndexOutOfRangeException();
            }

            return (int)((1u << zeros) - 1 + Bits(zeros));
        }
    }

    private sealed class BitWriter(int capacity)
    {
        private readonly List<byte> _bytes = new(capacity);
        private int _bit;

        public void Bits(uint value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
            {
                if (_bit == 0)
                    _bytes.Add(0);

                if (((value >> i) & 1) != 0)
                    _bytes[^1] |= (byte)(1 << (7 - _bit));

                _bit = (_bit + 1) & 7;
            }
        }

        public void Ue(int value)
        {
            var coded = (uint)value + 1;
            var length = 32 - System.Numerics.BitOperations.LeadingZeroCount(coded);
            Bits(0, length - 1);
            Bits(coded, length);
        }

        public void CopyBits(byte[] source, int from, int count)
        {
            for (var i = from; i < from + count; i++)
                Bits((uint)((source[i >> 3] >> (7 - (i & 7))) & 1), 1);
        }

        public void AlignZero()
        {
            if (_bit != 0)
                Bits(0, 8 - _bit);
        }

        public byte[] ToArray() => _bytes.ToArray();
    }
}
