using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;
using ImageSharpClone.Processing;

namespace ImageSharpClone.Formats.Bmp;

/// <summary>Windows bitmap.</summary>
public sealed class BmpFormat : ImageFormatBase
{
    private BmpFormat()
    {
    }

    public static BmpFormat Instance { get; } = new();

    public override string Name => "BMP";

    public override string DefaultMimeType => "image/bmp";

    public override IEnumerable<string> MimeTypes => new[] { "image/bmp", "image/x-windows-bmp" };

    public override IEnumerable<string> FileExtensions => new[] { "bmp", "bm", "dib" };
}

public enum BmpBitsPerPixel : short
{
    /// <summary>Palette based, 256 colors.</summary>
    Pixel8 = 8,
    Pixel24 = 24,
    Pixel32 = 32,
}

public sealed class BmpMetadata : IFormatMetadata
{
    public BmpBitsPerPixel BitsPerPixel { get; set; } = BmpBitsPerPixel.Pixel24;

    public IFormatMetadata DeepClone() => (BmpMetadata)MemberwiseClone();
}

public sealed class BmpImageFormatDetector : IImageFormatDetector
{
    public int HeaderSize => 2;

    public bool TryDetectFormat(ReadOnlySpan<byte> header, [NotNullWhen(true)] out IImageFormat? format)
    {
        format = header.Length >= 2 && header[0] == 'B' && header[1] == 'M' ? BmpFormat.Instance : null;
        return format is not null;
    }
}

public sealed class BmpConfigurationModule : IImageFormatConfigurationModule
{
    public void Configure(ImageFormatManager manager)
    {
        manager.SetEncoder(BmpFormat.Instance, new BmpEncoder());
        manager.SetDecoder(BmpFormat.Instance, new BmpDecoder());
        manager.AddImageFormatDetector(new BmpImageFormatDetector());
    }
}

/// <summary>
/// Decodes BMP files: 1/2/4/8 bit palettes, 16/24/32 bit RGB, bitfields, RLE4/RLE8, top-down and bottom-up,
/// OS/2 core headers and V2-V5 info headers.
/// </summary>
public sealed class BmpDecoder : IImageDecoder
{
    private const int BiRgb = 0;
    private const int BiRle8 = 1;
    private const int BiRle4 = 2;
    private const int BiBitfields = 3;
    private const int BiAlphaBitfields = 6;

    public ImageInfo Identify(DecoderOptions options, Stream stream)
    {
        Header h = ReadHeader(StreamHelpers.ReadAll(stream));
        var meta = new ImageMetadata();
        ApplyMetadata(h, meta);
        return new ImageInfo(h.Width, Math.Abs(h.Height), h.BitCount, 1, meta);
    }

    public Image<TPixel> Decode<TPixel>(DecoderOptions options, Stream stream)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        byte[] data = StreamHelpers.ReadAll(stream);
        Header h = ReadHeader(data);
        int width = h.Width;
        int height = Math.Abs(h.Height);
        bool topDown = h.Height < 0;

        var pixels = new Rgba32[width * height];
        switch (h.Compression)
        {
            case BiRle8:
            case BiRle4:
                DecodeRle(data, h, pixels, width, height);
                break;
            case BiRgb:
            case BiBitfields:
            case BiAlphaBitfields:
                DecodeUncompressed(data, h, pixels, width, height);
                break;
            default:
                throw new NotSupportedImageFormatException($"BMP compression {h.Compression} is not supported.");
        }

        var image = new Image<TPixel>(options.Configuration, width, height);
        ApplyMetadata(h, image.Metadata);
        for (int y = 0; y < height; y++)
        {
            int srcRow = topDown ? y : height - 1 - y;
            PixelOperations.FromRgba32<TPixel>(pixels.AsSpan(srcRow * width, width), image.DangerousGetPixelRowSpan(y));
        }

