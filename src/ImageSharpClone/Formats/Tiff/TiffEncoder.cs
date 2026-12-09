using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone.Formats.Tiff;

/// <summary>
/// Encodes (multi-page) little endian TIFF files: 8/16 bit gray, 24/48 bit RGB, 32/64 bit RGBA, with
/// optional LZW, Deflate or PackBits compression. Every frame is written as a page.
/// </summary>
public sealed class TiffEncoder : IImageEncoder
{
    /// <summary>Gets the compression. Null: metadata value, else LZW.</summary>
    public TiffCompression? Compression { get; init; }

    /// <summary>Gets the output layout. Null: chosen from the metadata and pixel format.</summary>
    public TiffBitsPerPixel? BitsPerPixel { get; init; }

    /// <summary>Gets the predictor used with LZW / Deflate.</summary>
    public TiffPredictor Predictor { get; init; } = TiffPredictor.Horizontal;

    public void Encode<TPixel>(Image<TPixel> image, Stream stream)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TiffMetadata tm = image.Metadata.GetTiffMetadata();
        TiffCompression compression = Compression ?? tm.Compression ?? TiffCompression.Lzw;
        TiffBitsPerPixel layout = BitsPerPixel ?? tm.BitsPerPixel ?? DefaultLayout<TPixel>();
        (int spp, int bps, bool gray, bool alpha) = layout switch
        {
            TiffBitsPerPixel.Bit8 => (1, 8, true, false),
            TiffBitsPerPixel.Bit16 => (1, 16, true, false),
            TiffBitsPerPixel.Bit24 => (3, 8, false, false),
            TiffBitsPerPixel.Bit32 => (4, 8, false, true),
            TiffBitsPerPixel.Bit48 => (3, 16, false, false),
            _ => (4, 16, false, true),
        };
        bool usePredictor = Predictor == TiffPredictor.Horizontal && compression is TiffCompression.Lzw or TiffCompression.Deflate;

        using var ms = new MemoryStream();
        ms.Write("II*\0"u8);
        ms.WriteUInt32LittleEndian(0); // first IFD offset, patched below
        long pointerToPatch = 4;

        int w = image.Width;
        int h = image.Height;
        int rowBytes = w * spp * bps / 8;
        int rowsPerStrip = Math.Max(1, Math.Min(h, 65536 / Math.Max(1, rowBytes)));
        int strips = (h + rowsPerStrip - 1) / rowsPerStrip;
        int pageIndex = 0;

        foreach (ImageFrame<TPixel> frame in image.Frames)
        {
            uint[] offsets = new uint[strips];
            uint[] counts = new uint[strips];
            var vectors = new Vector4[w];
            for (int s = 0; s < strips; s++)
            {
                int y0 = s * rowsPerStrip;
                int rows = Math.Min(rowsPerStrip, h - y0);
                byte[] raw = new byte[rowBytes * rows];
                for (int r = 0; r < rows; r++)
                {
                    PixelOperations.ToVector4<TPixel>(frame.PixelBuffer.DangerousGetRowSpan(y0 + r), vectors);
                    Span<byte> dst = raw.AsSpan(r * rowBytes, rowBytes);
                    FillRow(vectors, dst, spp, bps, gray, alpha);
                    if (usePredictor)
                    {
                        ApplyPredictor(dst, w, spp, bps);
                    }
                }

                byte[] encoded = compression switch
                {
                    TiffCompression.Lzw => TiffCompressors.LzwEncode(raw),
                    TiffCompression.PackBits => TiffCompressors.PackBitsEncode(raw),
                    TiffCompression.Deflate => Deflate(raw),
                    _ => raw,
                };

                offsets[s] = (uint)ms.Position;
                counts[s] = (uint)encoded.Length;
                ms.Write(encoded);
                if ((ms.Position & 1) != 0)
                {
                    ms.WriteByte(0); // word align
                }
            }

            // Build the IFD.
            var entries = new List<(ushort Tag, ushort Type, uint Count, byte[] Value)>
            {
                (TiffTags.NewSubfileType, 4, 1, U32s(image.Frames.Count > 1 ? 2u : 0u)),
                (TiffTags.ImageWidth, 4, 1, U32s((uint)w)),
                (TiffTags.ImageLength, 4, 1, U32s((uint)h)),
                (TiffTags.BitsPerSample, 3, (uint)spp, U16s(Enumerable.Repeat((ushort)bps, spp).ToArray())),
                (TiffTags.Compression, 3, 1, U16s((ushort)compression)),
                (TiffTags.Photometric, 3, 1, U16s((ushort)(gray ? TiffPhotometricInterpretation.BlackIsZero : TiffPhotometricInterpretation.Rgb))),
                (TiffTags.StripOffsets, 4, (uint)strips, U32s(offsets)),
                (TiffTags.SamplesPerPixel, 3, 1, U16s((ushort)spp)),
                (TiffTags.RowsPerStrip, 4, 1, U32s((uint)rowsPerStrip)),
                (TiffTags.StripByteCounts, 4, (uint)strips, U32s(counts)),
            };

            (double ppiX, double ppiY) = image.Metadata.GetResolutionInPpi();
            entries.Add((TiffTags.XResolution, 5, 1, Rational(ppiX)));
            entries.Add((TiffTags.YResolution, 5, 1, Rational(ppiY)));
            entries.Add((TiffTags.PlanarConfiguration, 3, 1, U16s(1)));
            entries.Add((TiffTags.ResolutionUnit, 3, 1, U16s(2)));
            byte[] software = "ImageSharpClone\0"u8.ToArray();
            entries.Add((TiffTags.Software, 2, (uint)software.Length, software));
            if (usePredictor)
            {
                entries.Add((TiffTags.Predictor, 3, 1, U16s(2)));
            }

            if (alpha)
            {
                entries.Add((TiffTags.ExtraSamples, 3, 1, U16s(2))); // unassociated alpha
            }

            if (image.Frames.Count > 1)
            {
                entries.Add((297 /* PageNumber */, 3, 2, U16s((ushort)pageIndex, (ushort)image.Frames.Count)));
            }

            entries.Sort((a, b) => a.Tag.CompareTo(b.Tag));

            // Patch previous pointer to this IFD.
            long ifdOffset = ms.Position;
            PatchU32(ms, pointerToPatch, (uint)ifdOffset);

            long extraOffset = ifdOffset + 2 + (entries.Count * 12) + 4;
            using var extra = new MemoryStream();
            ms.WriteUInt16LittleEndian((ushort)entries.Count);
            foreach ((ushort tag, ushort type, uint count, byte[] value) in entries)
            {
                ms.WriteUInt16LittleEndian(tag);
                ms.WriteUInt16LittleEndian(type);
                ms.WriteUInt32LittleEndian(count);
                if (value.Length <= 4)
                {
                    byte[] inline = new byte[4];
                    value.CopyTo(inline, 0);
                    ms.Write(inline);
                }
                else
                {
                    ms.WriteUInt32LittleEndian((uint)(extraOffset + extra.Position));
                    extra.Write(value);
                    if ((extra.Position & 1) != 0)
                    {
                        extra.WriteByte(0);
                    }
                }
            }

            pointerToPatch = ms.Position;
            ms.WriteUInt32LittleEndian(0); // next IFD
            extra.Position = 0;
            extra.CopyTo(ms);
            pageIndex++;
        }

