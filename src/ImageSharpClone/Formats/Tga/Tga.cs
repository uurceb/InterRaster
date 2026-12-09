using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone.Formats.Tga;

/// <summary>Truevision TGA.</summary>
public sealed class TgaFormat : ImageFormatBase
{
    private TgaFormat()
    {
    }

    public static TgaFormat Instance { get; } = new();

    public override string Name => "TGA";

    public override string DefaultMimeType => "image/tga";

    public override IEnumerable<string> MimeTypes => new[] { "image/tga", "image/x-tga", "image/x-targa" };

    public override IEnumerable<string> FileExtensions => new[] { "tga", "vda", "icb", "vst" };
}

public enum TgaBitsPerPixel : byte
{
    Pixel8 = 8,
    Pixel16 = 16,
    Pixel24 = 24,
    Pixel32 = 32,
}

public enum TgaCompression
{
    None,
    RunLength,
}

public sealed class TgaMetadata : IFormatMetadata
{
    public TgaBitsPerPixel BitsPerPixel { get; set; } = TgaBitsPerPixel.Pixel24;

    public IFormatMetadata DeepClone() => (TgaMetadata)MemberwiseClone();
}

/// <summary>TGA has no magic number; the header fields are validated heuristically.</summary>
public sealed class TgaImageFormatDetector : IImageFormatDetector
{
    public int HeaderSize => 18;

    public bool TryDetectFormat(ReadOnlySpan<byte> h, [NotNullWhen(true)] out IImageFormat? format)
    {
        format = null;
        if (h.Length < 18)
        {
            return false;
        }

        byte colorMapType = h[1];
        byte imageType = h[2];
        byte depth = h[16];
        int w = BinaryPrimitives.ReadUInt16LittleEndian(h[12..]);
        int hh = BinaryPrimitives.ReadUInt16LittleEndian(h[14..]);
        bool typeOk = imageType is 1 or 2 or 3 or 9 or 10 or 11;
        bool depthOk = depth is 8 or 15 or 16 or 24 or 32;
        if (colorMapType > 1 || !typeOk || !depthOk || w == 0 || hh == 0)
        {
            return false;
        }

        if ((imageType is 1 or 9) != (colorMapType == 1))
        {
            return false;
        }

        format = TgaFormat.Instance;
        return true;
    }
}

public sealed class TgaConfigurationModule : IImageFormatConfigurationModule
{
    public void Configure(ImageFormatManager manager)
    {
        manager.SetEncoder(TgaFormat.Instance, new TgaEncoder());
        manager.SetDecoder(TgaFormat.Instance, new TgaDecoder());
        manager.AddImageFormatDetector(new TgaImageFormatDetector());
    }
}

