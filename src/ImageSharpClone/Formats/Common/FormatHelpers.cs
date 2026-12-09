using System.Buffers.Binary;

namespace ImageSharpClone.Formats;

/// <summary>Stream helpers shared by codecs.</summary>
internal static class StreamHelpers
{
    /// <summary>Reads the remainder of the stream into a byte array.</summary>
    public static byte[] ReadAll(Stream stream)
    {
        if (stream is MemoryStream ms && ms.TryGetBuffer(out ArraySegment<byte> seg))
        {
            int pos = (int)ms.Position;
            byte[] copy = seg.AsSpan(pos, (int)ms.Length - pos).ToArray();
            ms.Position = ms.Length;
            return copy;
        }

        using var dest = new MemoryStream();
        stream.CopyTo(dest);
        return dest.ToArray();
    }

    public static void WriteUInt32BigEndian(this Stream s, uint v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, v);
        s.Write(b);
    }

    public static void WriteUInt16BigEndian(this Stream s, ushort v)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(b, v);
        s.Write(b);
    }

    public static void WriteUInt32LittleEndian(this Stream s, uint v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, v);
        s.Write(b);
    }

    public static void WriteUInt16LittleEndian(this Stream s, ushort v)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(b, v);
        s.Write(b);
    }

    public static void EnsureAvailable(byte[] data, int offset, int count, string format)
    {
        if (offset < 0 || count < 0 || offset + count > data.Length)
        {
            throw new InvalidImageContentException($"Unexpected end of {format} data.");
        }
    }

    public static void ValidateDimensions(int width, int height, string format)
    {
        if (width <= 0 || height <= 0)
        {
            throw new InvalidImageContentException($"Invalid {format} dimensions {width}x{height}.");
        }

        if ((long)width * height > 1L << 30)
        {
            throw new InvalidImageContentException($"{format} image {width}x{height} is too large.");
        }
    }
}

/// <summary>CRC-32 (ISO-HDLC / zlib polynomial), used by PNG.</summary>
internal static class Crc32
{
    private static readonly uint[] Table = CreateTable();

    public static uint Compute(ReadOnlySpan<byte> data, uint crc = 0)
    {
        crc ^= 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFF;
    }

    private static uint[] CreateTable()
    {
        uint[] t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }

            t[n] = c;
        }

        return t;
    }
}
