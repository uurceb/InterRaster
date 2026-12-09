using System.Diagnostics.CodeAnalysis;
using System.Text;
using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone.Formats.Pbm;

/// <summary>Netpbm family: PBM (P1/P4), PGM (P2/P5), PPM (P3/P6).</summary>
public sealed class PbmFormat : ImageFormatBase
{
    private PbmFormat()
    {
    }

    public static PbmFormat Instance { get; } = new();

    public override string Name => "PBM";

    public override string DefaultMimeType => "image/x-portable-pixmap";

    public override IEnumerable<string> MimeTypes => new[] { "image/x-portable-pixmap", "image/x-portable-anymap", "image/x-portable-graymap", "image/x-portable-bitmap" };

    public override IEnumerable<string> FileExtensions => new[] { "ppm", "pbm", "pgm", "pnm" };
}

public enum PbmColorType
{
    BlackAndWhite,
    Grayscale,
    Rgb,
}

public enum PbmEncoding
{
    /// <summary>ASCII text samples (P1, P2, P3).</summary>
    Plain,

    /// <summary>Raw binary samples (P4, P5, P6).</summary>
    Binary,
}

public sealed class PbmMetadata : IFormatMetadata
{
    public PbmColorType ColorType { get; set; } = PbmColorType.Rgb;

    public PbmEncoding Encoding { get; set; } = PbmEncoding.Binary;

    public int MaxValue { get; set; } = 255;

    public IFormatMetadata DeepClone() => (PbmMetadata)MemberwiseClone();
}

public sealed class PbmImageFormatDetector : IImageFormatDetector
{
    public int HeaderSize => 2;

    public bool TryDetectFormat(ReadOnlySpan<byte> header, [NotNullWhen(true)] out IImageFormat? format)
    {
        format = header.Length >= 3 && header[0] == 'P' && header[1] is >= (byte)'1' and <= (byte)'6' && IsWhiteSpace(header[2])
            ? PbmFormat.Instance
            : null;
        return format is not null;
    }

    internal static bool IsWhiteSpace(byte b) => b is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or 0x0B or 0x0C;
}

public sealed class PbmConfigurationModule : IImageFormatConfigurationModule
{
    public void Configure(ImageFormatManager manager)
    {
        manager.SetEncoder(PbmFormat.Instance, new PbmEncoder());
        manager.SetDecoder(PbmFormat.Instance, new PbmDecoder());
        manager.AddImageFormatDetector(new PbmImageFormatDetector());
    }
}

public sealed class PbmDecoder : IImageDecoder
{
    public ImageInfo Identify(DecoderOptions options, Stream stream)
    {
        byte[] d = StreamHelpers.ReadAll(stream);
        int pos = 0;
        Header h = ReadHeader(d, ref pos);
        var meta = new ImageMetadata();
        Apply(h, meta);
        int bits = h.Type switch { 1 or 4 => 1, 2 or 5 => h.MaxValue > 255 ? 16 : 8, _ => h.MaxValue > 255 ? 48 : 24 };
        return new ImageInfo(h.Width, h.Height, bits, 1, meta);
    }

    public Image<TPixel> Decode<TPixel>(DecoderOptions options, Stream stream)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        byte[] d = StreamHelpers.ReadAll(stream);
        int pos = 0;
        Header h = ReadHeader(d, ref pos);
        var image = new Image<TPixel>(options.Configuration, h.Width, h.Height);
        Apply(h, image.Metadata);

        int channels = h.Type is 3 or 6 ? 3 : 1;
        bool wide = h.MaxValue > 255;
        float scale = 1f / h.MaxValue;
        var row = new System.Numerics.Vector4[h.Width];
        Span<float> s = stackalloc float[3];
        for (int y = 0; y < h.Height; y++)
        {
            if (h.Type == 4)
            {
                int stride = (h.Width + 7) / 8;
                StreamHelpers.EnsureAvailable(d, pos, stride, "PBM");
                for (int x = 0; x < h.Width; x++)
                {
                    bool black = ((d[pos + (x / 8)] >> (7 - (x % 8))) & 1) != 0;
                    row[x] = black ? new(0, 0, 0, 1) : System.Numerics.Vector4.One;
                }

                pos += stride;
            }
            else
            {
                for (int x = 0; x < h.Width; x++)
                {
                    for (int c = 0; c < channels; c++)
                    {
                        int v;
                        if (h.Type <= 3)
                        {
                            v = h.Type == 1 ? ReadBit(d, ref pos) : ReadInt(d, ref pos);
                        }
                        else if (wide)
                        {
                            StreamHelpers.EnsureAvailable(d, pos, 2, "PBM");
                            v = (d[pos] << 8) | d[pos + 1];
                            pos += 2;
                        }
                        else
                        {
                            StreamHelpers.EnsureAvailable(d, pos, 1, "PBM");
                            v = d[pos++];
                        }

                        s[c] = h.Type == 1 ? (v == 1 ? 0f : 1f) : Math.Min(v, h.MaxValue) * scale;
                    }

                    row[x] = channels == 3 ? new(s[0], s[1], s[2], 1) : new(s[0], s[0], s[0], 1);
                }
            }

            PixelOperations.FromVector4<TPixel>(row, image.DangerousGetPixelRowSpan(y));
        }

