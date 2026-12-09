using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone.Formats.Png;

/// <summary>Decodes PNG images: all color types, bit depths 1-16, Adam7 interlacing and tRNS transparency.</summary>
public sealed class PngDecoder : IImageDecoder
{
    public Image<TPixel> Decode<TPixel>(DecoderOptions options, Stream stream)
        where TPixel : unmanaged, IPixel<TPixel>
        => new PngDecoderCore(StreamHelpers.ReadAll(stream), options).Decode<TPixel>();

    public ImageInfo Identify(DecoderOptions options, Stream stream)
        => new PngDecoderCore(StreamHelpers.ReadAll(stream), options).Identify();
}

internal sealed class PngDecoderCore
{
    private static readonly (int X, int Y, int DX, int DY)[] Adam7 =
    {
        (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2),
    };

    private readonly byte[] data;
    private readonly DecoderOptions options;
    private readonly ImageMetadata metadata = new();
    private readonly MemoryStream idat = new();

    private int width;
    private int height;
    private int bitDepth;
    private PngColorType colorType;
    private int interlace;
    private Rgba32[]? palette;
    private byte[]? paletteAlpha;
    private int transparentGray = -1;
    private (int R, int G, int B)? transparentRgb;

    public PngDecoderCore(byte[] data, DecoderOptions options)
    {
        this.data = data;
        this.options = options;
    }

    private int Channels => colorType switch
    {
        PngColorType.Grayscale => 1,
        PngColorType.Rgb => 3,
        PngColorType.Palette => 1,
        PngColorType.GrayscaleWithAlpha => 2,
        PngColorType.RgbWithAlpha => 4,
        _ => throw new InvalidImageContentException($"Invalid PNG color type {colorType}."),
    };

    private int BitsPerPixel => Channels * bitDepth;

    public ImageInfo Identify()
    {
        ReadChunks(headerOnly: true);
        return new ImageInfo(width, height, BitsPerPixel, 1, metadata);
    }

    public Image<TPixel> Decode<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel>
    {
        ReadChunks(headerOnly: false);
        if (colorType == PngColorType.Palette && palette is null)
        {
            throw new InvalidImageContentException("PNG palette image without PLTE chunk.");
        }

        var image = new Image<TPixel>(options.Configuration, width, height);
        CopyMetadata(image.Metadata);

        byte[] raw = Inflate();
        ImageFrame<TPixel> frame = image.Frames.RootFrame;
        int bpp = Math.Max(1, BitsPerPixel / 8);

        if (interlace == 0)
        {
            DecodePass(raw, 0, frame, 0, 0, 1, 1, width, height, bpp);
        }
        else
        {
            int offset = 0;
            foreach ((int sx, int sy, int dx, int dy) in Adam7)
            {
                int pw = (width - sx + dx - 1) / dx;
                int ph = (height - sy + dy - 1) / dy;
                if (pw <= 0 || ph <= 0)
                {
                    continue;
                }

                offset = DecodePass(raw, offset, frame, sx, sy, dx, dy, pw, ph, bpp);
            }
        }

        return image;
    }

    private void CopyMetadata(ImageMetadata target)
    {
        target.HorizontalResolution = metadata.HorizontalResolution;
        target.VerticalResolution = metadata.VerticalResolution;
        target.ResolutionUnits = metadata.ResolutionUnits;
        foreach (KeyValuePair<string, string> kv in metadata.Text)
        {
            target.Text[kv.Key] = kv.Value;
        }

        PngMetadata png = target.GetPngMetadata();
        PngMetadata src = metadata.GetPngMetadata();
        png.ColorType = src.ColorType;
        png.BitDepth = src.BitDepth;
        png.InterlaceMethod = src.InterlaceMethod;
        png.Gamma = src.Gamma;
    }

    private void ReadChunks(bool headerOnly)
    {
        if (data.Length < 8)
        {
            throw new InvalidImageContentException("Not a PNG file.");
        }

        int pos = 8;
        bool seenHeader = false;
        while (pos + 8 <= data.Length)
        {
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos));
            string type = Encoding.ASCII.GetString(data, pos + 4, 4);
            pos += 8;
            if (length < 0 || pos + length > data.Length)
            {
                // Truncated file: use what we have if we already have image data.
                if (idat.Length > 0)
                {
                    break;
                }

                throw new InvalidImageContentException("PNG chunk exceeds the file length.");
            }