        return image;
    }

    private static void ApplyMetadata(Header h, ImageMetadata meta)
    {
        if (h.XPelsPerMeter > 0 && h.YPelsPerMeter > 0)
        {
            meta.HorizontalResolution = h.XPelsPerMeter;
            meta.VerticalResolution = h.YPelsPerMeter;
            meta.ResolutionUnits = PixelResolutionUnit.PixelsPerMeter;
        }

        meta.GetFormatMetadata<BmpMetadata>().BitsPerPixel = h.BitCount switch
        {
            32 => BmpBitsPerPixel.Pixel32,
            <= 8 => BmpBitsPerPixel.Pixel8,
            _ => BmpBitsPerPixel.Pixel24,
        };
    }

    private static void DecodeUncompressed(byte[] data, Header h, Rgba32[] pixels, int width, int height)
    {
        int stride = ((width * h.BitCount) + 31) / 32 * 4;
        StreamHelpers.EnsureAvailable(data, h.DataOffset, stride * (height - 1) + (((width * h.BitCount) + 7) / 8), "BMP");

        // Bitfield masks
        uint rMask = h.RedMask, gMask = h.GreenMask, bMask = h.BlueMask, aMask = h.AlphaMask;
        bool bitfields = h.Compression is BiBitfields or BiAlphaBitfields;
        if (!bitfields && h.BitCount == 16)
        {
            (rMask, gMask, bMask, aMask) = (0x7C00, 0x03E0, 0x001F, 0);
        }

        bool anyAlpha = false;
        for (int row = 0; row < height; row++)
        {
            ReadOnlySpan<byte> src = data.AsSpan(h.DataOffset + (row * stride));
            Span<Rgba32> dst = pixels.AsSpan(row * width, width);
            switch (h.BitCount)
            {
                case 1:
                case 2:
                case 4:
                case 8:
                {
                    int bits = h.BitCount;
                    int perByte = 8 / bits;
                    int mask = (1 << bits) - 1;
                    for (int x = 0; x < width; x++)
                    {
                        int b = src[x / perByte];
                        int shift = 8 - (((x % perByte) + 1) * bits);
                        int idx = (b >> shift) & mask;
                        dst[x] = idx < h.Palette.Length ? h.Palette[idx] : new Rgba32(0, 0, 0, 255);
                    }

                    break;
                }

                case 16:
                    for (int x = 0; x < width; x++)
                    {
                        uint v = BinaryPrimitives.ReadUInt16LittleEndian(src[(x * 2)..]);
                        dst[x] = FromMasks(v, rMask, gMask, bMask, aMask);
                        anyAlpha |= aMask != 0 && dst[x].A != 0;
                    }

                    break;
                case 24:
                    for (int x = 0; x < width; x++)
                    {
                        dst[x] = new Rgba32(src[(x * 3) + 2], src[(x * 3) + 1], src[x * 3], 255);
                    }

                    break;
                case 32:
                    for (int x = 0; x < width; x++)
                    {
                        if (bitfields)
                        {
                            uint v = BinaryPrimitives.ReadUInt32LittleEndian(src[(x * 4)..]);
                            dst[x] = FromMasks(v, rMask, gMask, bMask, aMask);
                        }
                        else
                        {
                            dst[x] = new Rgba32(src[(x * 4) + 2], src[(x * 4) + 1], src[x * 4], src[(x * 4) + 3]);
                        }

                        anyAlpha |= dst[x].A != 0;
                    }

                    break;
                default:
                    throw new NotSupportedImageFormatException($"BMP bit count {h.BitCount} is not supported.");
            }
        }

        // BI_RGB 32 bit stores an unused "reserved" byte (as Windows and most readers treat it): force opaque.
        // Alpha is only honoured when an alpha mask is declared; an all-zero alpha channel also means opaque.
        bool alphaChannel = h.BitCount is 16 or 32 && bitfields && aMask != 0;
        if (h.BitCount == 32 && (!alphaChannel || !anyAlpha))
        {
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i].A = 255;
            }
        }
    }

    private static Rgba32 FromMasks(uint v, uint rMask, uint gMask, uint bMask, uint aMask) =>
        new(Extract(v, rMask), Extract(v, gMask), Extract(v, bMask), aMask == 0 ? (byte)255 : Extract(v, aMask));

    private static byte Extract(uint v, uint mask)
    {
        if (mask == 0)
        {
            return 0;
        }

        int shift = BitOperations.TrailingZeroCount(mask);
        int bits = BitOperations.PopCount(mask);
        uint value = (v & mask) >> shift;
        uint max = (1u << bits) - 1;
        return (byte)((value * 255 + (max / 2)) / max);
    }

    private static void DecodeRle(byte[] data, Header h, Rgba32[] pixels, int width, int height)
    {
        // Rows are stored bottom-up; we write in file order (row 0 = first in file).
        bool rle4 = h.Compression == BiRle4;
        int pos = h.DataOffset;
        int x = 0, y = 0;
        Rgba32 Lookup(int idx) => idx < h.Palette.Length ? h.Palette[idx] : new Rgba32(0, 0, 0, 255);
        void Put(int idx)
        {
            if (x < width && y < height)
            {
                pixels[(y * width) + x] = Lookup(idx);
            }

            x++;
        }

        // Undefined pixels (skipped by delta escapes) are transparent black per spec practice.
        while (pos + 1 < data.Length && y < height)
        {
            int count = data[pos++];
            int value = data[pos++];
            if (count > 0)
            {
                for (int i = 0; i < count; i++)
                {
                    Put(rle4 ? ((i & 1) == 0 ? value >> 4 : value & 0x0F) : value);
                }

                continue;
            }

            switch (value)
            {
                case 0: // end of line
                    x = 0;
                    y++;
                    break;
                case 1: // end of bitmap
                    return;
                case 2: // delta
                    if (pos + 1 >= data.Length)
                    {
                        return;
                    }

                    x += data[pos++];
                    y += data[pos++];
                    break;
                default: // absolute run
                {
                    int n = value;
                    int bytes = rle4 ? (n + 1) / 2 : n;
                    for (int i = 0; i < n && pos + (rle4 ? i / 2 : i) < data.Length; i++)
                    {
                        int b = data[pos + (rle4 ? i / 2 : i)];
                        Put(rle4 ? ((i & 1) == 0 ? b >> 4 : b & 0x0F) : b);
                    }

                    pos += bytes + (bytes & 1); // word aligned
                    break;
                }
            }
        }
    }

    private sealed class Header
    {
        public int DataOffset;
        public int Width;
        public int Height;
        public int BitCount;
        public int Compression;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint RedMask;
        public uint GreenMask;
        public uint BlueMask;
        public uint AlphaMask;
        public Rgba32[] Palette = Array.Empty<Rgba32>();
    }

    private static Header ReadHeader(byte[] d)
    {
        StreamHelpers.EnsureAvailable(d, 0, 18, "BMP");
        if (d[0] != 'B' || d[1] != 'M')
        {
            throw new InvalidImageContentException("Not a BMP file.");
        }

        var h = new Header { DataOffset = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(10)) };
        int infoSize = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(14));
        StreamHelpers.EnsureAvailable(d, 14, infoSize, "BMP");
        ReadOnlySpan<byte> info = d.AsSpan(14, infoSize);
        int paletteEntrySize = 4;
        if (infoSize == 12)
        {
            // OS/2 BITMAPCOREHEADER
            h.Width = BinaryPrimitives.ReadInt16LittleEndian(info[4..]);
            h.Height = BinaryPrimitives.ReadInt16LittleEndian(info[6..]);
            h.BitCount = BinaryPrimitives.ReadInt16LittleEndian(info[10..]);
            paletteEntrySize = 3;
        }
        else if (infoSize >= 40)
        {
            h.Width = BinaryPrimitives.ReadInt32LittleEndian(info[4..]);
            h.Height = BinaryPrimitives.ReadInt32LittleEndian(info[8..]);
            h.BitCount = BinaryPrimitives.ReadInt16LittleEndian(info[14..]);
            h.Compression = BinaryPrimitives.ReadInt32LittleEndian(info[16..]);
            h.XPelsPerMeter = BinaryPrimitives.ReadInt32LittleEndian(info[24..]);
            h.YPelsPerMeter = BinaryPrimitives.ReadInt32LittleEndian(info[28..]);
            int colorsUsed = BinaryPrimitives.ReadInt32LittleEndian(info[32..]);

            if (infoSize >= 52)
            {
                h.RedMask = BinaryPrimitives.ReadUInt32LittleEndian(info[40..]);
                h.GreenMask = BinaryPrimitives.ReadUInt32LittleEndian(info[44..]);
                h.BlueMask = BinaryPrimitives.ReadUInt32LittleEndian(info[48..]);
            }

            if (infoSize >= 56)
            {
                h.AlphaMask = BinaryPrimitives.ReadUInt32LittleEndian(info[52..]);
            }

            int afterInfo = 14 + infoSize;
            if (infoSize == 40 && h.Compression is BiBitfields or BiAlphaBitfields)
            {
                // Masks follow the 40 byte header.
                int maskCount = h.Compression == BiAlphaBitfields ? 4 : 3;
                StreamHelpers.EnsureAvailable(d, afterInfo, maskCount * 4, "BMP");
                h.RedMask = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(afterInfo));
                h.GreenMask = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(afterInfo + 4));
                h.BlueMask = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(afterInfo + 8));
                if (maskCount == 4)
                {
                    h.AlphaMask = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(afterInfo + 12));
                }

                afterInfo += maskCount * 4;
            }

            if (h.BitCount <= 8)
            {
                int n = colorsUsed > 0 ? Math.Min(colorsUsed, 1 << h.BitCount) : 1 << h.BitCount;
                h.Palette = ReadPalette(d, afterInfo, n, 4);
            }
        }
        else
        {
            throw new NotSupportedImageFormatException($"Unsupported BMP header size {infoSize}.");
        }

        if (infoSize == 12 && h.BitCount <= 8)
        {
            h.Palette = ReadPalette(d, 14 + 12, 1 << h.BitCount, paletteEntrySize);
        }

        StreamHelpers.ValidateDimensions(h.Width, Math.Abs(h.Height), "BMP");
        return h;
    }

    private static Rgba32[] ReadPalette(byte[] d, int offset, int count, int entrySize)
    {
        count = Math.Max(0, Math.Min(count, (d.Length - offset) / entrySize));
        var pal = new Rgba32[count];
        for (int i = 0; i < count; i++)
        {
            int o = offset + (i * entrySize);
            pal[i] = new Rgba32(d[o + 2], d[o + 1], d[o], 255);
        }

        return pal;
    }
}