        return image;
    }

    private static void Apply(Header h, ImageMetadata meta)
    {
        PbmMetadata m = meta.GetFormatMetadata<PbmMetadata>();
        m.ColorType = h.Type switch { 1 or 4 => PbmColorType.BlackAndWhite, 2 or 5 => PbmColorType.Grayscale, _ => PbmColorType.Rgb };
        m.Encoding = h.Type <= 3 ? PbmEncoding.Plain : PbmEncoding.Binary;
        m.MaxValue = h.MaxValue;
    }

    private readonly record struct Header(int Type, int Width, int Height, int MaxValue);

    private static Header ReadHeader(byte[] d, ref int pos)
    {
        StreamHelpers.EnsureAvailable(d, 0, 3, "PBM");
        if (d[0] != 'P' || d[1] < '1' || d[1] > '6')
        {
            throw new InvalidImageContentException("Not a Netpbm file.");
        }

        int type = d[1] - '0';
        pos = 2;
        int w = ReadInt(d, ref pos);
        int h = ReadInt(d, ref pos);
        int max = type is 1 or 4 ? 1 : ReadInt(d, ref pos);
        if (max is <= 0 or > 65535)
        {
            throw new InvalidImageContentException($"Invalid Netpbm max value {max}.");
        }

        StreamHelpers.ValidateDimensions(w, h, "PBM");

        // Exactly one whitespace byte separates the header from binary data.
        if (type >= 4)
        {
            pos++;
        }

        return new Header(type, w, h, max);
    }

    private static void SkipWhiteSpaceAndComments(byte[] d, ref int pos)
    {
        while (pos < d.Length)
        {
            if (d[pos] == '#')
            {
                while (pos < d.Length && d[pos] != '\n' && d[pos] != '\r')
                {
                    pos++;
                }
            }
            else if (PbmImageFormatDetector.IsWhiteSpace(d[pos]))
            {
                pos++;
            }
            else
            {
                return;
            }
        }
    }

    private static int ReadInt(byte[] d, ref int pos)
    {
        SkipWhiteSpaceAndComments(d, ref pos);
        int v = 0;
        bool any = false;
        while (pos < d.Length && d[pos] >= '0' && d[pos] <= '9')
        {
            v = checked((v * 10) + (d[pos++] - '0'));
            any = true;
        }

        if (!any)
        {
            throw new InvalidImageContentException("Invalid Netpbm data: number expected.");
        }

        return v;
    }

    private static int ReadBit(byte[] d, ref int pos)
    {
        SkipWhiteSpaceAndComments(d, ref pos);
        StreamHelpers.EnsureAvailable(d, pos, 1, "PBM");
        return d[pos++] == '1' ? 1 : 0;
    }
}

public sealed class PbmEncoder : IImageEncoder
{
    /// <summary>Gets the output color type. Null: taken from metadata, defaulting to RGB.</summary>
    public PbmColorType? ColorType { get; init; }

    public PbmEncoding? Encoding { get; init; }

    public void Encode<TPixel>(Image<TPixel> image, Stream stream)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        PbmMetadata meta = image.Metadata.GetFormatMetadata<PbmMetadata>();
        PbmColorType colorType = ColorType ?? meta.ColorType;
        PbmEncoding encoding = Encoding ?? meta.Encoding;
        bool binary = encoding == PbmEncoding.Binary;
        int magic = colorType switch { PbmColorType.BlackAndWhite => 1, PbmColorType.Grayscale => 2, _ => 3 } + (binary ? 3 : 0);

        var header = new StringBuilder();
        header.Append('P').Append(magic).Append('\n').Append(image.Width).Append(' ').Append(image.Height).Append('\n');
        if (colorType != PbmColorType.BlackAndWhite)
        {
            header.Append("255\n");
        }

        stream.Write(System.Text.Encoding.ASCII.GetBytes(header.ToString()));

        var row = new Rgba32[image.Width];
        var text = new StringBuilder();
        for (int y = 0; y < image.Height; y++)
        {
            PixelOperations.ToRgba32<TPixel>(image.DangerousGetPixelRowSpan(y), row);
            if (colorType == PbmColorType.BlackAndWhite && binary)
            {
                byte[] packed = new byte[(image.Width + 7) / 8];
                for (int x = 0; x < row.Length; x++)
                {
                    if (PixelPack.Luminance8(row[x].R, row[x].G, row[x].B) < 128)
                    {
                        packed[x / 8] |= (byte)(0x80 >> (x % 8));
                    }
                }

                stream.Write(packed);
                continue;
            }

            text.Clear();
            foreach (Rgba32 p in row)
            {
                switch (colorType)
                {
                    case PbmColorType.BlackAndWhite:
                        text.Append(PixelPack.Luminance8(p.R, p.G, p.B) < 128 ? "1 " : "0 ");
                        break;
                    case PbmColorType.Grayscale:
                        byte l = PixelPack.Luminance8(p.R, p.G, p.B);
                        if (binary)
                        {
                            stream.WriteByte(l);
                        }
                        else
                        {
                            text.Append(l).Append(' ');
                        }

                        break;
                    default:
                        if (binary)
                        {
                            stream.WriteByte(p.R);
                            stream.WriteByte(p.G);
                            stream.WriteByte(p.B);
                        }
                        else
                        {
                            text.Append(p.R).Append(' ').Append(p.G).Append(' ').Append(p.B).Append(' ');
                        }

                        break;
                }
            }

            if (!binary)
            {
                text.Append('\n');
                stream.Write(System.Text.Encoding.ASCII.GetBytes(text.ToString()));
            }
        }
    }
}
