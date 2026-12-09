using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone.Formats.Qoi;

/// <summary>The "Quite OK Image" format (https://qoiformat.org).</summary>
public sealed class QoiFormat : ImageFormatBase
{
    private QoiFormat()
    {
    }

    public static QoiFormat Instance { get; } = new();

    public override string Name => "QOI";

    public override string DefaultMimeType => "image/qoi";

    public override IEnumerable<string> MimeTypes => new[] { "image/qoi", "image/x-qoi" };

    public override IEnumerable<string> FileExtensions => new[] { "qoi" };
}

public enum QoiChannels : byte
{
    Rgb = 3,
    Rgba = 4,
}

public enum QoiColorSpace : byte
{
    SrgbWithLinearAlpha = 0,
    AllChannelsLinear = 1,
}

public sealed class QoiMetadata : IFormatMetadata
{
    public QoiChannels Channels { get; set; } = QoiChannels.Rgba;

    public QoiColorSpace ColorSpace { get; set; }

    public IFormatMetadata DeepClone() => (QoiMetadata)MemberwiseClone();
}

public sealed class QoiImageFormatDetector : IImageFormatDetector
{
    public int HeaderSize => 4;

    public bool TryDetectFormat(ReadOnlySpan<byte> header, [NotNullWhen(true)] out IImageFormat? format)
    {
        format = header.Length >= 4 && header[..4].SequenceEqual("qoif"u8) ? QoiFormat.Instance : null;
        return format is not null;
    }
}

public sealed class QoiConfigurationModule : IImageFormatConfigurationModule
{
    public void Configure(ImageFormatManager manager)
    {
        manager.SetEncoder(QoiFormat.Instance, new QoiEncoder());
        manager.SetDecoder(QoiFormat.Instance, new QoiDecoder());
        manager.AddImageFormatDetector(new QoiImageFormatDetector());
    }
}

internal static class QoiOps
{
    public const byte Index = 0x00;
    public const byte Diff = 0x40;
    public const byte Luma = 0x80;
    public const byte Run = 0xC0;
    public const byte Rgb = 0xFE;
    public const byte Rgba = 0xFF;
    public const byte Mask2 = 0xC0;

    public static int Hash(Rgba32 p) => ((p.R * 3) + (p.G * 5) + (p.B * 7) + (p.A * 11)) % 64;
}

public sealed class QoiDecoder : IImageDecoder
{
    public ImageInfo Identify(DecoderOptions options, Stream stream)
    {
        byte[] d = StreamHelpers.ReadAll(stream);
        (int w, int h, byte ch, byte cs) = ReadHeader(d);
        var meta = new ImageMetadata();
        QoiMetadata q = meta.GetFormatMetadata<QoiMetadata>();
        q.Channels = (QoiChannels)ch;
        q.ColorSpace = (QoiColorSpace)cs;
        return new ImageInfo(w, h, ch * 8, 1, meta);
    }

    public Image<TPixel> Decode<TPixel>(DecoderOptions options, Stream stream)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        byte[] d = StreamHelpers.ReadAll(stream);
        (int w, int h, byte ch, byte cs) = ReadHeader(d);
        var image = new Image<TPixel>(options.Configuration, w, h);
        QoiMetadata q = image.Metadata.GetFormatMetadata<QoiMetadata>();
        q.Channels = (QoiChannels)ch;
        q.ColorSpace = (QoiColorSpace)cs;

        Span<Rgba32> index = stackalloc Rgba32[64];
        var px = new Rgba32(0, 0, 0, 255);
        int pos = 14;
        int run = 0;
        int end = d.Length - 8;
        var row = new Rgba32[w];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (run > 0)
                {
                    run--;
                }
                else if (pos < end)
                {
                    byte b1 = d[pos++];
                    if (b1 == QoiOps.Rgb)
                    {
                        px.R = d[pos++];
                        px.G = d[pos++];
                        px.B = d[pos++];
                    }
                    else if (b1 == QoiOps.Rgba)
                    {
                        px.R = d[pos++];
                        px.G = d[pos++];
                        px.B = d[pos++];
                        px.A = d[pos++];
                    }
                    else
                    {
                        switch (b1 & QoiOps.Mask2)
                        {
                            case QoiOps.Index:
                                px = index[b1];
                                break;
                            case QoiOps.Diff:
                                px.R += (byte)(((b1 >> 4) & 3) - 2);
                                px.G += (byte)(((b1 >> 2) & 3) - 2);
                                px.B += (byte)((b1 & 3) - 2);
                                break;
                            case QoiOps.Luma:
                            {
                                byte b2 = d[pos++];
                                int vg = (b1 & 0x3F) - 32;
                                px.R += (byte)(vg - 8 + ((b2 >> 4) & 0x0F));
                                px.G += (byte)vg;
                                px.B += (byte)(vg - 8 + (b2 & 0x0F));
                                break;
                            }

                            default: // run
                                run = b1 & 0x3F;
                                break;
                        }
                    }

                    index[QoiOps.Hash(px)] = px;
                }