/// <summary>Decodes color-mapped, true-color and grayscale TGA images, raw or RLE.</summary>
public sealed class TgaDecoder : IImageDecoder
{
    public ImageInfo Identify(DecoderOptions options, Stream stream)
    {
        byte[] d = StreamHelpers.ReadAll(stream);
        StreamHelpers.EnsureAvailable(d, 0, 18, "TGA");
        var meta = new ImageMetadata();
        meta.GetFormatMetadata<TgaMetadata>().BitsPerPixel = ToBpp(d[16]);
        return new ImageInfo(BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(12)), BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(14)), d[16], 1, meta);
    }

    public Image<TPixel> Decode<TPixel>(DecoderOptions options, Stream stream)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        byte[] d = StreamHelpers.ReadAll(stream);
        StreamHelpers.EnsureAvailable(d, 0, 18, "TGA");
        int idLength = d[0];
        int imageType = d[2];
        int cmFirst = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(3));
        int cmLength = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(5));
        int cmDepth = d[7];
        int w = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(12));
        int h = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(14));
        int depth = d[16];
        byte descriptor = d[17];
        int alphaBits = descriptor & 0x0F;
        bool topOrigin = (descriptor & 0x20) != 0;
        bool rightOrigin = (descriptor & 0x10) != 0;
        StreamHelpers.ValidateDimensions(w, h, "TGA");

        int pos = 18 + idLength;
        Rgba32[] palette = Array.Empty<Rgba32>();
        if (d[1] == 1)
        {
            int entryBytes = (cmDepth + 7) / 8;
            StreamHelpers.EnsureAvailable(d, pos, cmLength * entryBytes, "TGA");
            palette = new Rgba32[cmFirst + cmLength];
            for (int i = 0; i < cmLength; i++)
            {
                palette[cmFirst + i] = ReadColor(d, pos + (i * entryBytes), cmDepth, alphaBits > 0 || cmDepth == 32);
            }

            pos += cmLength * entryBytes;
        }

        bool rle = imageType >= 9;
        bool gray = imageType is 3 or 11;
        bool mapped = imageType is 1 or 9;
        int bytesPerPixel = (depth + 7) / 8;
        int count = w * h;
        var pixels = new Rgba32[count];
        bool useAlpha = depth == 32 || (depth == 16 && alphaBits > 0);

        Rgba32 Decode1(int offset)
        {
            if (mapped)
            {
                int idx = bytesPerPixel == 1 ? d[offset] : BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(offset));
                return idx < palette.Length ? palette[idx] : new Rgba32(0, 0, 0, 255);
            }

            if (gray)
            {
                byte g = d[offset];
                return new Rgba32(g, g, g, bytesPerPixel == 2 ? d[offset + 1] : (byte)255);
            }

            return ReadColor(d, offset, depth, useAlpha);
        }

        if (!rle)
        {
            StreamHelpers.EnsureAvailable(d, pos, count * bytesPerPixel, "TGA");
            for (int i = 0; i < count; i++)
            {
                pixels[i] = Decode1(pos + (i * bytesPerPixel));
            }
        }
        else
        {
            int i = 0;
            while (i < count && pos < d.Length)
            {
                int header = d[pos++];
                int run = (header & 0x7F) + 1;
                if ((header & 0x80) != 0)
                {
                    StreamHelpers.EnsureAvailable(d, pos, bytesPerPixel, "TGA");
                    Rgba32 c = Decode1(pos);
                    pos += bytesPerPixel;
                    for (int k = 0; k < run && i < count; k++)
                    {
                        pixels[i++] = c;
                    }
                }
                else
                {
                    for (int k = 0; k < run && i < count; k++)
                    {
                        StreamHelpers.EnsureAvailable(d, pos, bytesPerPixel, "TGA");
                        pixels[i++] = Decode1(pos);
                        pos += bytesPerPixel;
                    }
                }
            }
        }

        // An all-zero alpha channel almost always means "no alpha" in practice.
        if (useAlpha && !mapped && Array.TrueForAll(pixels, p => p.A == 0))
        {
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i].A = 255;
            }
        }

        var image = new Image<TPixel>(options.Configuration, w, h);
        image.Metadata.GetFormatMetadata<TgaMetadata>().BitsPerPixel = ToBpp(depth);
        var row = new Rgba32[w];
        for (int y = 0; y < h; y++)
        {
            int srcY = topOrigin ? y : h - 1 - y;
            pixels.AsSpan(srcY * w, w).CopyTo(row);
            if (rightOrigin)
            {
                row.AsSpan().Reverse();
            }

            PixelOperations.FromRgba32<TPixel>(row, image.DangerousGetPixelRowSpan(y));
        }

        return image;
    }

    private static TgaBitsPerPixel ToBpp(int depth) => depth switch
    {
        8 => TgaBitsPerPixel.Pixel8,
        15 or 16 => TgaBitsPerPixel.Pixel16,
        32 => TgaBitsPerPixel.Pixel32,
        _ => TgaBitsPerPixel.Pixel24,
    };

    private static Rgba32 ReadColor(byte[] d, int o, int depth, bool alpha)
    {
        switch (depth)
        {
            case 15:
            case 16:
            {
                int v = d[o] | (d[o + 1] << 8);
                byte r = (byte)(((v >> 10) & 0x1F) * 255 / 31);
                byte g = (byte)(((v >> 5) & 0x1F) * 255 / 31);
                byte b = (byte)((v & 0x1F) * 255 / 31);
                return new Rgba32(r, g, b, alpha && depth == 16 ? ((v & 0x8000) != 0 ? (byte)255 : (byte)0) : (byte)255);
            }

            case 24:
                return new Rgba32(d[o + 2], d[o + 1], d[o], 255);
            case 32:
                return new Rgba32(d[o + 2], d[o + 1], d[o], alpha ? d[o + 3] : (byte)255);
            default:
                byte gr = d[o];
                return new Rgba32(gr, gr, gr, 255);
        }
    }
}