/// <summary>Encodes images as BMP (8 bit palette, 24 bit or 32 bit with alpha).</summary>
public sealed class BmpEncoder : IImageEncoder
{
    /// <summary>Gets the bits per pixel. When null: 32 if the pixel format has alpha, otherwise 24.</summary>
    public BmpBitsPerPixel? BitsPerPixel { get; init; }

    /// <summary>Gets the quantizer used for 8 bit output.</summary>
    public IQuantizer? Quantizer { get; init; }

    public void Encode<TPixel>(Image<TPixel> image, Stream stream)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        BmpBitsPerPixel bpp = BitsPerPixel ?? (TPixel.HasAlpha ? BmpBitsPerPixel.Pixel32 : BmpBitsPerPixel.Pixel24);
        int bits = (int)bpp;
        int w = image.Width;
        int h = image.Height;
        int stride = ((w * bits) + 31) / 32 * 4;

        IndexedImageFrame? indexed = bpp == BmpBitsPerPixel.Pixel8
            ? (Quantizer ?? new OctreeQuantizer()).Quantize(image.Frames.RootFrame)
            : null;
        int paletteSize = indexed is null ? 0 : 256 * 4;

        // 32 bit uses a BITMAPV4HEADER so alpha is explicitly described.
        int infoSize = bpp == BmpBitsPerPixel.Pixel32 ? 108 : 40;
        int dataOffset = 14 + infoSize + paletteSize;
        int fileSize = dataOffset + (stride * h);