                row[x] = px;
            }

            PixelOperations.FromRgba32<TPixel>(row, image.DangerousGetPixelRowSpan(y));
        }

        return image;
    }

    private static (int W, int H, byte Channels, byte ColorSpace) ReadHeader(byte[] d)
    {
        StreamHelpers.EnsureAvailable(d, 0, 14, "QOI");
        if (!d.AsSpan(0, 4).SequenceEqual("qoif"u8))
        {
            throw new InvalidImageContentException("Not a QOI file.");
        }

        int w = (int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(4));
        int h = (int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(8));
        StreamHelpers.ValidateDimensions(w, h, "QOI");
        byte ch = d[12];
        if (ch is not (3 or 4))
        {
            throw new InvalidImageContentException($"Invalid QOI channel count {ch}.");
        }

        return (w, h, ch, d[13]);
    }
}

public sealed class QoiEncoder : IImageEncoder
{
    /// <summary>Gets the channel count to declare. Null: RGBA if the pixel format has alpha.</summary>
    public QoiChannels? Channels { get; init; }

    public QoiColorSpace? ColorSpace { get; init; }

    public void Encode<TPixel>(Image<TPixel> image, Stream stream)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        QoiMetadata meta = image.Metadata.GetFormatMetadata<QoiMetadata>();
        QoiChannels channels = Channels ?? (TPixel.HasAlpha ? QoiChannels.Rgba : QoiChannels.Rgb);
        stream.Write("qoif"u8);
        stream.WriteUInt32BigEndian((uint)image.Width);
        stream.WriteUInt32BigEndian((uint)image.Height);
        stream.WriteByte((byte)channels);
        stream.WriteByte((byte)(ColorSpace ?? meta.ColorSpace));

        var index = new Rgba32[64];
        var prev = new Rgba32(0, 0, 0, 255);
        int run = 0;
        var row = new Rgba32[image.Width];
        using var output = new MemoryStream();
        int total = image.Width * image.Height;
        int n = 0;
        for (int y = 0; y < image.Height; y++)
        {
            PixelOperations.ToRgba32<TPixel>(image.DangerousGetPixelRowSpan(y), row);
            foreach (Rgba32 raw in row)
            {
                Rgba32 px = raw;
                if (channels == QoiChannels.Rgb)
                {
                    px.A = 255;
                }

                n++;
                if (px == prev)
                {
                    run++;
                    if (run == 62 || n == total)
                    {
                        output.WriteByte((byte)(QoiOps.Run | (run - 1)));
                        run = 0;
                    }

                    continue;
                }

                if (run > 0)
                {
                    output.WriteByte((byte)(QoiOps.Run | (run - 1)));
                    run = 0;
                }

                int h = QoiOps.Hash(px);
                if (index[h] == px)
                {
                    output.WriteByte((byte)(QoiOps.Index | h));
                }
                else
                {
                    index[h] = px;
                    if (px.A == prev.A)
                    {
                        int vr = (sbyte)(byte)(px.R - prev.R);
                        int vg = (sbyte)(byte)(px.G - prev.G);
                        int vb = (sbyte)(byte)(px.B - prev.B);
                        int vgr = vr - vg;
                        int vgb = vb - vg;
                        if (vr is > -3 and < 2 && vg is > -3 and < 2 && vb is > -3 and < 2)
                        {
                            output.WriteByte((byte)(QoiOps.Diff | ((vr + 2) << 4) | ((vg + 2) << 2) | (vb + 2)));
                        }
                        else if (vgr is > -9 and < 8 && vg is > -33 and < 32 && vgb is > -9 and < 8)
                        {
                            output.WriteByte((byte)(QoiOps.Luma | (vg + 32)));
                            output.WriteByte((byte)(((vgr + 8) << 4) | (vgb + 8)));
                        }
                        else
                        {
                            output.WriteByte(QoiOps.Rgb);
                            output.WriteByte(px.R);
                            output.WriteByte(px.G);
                            output.WriteByte(px.B);
                        }
                    }
                    else
                    {
                        output.WriteByte(QoiOps.Rgba);
                        output.WriteByte(px.R);
                        output.WriteByte(px.G);
                        output.WriteByte(px.B);
                        output.WriteByte(px.A);
                    }
                }

                prev = px;
            }
        }

        output.Position = 0;
        output.CopyTo(stream);
        stream.Write(new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 });
    }
}
