using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;
using ImageSharpClone.Processing;

namespace ImageSharpClone.Formats.Png;

/// <summary>Encodes images as PNG.</summary>
public sealed class PngEncoder : IImageEncoder
{
    /// <summary>Gets the color type. When null it is chosen from the source metadata/pixel format and content.</summary>
    public PngColorType? ColorType { get; init; }

    /// <summary>Gets the bit depth. When null: 16 for high precision pixel formats, otherwise 8.</summary>
    public PngBitDepth? BitDepth { get; init; }

    /// <summary>Gets the zlib compression level, 0 (none) to 9 (smallest). Default 6.</summary>
    public int CompressionLevel { get; init; } = 6;

    public PngFilterMethod FilterMethod { get; init; } = PngFilterMethod.Adaptive;

    /// <summary>Gets the quantizer used for <see cref="PngColorType.Palette"/>.</summary>
    public IQuantizer? Quantizer { get; init; }

    /// <summary>Gets a value indicating whether to skip writing metadata chunks (pHYs, tEXt).</summary>
    public bool SkipMetadata { get; init; }

    public void Encode<TPixel>(Image<TPixel> image, Stream stream)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        ImageFrame<TPixel> frame = image.Frames.RootFrame;
        PngMetadata pngMeta = image.Metadata.GetPngMetadata();

        PngColorType colorType = ColorType ?? pngMeta.ColorType ?? DetectColorType(frame);
        int bitDepth = (int)(BitDepth ?? DefaultBitDepth<TPixel>(colorType, pngMeta));
        bitDepth = NormalizeBitDepth(colorType, bitDepth);

        IndexedImageFrame? indexed = null;
        if (colorType == PngColorType.Palette)
        {
            IQuantizer q = Quantizer ?? new OctreeQuantizer();
            indexed = q.Quantize(frame);
            if (BitDepth is null)
            {
                int n = indexed.Palette.Length;
                bitDepth = n <= 2 ? 1 : n <= 4 ? 2 : n <= 16 ? 4 : 8;
            }
        }