/// <summary>Encodes TGA images (8 bit gray, 24 or 32 bit color), raw or RLE.</summary>
public sealed class TgaEncoder : IImageEncoder
{
    /// <summary>Gets the bits per pixel. Null: 32 if the pixel format has alpha, otherwise 24.</summary>
    public TgaBitsPerPixel? BitsPerPixel { get; init; }

    public TgaCompression Compression { get; init; } = TgaCompression.RunLength;

    public void Encode<TPixel>(Image<TPixel> image, Stream stream)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TgaBitsPerPixel bpp = BitsPerPixel ?? (TPixel.HasAlpha ? TgaBitsPerPixel.Pixel32 : TgaBitsPerPixel.Pixel24);
        if (bpp == TgaBitsPerPixel.Pixel16)
        {
            bpp = TgaBitsPerPixel.Pixel32;
        }

        bool rle = Compression == TgaCompression.RunLength;
        bool gray = bpp == TgaBitsPerPixel.Pixel8;
        int bytes = (int)bpp / 8;
        byte[] header = new byte[18];
        header[2] = (byte)(gray ? (rle ? 11 : 3) : (rle ? 10 : 2));
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), (ushort)image.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), (ushort)image.Height);
        header[16] = (byte)bpp;
        header[17] = (byte)(0x20 | (bpp == TgaBitsPerPixel.Pixel32 ? 8 : 0)); // top-left origin
        stream.Write(header);

        var rgba = new Rgba32[image.Width];
        byte[] px = new byte[image.Width * bytes];
        using var buffer = new MemoryStream();
        for (int y = 0; y < image.Height; y++)
        {
            PixelOperations.ToRgba32<TPixel>(image.DangerousGetPixelRowSpan(y), rgba);
            for (int x = 0; x < rgba.Length; x++)
            {
                Rgba32 p = rgba[x];
                int o = x * bytes;
                if (gray)
                {
                    px[o] = PixelPack.Luminance8(p.R, p.G, p.B);
                }
                else
                {
                    px[o] = p.B;
                    px[o + 1] = p.G;
                    px[o + 2] = p.R;
                    if (bytes == 4)
                    {
                        px[o + 3] = p.A;
                    }
                }
            }

            if (!rle)
            {
                buffer.Write(px);
            }
            else
            {
                WriteRleRow(buffer, px, bytes);
            }
        }

        buffer.Position = 0;
        buffer.CopyTo(stream);

        // TGA 2.0 footer
        stream.Write(new byte[8]);
        stream.Write("TRUEVISION-XFILE.\0"u8);
    }

    private static void WriteRleRow(Stream s, byte[] px, int bytes)
    {
        int n = px.Length / bytes;
        int i = 0;
        bool Same(int a, int b) => px.AsSpan(a * bytes, bytes).SequenceEqual(px.AsSpan(b * bytes, bytes));
        while (i < n)
        {
            int run = 1;
            while (i + run < n && run < 128 && Same(i, i + run))
            {
                run++;
            }

            if (run > 1)
            {
                s.WriteByte((byte)(0x80 | (run - 1)));
                s.Write(px, i * bytes, bytes);
                i += run;
                continue;
            }

            int start = i;
            int raw = 0;
            while (i < n && raw < 128 && !(i + 1 < n && Same(i, i + 1)))
            {
                i++;
                raw++;
            }

            if (raw == 0)
            {
                continue;
            }

            s.WriteByte((byte)(raw - 1));
            s.Write(px, start * bytes, raw * bytes);
        }
    }
}