        stream.WriteByte((byte)'B');
        stream.WriteByte((byte)'M');
        stream.WriteUInt32LittleEndian((uint)fileSize);
        stream.WriteUInt32LittleEndian(0);
        stream.WriteUInt32LittleEndian((uint)dataOffset);

        (double ppiX, double ppiY) = image.Metadata.GetResolutionInPpi();
        byte[] info = new byte[infoSize];
        BinaryPrimitives.WriteInt32LittleEndian(info, infoSize);
        BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(4), w);
        BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(8), h);
        BinaryPrimitives.WriteInt16LittleEndian(info.AsSpan(12), 1);
        BinaryPrimitives.WriteInt16LittleEndian(info.AsSpan(14), (short)bits);
        BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(16), bpp == BmpBitsPerPixel.Pixel32 ? 3 : 0);
        BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(20), stride * h);
        BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(24), (int)Math.Round(ppiX / 0.0254));
        BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(28), (int)Math.Round(ppiY / 0.0254));
        BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(32), indexed is null ? 0 : 256);
        if (infoSize == 108)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(40), 0x00FF0000);
            BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(44), 0x0000FF00);
            BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(48), 0x000000FF);
            BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(52), 0xFF000000);
            BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(56), 0x73524742); // 'sRGB'
        }

        stream.Write(info);

        if (indexed is not null)
        {
            byte[] pal = new byte[256 * 4];
            for (int i = 0; i < indexed.Palette.Length; i++)
            {
                pal[i * 4] = indexed.Palette[i].B;
                pal[(i * 4) + 1] = indexed.Palette[i].G;
                pal[(i * 4) + 2] = indexed.Palette[i].R;
            }

            stream.Write(pal);
        }

        byte[] row = new byte[stride];
        var rgba = new Rgba32[w];
        for (int y = h - 1; y >= 0; y--)
        {
            Array.Clear(row);
            if (indexed is not null)
            {
                indexed.GetRow(y).CopyTo(row);
            }
            else
            {
                PixelOperations.ToRgba32<TPixel>(image.DangerousGetPixelRowSpan(y), rgba);
                for (int x = 0; x < w; x++)
                {
                    Rgba32 p = rgba[x];
                    if (bits == 24)
                    {
                        row[x * 3] = p.B;
                        row[(x * 3) + 1] = p.G;
                        row[(x * 3) + 2] = p.R;
                    }
                    else
                    {
                        row[x * 4] = p.B;
                        row[(x * 4) + 1] = p.G;
                        row[(x * 4) + 2] = p.R;
                        row[(x * 4) + 3] = p.A;
                    }
                }
            }

            stream.Write(row);
        }
    }
}