            ReadOnlySpan<byte> chunk = data.AsSpan(pos, length);
            pos += length + 4; // skip CRC

            switch (type)
            {
                case "IHDR":
                    ReadHeader(chunk);
                    seenHeader = true;
                    break;
                case "PLTE":
                    palette = new Rgba32[length / 3];
                    for (int i = 0; i < palette.Length; i++)
                    {
                        palette[i] = new Rgba32(chunk[i * 3], chunk[(i * 3) + 1], chunk[(i * 3) + 2], 255);
                    }

                    break;
                case "tRNS":
                    ReadTransparency(chunk);
                    break;
                case "pHYs" when length >= 9 && !options.SkipMetadata:
                    uint px = BinaryPrimitives.ReadUInt32BigEndian(chunk);
                    uint py = BinaryPrimitives.ReadUInt32BigEndian(chunk[4..]);
                    metadata.HorizontalResolution = px;
                    metadata.VerticalResolution = py;
                    metadata.ResolutionUnits = chunk[8] == 1 ? PixelResolutionUnit.PixelsPerMeter : PixelResolutionUnit.AspectRatio;
                    break;
                case "gAMA" when length >= 4:
                    metadata.GetPngMetadata().Gamma = BinaryPrimitives.ReadUInt32BigEndian(chunk) / 100000f;
                    break;
                case "tEXt" when !options.SkipMetadata:
                    int zero = chunk.IndexOf((byte)0);
                    if (zero > 0)
                    {
                        metadata.Text[Encoding.Latin1.GetString(chunk[..zero])] = Encoding.Latin1.GetString(chunk[(zero + 1)..]);
                    }

                    break;
                case "IDAT":
                    if (headerOnly)
                    {
                        return;
                    }

                    idat.Write(chunk);
                    break;
                case "IEND":
                    return;
            }
        }

        if (!seenHeader)
        {
            throw new InvalidImageContentException("PNG is missing the IHDR chunk.");
        }
    }

    private void ReadHeader(ReadOnlySpan<byte> c)
    {
        if (c.Length < 13)
        {
            throw new InvalidImageContentException("Invalid IHDR chunk.");
        }

        width = (int)BinaryPrimitives.ReadUInt32BigEndian(c);
        height = (int)BinaryPrimitives.ReadUInt32BigEndian(c[4..]);
        StreamHelpers.ValidateDimensions(width, height, "PNG");
        bitDepth = c[8];
        colorType = (PngColorType)c[9];
        interlace = c[12];

        bool valid = colorType switch
        {
            PngColorType.Grayscale => bitDepth is 1 or 2 or 4 or 8 or 16,
            PngColorType.Palette => bitDepth is 1 or 2 or 4 or 8,
            PngColorType.Rgb or PngColorType.GrayscaleWithAlpha or PngColorType.RgbWithAlpha => bitDepth is 8 or 16,
            _ => false,
        };
        if (!valid)
        {
            throw new InvalidImageContentException($"Invalid PNG color type/bit depth combination {colorType}/{bitDepth}.");
        }

        PngMetadata m = metadata.GetPngMetadata();
        m.ColorType = colorType;
        m.BitDepth = (PngBitDepth)bitDepth;
        m.InterlaceMethod = (PngInterlaceMode)interlace;
    }

    private void ReadTransparency(ReadOnlySpan<byte> c)
    {
        switch (colorType)
        {
            case PngColorType.Palette:
                paletteAlpha = c.ToArray();
                break;
            case PngColorType.Grayscale when c.Length >= 2:
                transparentGray = BinaryPrimitives.ReadUInt16BigEndian(c);
                break;
            case PngColorType.Rgb when c.Length >= 6:
                transparentRgb = (BinaryPrimitives.ReadUInt16BigEndian(c), BinaryPrimitives.ReadUInt16BigEndian(c[2..]), BinaryPrimitives.ReadUInt16BigEndian(c[4..]));
                break;
        }
    }

    private byte[] Inflate()
    {
        idat.Position = 0;
        int rowBytes = (int)(((long)width * BitsPerPixel + 7) / 8);
        long expected = (long)(rowBytes + 1) * height;
        if (interlace == 1)
        {
            expected = 0;
            foreach ((int sx, int sy, int dx, int dy) in Adam7)
            {
                long pw = (width - sx + dx - 1) / dx;
                long ph = (height - sy + dy - 1) / dy;
                if (pw > 0 && ph > 0)
                {
                    expected += (((pw * BitsPerPixel) + 7) / 8 + 1) * ph;
                }
            }
        }

        byte[] result = new byte[expected];
        try
        {
            using var z = new ZLibStream(idat, CompressionMode.Decompress);
            int read = 0;
            while (read < result.Length)
            {
                int n = z.Read(result, read, result.Length - read);
                if (n == 0)
                {
                    break; // truncated: remaining rows stay zero
                }

                read += n;
            }
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidImageContentException("Corrupt PNG image data.", ex);
        }

        return result;
    }

    private int DecodePass<TPixel>(byte[] raw, int offset, ImageFrame<TPixel> frame, int sx, int sy, int dx, int dy, int pw, int ph, int bpp)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int rowBytes = (int)(((long)pw * BitsPerPixel + 7) / 8);
        byte[] prev = new byte[rowBytes];
        byte[] cur = new byte[rowBytes];
        var rgba = new Rgba32[pw];
        var rgba64 = bitDepth == 16 ? new Rgba64[pw] : null;

        for (int row = 0; row < ph; row++)
        {
            byte filter = raw[offset];
            raw.AsSpan(offset + 1, rowBytes).CopyTo(cur);
            offset += rowBytes + 1;
            PngFilters.Unfilter(filter, cur, prev, bpp);

            Span<TPixel> dest = frame.PixelBuffer.DangerousGetRowSpan(sy + (row * dy));
            if (rgba64 is not null)
            {
                ConvertRow16(cur, rgba64);
                for (int i = 0; i < pw; i++)
                {
                    dest[sx + (i * dx)] = TPixel.FromVector4(rgba64[i].ToVector4());
                }
            }
            else
            {
                ConvertRow8(cur, rgba);
                for (int i = 0; i < pw; i++)
                {
                    dest[sx + (i * dx)] = TPixel.FromRgba32(rgba[i]);
                }
            }

            (prev, cur) = (cur, prev);
        }

        return offset;
    }

    private void ConvertRow8(ReadOnlySpan<byte> s, Span<Rgba32> dest)
    {
        int n = dest.Length;
        switch (colorType)
        {
            case PngColorType.Grayscale:
            {
                int max = (1 << bitDepth) - 1;
                for (int i = 0; i < n; i++)
                {
                    int v = ReadPacked(s, i, bitDepth);
                    byte g = (byte)(v * 255 / max);
                    dest[i] = new Rgba32(g, g, g, v == transparentGray ? (byte)0 : (byte)255);
                }

                break;
            }

            case PngColorType.Palette:
                for (int i = 0; i < n; i++)
                {
                    int idx = ReadPacked(s, i, bitDepth);
                    Rgba32 c = idx < palette!.Length ? palette[idx] : new Rgba32(0, 0, 0, 255);
                    if (paletteAlpha is not null && idx < paletteAlpha.Length)
                    {
                        c.A = paletteAlpha[idx];
                    }

                    dest[i] = c;
                }

                break;
            case PngColorType.Rgb:
                for (int i = 0; i < n; i++)
                {
                    byte r = s[i * 3], g = s[(i * 3) + 1], b = s[(i * 3) + 2];
                    bool transparent = transparentRgb is { } t && t.R == r && t.G == g && t.B == b;
                    dest[i] = new Rgba32(r, g, b, transparent ? (byte)0 : (byte)255);
                }

                break;
            case PngColorType.GrayscaleWithAlpha:
                for (int i = 0; i < n; i++)
                {
                    byte g = s[i * 2];
                    dest[i] = new Rgba32(g, g, g, s[(i * 2) + 1]);
                }

                break;
            case PngColorType.RgbWithAlpha:
                for (int i = 0; i < n; i++)
                {
                    dest[i] = new Rgba32(s[i * 4], s[(i * 4) + 1], s[(i * 4) + 2], s[(i * 4) + 3]);
                }

                break;
        }
    }

    private void ConvertRow16(ReadOnlySpan<byte> s, Span<Rgba64> dest)
    {
        int n = dest.Length;
        int ch = Channels;
        for (int i = 0; i < n; i++)
        {
            ReadOnlySpan<byte> p = s.Slice(i * ch * 2, ch * 2);
            ushort a = ushort.MaxValue;
            switch (colorType)
            {
                case PngColorType.Grayscale:
                {
                    ushort g = BinaryPrimitives.ReadUInt16BigEndian(p);
                    if (g == transparentGray)
                    {
                        a = 0;
                    }

                    dest[i] = new Rgba64(g, g, g, a);
                    break;
                }

                case PngColorType.GrayscaleWithAlpha:
                {
                    ushort g = BinaryPrimitives.ReadUInt16BigEndian(p);
                    dest[i] = new Rgba64(g, g, g, BinaryPrimitives.ReadUInt16BigEndian(p[2..]));
                    break;
                }

                case PngColorType.Rgb:
                {
                    ushort r = BinaryPrimitives.ReadUInt16BigEndian(p);
                    ushort g = BinaryPrimitives.ReadUInt16BigEndian(p[2..]);
                    ushort b = BinaryPrimitives.ReadUInt16BigEndian(p[4..]);
                    if (transparentRgb is { } t && t.R == r && t.G == g && t.B == b)
                    {
                        a = 0;
                    }

                    dest[i] = new Rgba64(r, g, b, a);
                    break;
                }

                default:
                    dest[i] = new Rgba64(
                        BinaryPrimitives.ReadUInt16BigEndian(p),
                        BinaryPrimitives.ReadUInt16BigEndian(p[2..]),
                        BinaryPrimitives.ReadUInt16BigEndian(p[4..]),
                        BinaryPrimitives.ReadUInt16BigEndian(p[6..]));
                    break;
            }
        }
    }

    private static int ReadPacked(ReadOnlySpan<byte> s, int index, int bits)
    {
        if (bits == 8)
        {
            return s[index];
        }

        int perByte = 8 / bits;
        int b = s[index / perByte];
        int shift = 8 - (((index % perByte) + 1) * bits);
        return (b >> shift) & ((1 << bits) - 1);
    }
}