        stream.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });

        byte[] ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)image.Width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)image.Height);
        ihdr[8] = (byte)bitDepth;
        ihdr[9] = (byte)colorType;
        WriteChunk(stream, "IHDR", ihdr);

        if (!SkipMetadata)
        {
            WritePhysicalChunk(stream, image.Metadata);
        }

        if (indexed is not null)
        {
            byte[] plte = new byte[indexed.Palette.Length * 3];
            byte[] trns = new byte[indexed.Palette.Length];
            bool anyAlpha = false;
            for (int i = 0; i < indexed.Palette.Length; i++)
            {
                Rgba32 c = indexed.Palette[i];
                plte[i * 3] = c.R;
                plte[(i * 3) + 1] = c.G;
                plte[(i * 3) + 2] = c.B;
                trns[i] = c.A;
                anyAlpha |= c.A != 255;
            }

            WriteChunk(stream, "PLTE", plte);
            if (anyAlpha)
            {
                WriteChunk(stream, "tRNS", trns);
            }
        }

        if (!SkipMetadata)
        {
            foreach (KeyValuePair<string, string> kv in image.Metadata.Text)
            {
                if (kv.Key.Length is > 0 and < 80)
                {
                    byte[] key = Encoding.Latin1.GetBytes(kv.Key);
                    byte[] val = Encoding.Latin1.GetBytes(kv.Value);
                    byte[] chunk = new byte[key.Length + 1 + val.Length];
                    key.CopyTo(chunk, 0);
                    val.CopyTo(chunk, key.Length + 1);
                    WriteChunk(stream, "tEXt", chunk);
                }
            }
        }

        byte[] compressed = CompressImageData(frame, colorType, bitDepth, indexed);
        const int maxChunk = 1 << 20;
        for (int off = 0; off < compressed.Length || off == 0; off += maxChunk)
        {
            WriteChunk(stream, "IDAT", compressed.AsSpan(off, Math.Min(maxChunk, compressed.Length - off)));
            if (compressed.Length == 0)
            {
                break;
            }
        }

        WriteChunk(stream, "IEND", ReadOnlySpan<byte>.Empty);
    }

    private static PngBitDepth DefaultBitDepth<TPixel>(PngColorType colorType, PngMetadata meta)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (colorType == PngColorType.Palette)
        {
            return PngBitDepth.Bit8;
        }

        if (meta.BitDepth is { } bd && meta.ColorType == colorType)
        {
            return bd;
        }

        bool highPrecision = typeof(TPixel) == typeof(Rgba64) || typeof(TPixel) == typeof(Rgb48)
            || typeof(TPixel) == typeof(L16) || typeof(TPixel) == typeof(RgbaVector);
        return highPrecision ? PngBitDepth.Bit16 : PngBitDepth.Bit8;
    }

    private static int NormalizeBitDepth(PngColorType colorType, int bitDepth) => colorType switch
    {
        PngColorType.Rgb or PngColorType.RgbWithAlpha or PngColorType.GrayscaleWithAlpha => bitDepth == 16 ? 16 : 8,
        PngColorType.Palette => bitDepth is 1 or 2 or 4 ? bitDepth : 8,
        _ => bitDepth,
    };

    private static PngColorType DetectColorType<TPixel>(ImageFrame<TPixel> frame)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (typeof(TPixel) == typeof(L8) || typeof(TPixel) == typeof(L16))
        {
            return PngColorType.Grayscale;
        }

        if (typeof(TPixel) == typeof(La16))
        {
            return PngColorType.GrayscaleWithAlpha;
        }

        if (!TPixel.HasAlpha)
        {
            return PngColorType.Rgb;
        }

        for (int y = 0; y < frame.Height; y++)
        {
            foreach (TPixel p in frame.PixelBuffer.DangerousGetRowSpan(y))
            {
                if (p.ToRgba32().A != 255)
                {
                    return PngColorType.RgbWithAlpha;
                }
            }
        }

        return PngColorType.Rgb;
    }

    private byte[] CompressImageData<TPixel>(ImageFrame<TPixel> frame, PngColorType colorType, int bitDepth, IndexedImageFrame? indexed)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int w = frame.Width;
        int channels = colorType switch
        {
            PngColorType.Grayscale or PngColorType.Palette => 1,
            PngColorType.GrayscaleWithAlpha => 2,
            PngColorType.Rgb => 3,
            _ => 4,
        };
        int bitsPerPixel = channels * bitDepth;
        int rowBytes = ((w * bitsPerPixel) + 7) / 8;
        int bpp = Math.Max(1, bitsPerPixel / 8);

        byte[] prev = new byte[rowBytes];
        byte[] cur = new byte[rowBytes];
        byte[] filtered = new byte[rowBytes];
        byte[] best = new byte[rowBytes];
        var vectors = new System.Numerics.Vector4[w];
        var rgba = new Rgba32[w];

        bool lowBitDepth = bitDepth < 8 || colorType == PngColorType.Palette;
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, MapLevel(CompressionLevel), leaveOpen: true))
        {
            for (int y = 0; y < frame.Height; y++)
            {
                Array.Clear(cur);
                if (indexed is not null)
                {
                    ReadOnlySpan<byte> idx = indexed.GetRow(y);
                    for (int x = 0; x < w; x++)
                    {
                        WritePacked(cur, x, bitDepth, idx[x]);
                    }
                }
                else if (bitDepth == 16)
                {
                    PixelOperations.ToVector4<TPixel>(frame.PixelBuffer.DangerousGetRowSpan(y), vectors);
                    FillRow16(cur, vectors, colorType);
                }
                else
                {
                    PixelOperations.ToRgba32<TPixel>(frame.PixelBuffer.DangerousGetRowSpan(y), rgba);
                    FillRow8(cur, rgba, colorType, bitDepth);
                }

                byte filterType;
                PngFilterMethod method = lowBitDepth && FilterMethod == PngFilterMethod.Adaptive ? PngFilterMethod.None : FilterMethod;
                if (method == PngFilterMethod.Adaptive)
                {
                    long bestSum = long.MaxValue;
                    filterType = 0;
                    for (byte f = 0; f <= 4; f++)
                    {
                        PngFilters.Filter(f, cur, prev, filtered, bpp);
                        long sum = 0;
                        foreach (byte b in filtered)
                        {
                            int v = (sbyte)b;
                            sum += v < 0 ? -v : v;
                        }

                        if (sum < bestSum)
                        {
                            bestSum = sum;
                            filterType = f;
                            filtered.AsSpan().CopyTo(best);
                        }
                    }
                }
                else
                {
                    filterType = (byte)method;
                    PngFilters.Filter(filterType, cur, prev, best, bpp);
                }

                z.WriteByte(filterType);
                z.Write(best);
                (prev, cur) = (cur, prev);
            }
        }

        return output.ToArray();
    }

    private static void FillRow8(Span<byte> dest, ReadOnlySpan<Rgba32> row, PngColorType colorType, int bitDepth)
    {
        for (int x = 0; x < row.Length; x++)
        {
            Rgba32 p = row[x];
            switch (colorType)
            {
                case PngColorType.Grayscale:
                {
                    byte l = PixelPack.Luminance8(p.R, p.G, p.B);
                    WritePacked(dest, x, bitDepth, (byte)(l >> (8 - bitDepth)));
                    break;
                }

                case PngColorType.GrayscaleWithAlpha:
                    dest[x * 2] = PixelPack.Luminance8(p.R, p.G, p.B);
                    dest[(x * 2) + 1] = p.A;
                    break;
                case PngColorType.Rgb:
                    dest[x * 3] = p.R;
                    dest[(x * 3) + 1] = p.G;
                    dest[(x * 3) + 2] = p.B;
                    break;
                default:
                    dest[x * 4] = p.R;
                    dest[(x * 4) + 1] = p.G;
                    dest[(x * 4) + 2] = p.B;
                    dest[(x * 4) + 3] = p.A;
                    break;
            }
        }
    }

    private static void FillRow16(Span<byte> dest, ReadOnlySpan<System.Numerics.Vector4> row, PngColorType colorType)
    {
        int ch = colorType switch
        {
            PngColorType.Grayscale => 1,
            PngColorType.GrayscaleWithAlpha => 2,
            PngColorType.Rgb => 3,
            _ => 4,
        };
        for (int x = 0; x < row.Length; x++)
        {
            System.Numerics.Vector4 v = row[x];
            Span<byte> p = dest.Slice(x * ch * 2, ch * 2);
            switch (colorType)
            {
                case PngColorType.Grayscale:
                    BinaryPrimitives.WriteUInt16BigEndian(p, PixelPack.ToUShort(PixelPack.Luminance(v.X, v.Y, v.Z)));
                    break;
                case PngColorType.GrayscaleWithAlpha:
                    BinaryPrimitives.WriteUInt16BigEndian(p, PixelPack.ToUShort(PixelPack.Luminance(v.X, v.Y, v.Z)));
                    BinaryPrimitives.WriteUInt16BigEndian(p[2..], PixelPack.ToUShort(v.W));
                    break;
                default:
                    BinaryPrimitives.WriteUInt16BigEndian(p, PixelPack.ToUShort(v.X));
                    BinaryPrimitives.WriteUInt16BigEndian(p[2..], PixelPack.ToUShort(v.Y));
                    BinaryPrimitives.WriteUInt16BigEndian(p[4..], PixelPack.ToUShort(v.Z));
                    if (ch == 4)
                    {
                        BinaryPrimitives.WriteUInt16BigEndian(p[6..], PixelPack.ToUShort(v.W));
                    }

                    break;
            }
        }
    }

    private static void WritePacked(Span<byte> dest, int index, int bits, byte value)
    {
        if (bits == 8)
        {
            dest[index] = value;
            return;
        }

        int perByte = 8 / bits;
        int shift = 8 - (((index % perByte) + 1) * bits);
        dest[index / perByte] |= (byte)((value & ((1 << bits) - 1)) << shift);
    }

    private static void WritePhysicalChunk(Stream stream, ImageMetadata meta)
    {
        byte[] phys = new byte[9];
        uint x, y;
        byte unit = 1;
        switch (meta.ResolutionUnits)
        {
            case PixelResolutionUnit.AspectRatio:
                x = (uint)Math.Round(meta.HorizontalResolution);
                y = (uint)Math.Round(meta.VerticalResolution);
                unit = 0;
                break;
            default:
                (double ppiX, double ppiY) = meta.GetResolutionInPpi();
                x = (uint)Math.Round(ppiX / 0.0254);
                y = (uint)Math.Round(ppiY / 0.0254);
                break;
        }

        if (x == 0 || y == 0)
        {
            return;
        }

        BinaryPrimitives.WriteUInt32BigEndian(phys, x);
        BinaryPrimitives.WriteUInt32BigEndian(phys.AsSpan(4), y);
        phys[8] = unit;
        WriteChunk(stream, "pHYs", phys);
    }

    private static void WriteChunk(Stream stream, string type, ReadOnlySpan<byte> payload)
    {
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)payload.Length);
        Encoding.ASCII.GetBytes(type, header[4..]);
        stream.Write(header);
        stream.Write(payload);
        uint crc = Crc32.Compute(header[4..]);
        crc = Crc32.Compute(payload, crc);
        stream.WriteUInt32BigEndian(crc);
    }

    private static System.IO.Compression.CompressionLevel MapLevel(int level) => level switch
    {
        <= 0 => System.IO.Compression.CompressionLevel.NoCompression,
        <= 3 => System.IO.Compression.CompressionLevel.Fastest,
        <= 6 => System.IO.Compression.CompressionLevel.Optimal,
        _ => System.IO.Compression.CompressionLevel.SmallestSize,
    };
}