        ms.Position = 0;
        ms.CopyTo(stream);
    }

    private static TiffBitsPerPixel DefaultLayout<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (typeof(TPixel) == typeof(L8))
        {
            return TiffBitsPerPixel.Bit8;
        }

        if (typeof(TPixel) == typeof(L16))
        {
            return TiffBitsPerPixel.Bit16;
        }

        if (typeof(TPixel) == typeof(Rgb48))
        {
            return TiffBitsPerPixel.Bit48;
        }

        if (typeof(TPixel) == typeof(Rgba64) || typeof(TPixel) == typeof(RgbaVector))
        {
            return TiffBitsPerPixel.Bit64;
        }

        return TPixel.HasAlpha ? TiffBitsPerPixel.Bit32 : TiffBitsPerPixel.Bit24;
    }

    private static void FillRow(ReadOnlySpan<Vector4> src, Span<byte> dst, int spp, int bps, bool gray, bool alpha)
    {
        int o = 0;
        foreach (Vector4 v in src)
        {
            if (gray)
            {
                Put(dst, ref o, PixelPack.Luminance(v.X, v.Y, v.Z), bps);
                continue;
            }

            Put(dst, ref o, v.X, bps);
            Put(dst, ref o, v.Y, bps);
            Put(dst, ref o, v.Z, bps);
            if (alpha)
            {
                Put(dst, ref o, v.W, bps);
            }
        }
    }

    private static void Put(Span<byte> dst, ref int o, float v, int bps)
    {
        if (bps == 8)
        {
            dst[o++] = PixelPack.ToByte(v);
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(dst[o..], PixelPack.ToUShort(v));
            o += 2;
        }
    }

    private static void ApplyPredictor(Span<byte> row, int w, int spp, int bps)
    {
        if (bps == 8)
        {
            for (int i = (w * spp) - 1; i >= spp; i--)
            {
                row[i] -= row[i - spp];
            }
        }
        else
        {
            for (int i = (w * spp) - 1; i >= spp; i--)
            {
                ushort cur = BinaryPrimitives.ReadUInt16LittleEndian(row[(i * 2)..]);
                ushort prev = BinaryPrimitives.ReadUInt16LittleEndian(row[((i - spp) * 2)..]);
                BinaryPrimitives.WriteUInt16LittleEndian(row[(i * 2)..], (ushort)(cur - prev));
            }
        }
    }

    private static byte[] Deflate(byte[] raw)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            z.Write(raw);
        }

        return ms.ToArray();
    }

    private static void PatchU32(MemoryStream ms, long position, uint value)
    {
        long pos = ms.Position;
        ms.Position = position;
        ms.WriteUInt32LittleEndian(value);
        ms.Position = pos;
    }

    private static byte[] U16s(params ushort[] values)
    {
        byte[] b = new byte[values.Length * 2];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(i * 2), values[i]);
        }

        return b;
    }

    private static byte[] U32s(params uint[] values)
    {
        byte[] b = new byte[values.Length * 4];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(i * 4), values[i]);
        }

        return b;
    }

    private static byte[] Rational(double v)
    {
        uint den = 100;
        uint num = (uint)Math.Clamp(Math.Round(v * den), 1, uint.MaxValue);
        return U32s(num, den);
    }
}