/// <summary>PNG scanline filters (spec section 9).</summary>
internal static class PngFilters
{
    public static void Unfilter(byte filter, Span<byte> cur, ReadOnlySpan<byte> prev, int bpp)
    {
        int n = cur.Length;
        switch (filter)
        {
            case 0:
                break;
            case 1:
                for (int i = bpp; i < n; i++)
                {
                    cur[i] += cur[i - bpp];
                }

                break;
            case 2:
                for (int i = 0; i < n; i++)
                {
                    cur[i] += prev[i];
                }

                break;
            case 3:
                for (int i = 0; i < n; i++)
                {
                    int left = i >= bpp ? cur[i - bpp] : 0;
                    cur[i] += (byte)((left + prev[i]) >> 1);
                }

                break;
            case 4:
                for (int i = 0; i < n; i++)
                {
                    int a = i >= bpp ? cur[i - bpp] : 0;
                    int c = i >= bpp ? prev[i - bpp] : 0;
                    cur[i] += Paeth(a, prev[i], c);
                }

                break;
            default:
                throw new InvalidImageContentException($"Unknown PNG filter type {filter}.");
        }
    }

    /// <summary>Applies <paramref name="filter"/> to <paramref name="cur"/> writing to <paramref name="dest"/>.</summary>
    public static void Filter(byte filter, ReadOnlySpan<byte> cur, ReadOnlySpan<byte> prev, Span<byte> dest, int bpp)
    {
        int n = cur.Length;
        for (int i = 0; i < n; i++)
        {
            int a = i >= bpp ? cur[i - bpp] : 0;
            int b = prev[i];
            int c = i >= bpp ? prev[i - bpp] : 0;
            dest[i] = filter switch
            {
                0 => cur[i],
                1 => (byte)(cur[i] - a),
                2 => (byte)(cur[i] - b),
                3 => (byte)(cur[i] - ((a + b) >> 1)),
                _ => (byte)(cur[i] - Paeth(a, b, c)),
            };
        }
    }

    public static byte Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a);
        int pb = Math.Abs(p - b);
        int pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc)
        {
            return (byte)a;
        }

        return pb <= pc ? (byte)b : (byte)c;
    }
}
