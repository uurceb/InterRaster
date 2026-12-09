using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone.Formats.Tiff;

/// <summary>
/// Decodes TIFF: strips and tiles, chunky and planar, 1-16 bit integer and 32 bit float samples,
/// bilevel / grayscale / palette / RGB(A) / CMYK, uncompressed, PackBits, LZW and Deflate, horizontal
/// predictor. Every page (IFD) becomes a frame when the pages share the same size.
/// </summary>
public sealed class TiffDecoder : IImageDecoder
{
    public ImageInfo Identify(DecoderOptions options, Stream stream)
    {
        var reader = new TiffReader(StreamHelpers.ReadAll(stream));
        List<TiffReader.Ifd> ifds = reader.ReadIfds(options.MaxFrames);
        var meta = new ImageMetadata();
        TiffReader.Ifd first = ifds[0];
        reader.ApplyMetadata(first, meta);
        return new ImageInfo(first.Width, first.Height, first.BitsPerSample.Sum(b => (int)b), ifds.Count, meta);
    }

    public Image<TPixel> Decode<TPixel>(DecoderOptions options, Stream stream)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        var reader = new TiffReader(StreamHelpers.ReadAll(stream));
        List<TiffReader.Ifd> ifds = reader.ReadIfds(options.MaxFrames);
        TiffReader.Ifd first = ifds[0];
        var meta = new ImageMetadata();
        reader.ApplyMetadata(first, meta);

        var frames = new List<ImageFrame<TPixel>>();
        foreach (TiffReader.Ifd ifd in ifds)
        {
            // Skip reduced-resolution thumbnails and pages with a different size.
            if (frames.Count > 0 && (ifd.Width != first.Width || ifd.Height != first.Height || (ifd.SubfileType & 1) != 0))
            {
                continue;
            }

            var frame = new ImageFrame<TPixel>(ifd.Width, ifd.Height);
            reader.DecodeFrame(ifd, frame);
            frames.Add(frame);
        }

        return new Image<TPixel>(options.Configuration, meta, frames);
    }
}

internal sealed class TiffReader
{
    private static readonly int[] TypeSizes = { 0, 1, 1, 2, 4, 8, 1, 1, 2, 4, 8, 4, 8 };
    private readonly byte[] data;
    private readonly bool littleEndian;

    public TiffReader(byte[] data)
    {
        this.data = data;
        if (data.Length < 8)
        {
            throw new InvalidImageContentException("Not a TIFF file.");
        }

        littleEndian = data[0] == 'I';
        if (U16(2) != 42)
        {
            throw new NotSupportedImageFormatException("Only classic TIFF (not BigTIFF) is supported.");
        }
    }

    internal sealed class Ifd
    {
        public int Width;
        public int Height;
        public ushort[] BitsPerSample = { 1 };
        public int SamplesPerPixel = 1;
        public TiffCompression Compression = TiffCompression.None;
        public ushort CompressionRaw = 1;
        public TiffPhotometricInterpretation Photometric = TiffPhotometricInterpretation.BlackIsZero;
        public uint[] Offsets = Array.Empty<uint>();
        public uint[] ByteCounts = Array.Empty<uint>();
        public int RowsPerStrip = int.MaxValue;
        public int TileWidth;
        public int TileHeight;
        public int Planar = 1;
        public int Predictor = 1;
        public ushort[]? ColorMap;
        public int[] ExtraSamples = Array.Empty<int>();
        public int SampleFormat = 1;
        public int Orientation;
        public int SubfileType;
        public double XResolution;
        public double YResolution;
        public int ResolutionUnit = 2;

        public bool Tiled => TileWidth > 0 && TileHeight > 0;

        public int Bps => BitsPerSample[0];
    }

    public List<Ifd> ReadIfds(int maxFrames)
    {
        var result = new List<Ifd>();
        var seen = new HashSet<uint>();
        uint offset = U32(4);
        while (offset != 0 && offset + 2 <= data.Length && result.Count < maxFrames && seen.Add(offset))
        {
            result.Add(ReadIfd((int)offset, out offset));
        }

        if (result.Count == 0)
        {
            throw new InvalidImageContentException("TIFF has no image directory.");
        }

        return result;
    }

    public void ApplyMetadata(Ifd ifd, ImageMetadata meta)
    {
        if (ifd.XResolution > 0 && ifd.YResolution > 0)
        {
            meta.HorizontalResolution = ifd.XResolution;
            meta.VerticalResolution = ifd.YResolution;
            meta.ResolutionUnits = ifd.ResolutionUnit switch
            {
                3 => PixelResolutionUnit.PixelsPerCentimeter,
                1 => PixelResolutionUnit.AspectRatio,
                _ => PixelResolutionUnit.PixelsPerInch,
            };
        }

        if (ifd.Orientation is >= 1 and <= 8)
        {
            meta.Orientation = (ExifOrientationMode)ifd.Orientation;
        }

        TiffMetadata tm = meta.GetTiffMetadata();
        tm.ByteOrder = littleEndian ? TiffByteOrder.LittleEndian : TiffByteOrder.BigEndian;
        tm.Compression = Enum.IsDefined(ifd.Compression) ? ifd.Compression : null;
        tm.PhotometricInterpretation = ifd.Photometric;
        int bits = ifd.BitsPerSample.Take(ifd.SamplesPerPixel).Sum(b => b);
        tm.BitsPerPixel = bits switch
        {
            8 => TiffBitsPerPixel.Bit8,
            16 when ifd.SamplesPerPixel == 1 => TiffBitsPerPixel.Bit16,
            24 => TiffBitsPerPixel.Bit24,
            32 when ifd.SamplesPerPixel == 4 => TiffBitsPerPixel.Bit32,
            48 => TiffBitsPerPixel.Bit48,
            64 when ifd.SamplesPerPixel == 4 => TiffBitsPerPixel.Bit64,
            _ => null,
        };
    }

    public void DecodeFrame<TPixel>(Ifd ifd, ImageFrame<TPixel> frame)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int w = ifd.Width;
        int h = ifd.Height;
        int spp = ifd.SamplesPerPixel;
        int bps = ifd.Bps;
        if (ifd.Photometric == TiffPhotometricInterpretation.YCbCr)
        {
            throw new NotSupportedImageFormatException("TIFF YCbCr (often JPEG compressed) is not supported.");
        }

        if (bps is not (1 or 2 or 4 or 8 or 16 or 32))
        {
            throw new NotSupportedImageFormatException($"TIFF bits per sample {bps} is not supported.");
        }

        bool planar = ifd.Planar == 2 && spp > 1;
        int planeCount = planar ? spp : 1;
        int samplesPerChunk = planar ? 1 : spp;
        int rowBytes = (int)(((long)w * samplesPerChunk * bps) + 7) / 8;
        byte[][] planes = new byte[planeCount][];
        for (int p = 0; p < planeCount; p++)
        {
            planes[p] = new byte[(long)rowBytes * h > int.MaxValue ? throw new InvalidImageContentException("TIFF too large.") : rowBytes * h];
        }

        if (ifd.Tiled)
        {
            ReadTiles(ifd, planes, rowBytes, samplesPerChunk);
        }
        else
        {
            ReadStrips(ifd, planes, rowBytes, samplesPerChunk);
        }

        ConvertToPixels(ifd, planes, rowBytes, planar, frame);
    }

    private void ReadStrips(Ifd ifd, byte[][] planes, int rowBytes, int samplesPerChunk)
    {
        int h = ifd.Height;
        int rps = Math.Min(ifd.RowsPerStrip, h);
        int stripsPerPlane = (h + rps - 1) / rps;
        for (int s = 0; s < ifd.Offsets.Length; s++)
        {
            int plane = s / stripsPerPlane;
            if (plane >= planes.Length)
            {
                break;
            }

            int y0 = (s % stripsPerPlane) * rps;
            int rows = Math.Min(rps, h - y0);
            byte[] chunk = Decompress(ifd, s, rowBytes * rows);
            ApplyPredictor(ifd, chunk, rowBytes, rows, ifd.Width, samplesPerChunk);
            int copy = Math.Min(chunk.Length, rowBytes * rows);
            Array.Copy(chunk, 0, planes[plane], y0 * rowBytes, copy);
        }
    }

    private void ReadTiles(Ifd ifd, byte[][] planes, int rowBytes, int samplesPerChunk)
    {
        int tw = ifd.TileWidth;
        int th = ifd.TileHeight;
        int across = (ifd.Width + tw - 1) / tw;
        int down = (ifd.Height + th - 1) / th;
        int tilesPerPlane = across * down;
        int tileRowBytes = ((tw * samplesPerChunk * ifd.Bps) + 7) / 8;
        for (int t = 0; t < ifd.Offsets.Length; t++)
        {
            int plane = t / tilesPerPlane;
            if (plane >= planes.Length)
            {
                break;
            }

            int ti = t % tilesPerPlane;
            int tx = ti % across;
            int ty = ti / across;
            byte[] tile = Decompress(ifd, t, tileRowBytes * th);
            ApplyPredictor(ifd, tile, tileRowBytes, th, tw, samplesPerChunk);
            int destXByte = (int)((long)tx * tw * samplesPerChunk * ifd.Bps / 8);
            int copyBytes = Math.Min(tileRowBytes, rowBytes - destXByte);
            for (int r = 0; r < th; r++)
            {
                int y = (ty * th) + r;
                if (y >= ifd.Height || ((r + 1) * tileRowBytes) > tile.Length)
                {
                    break;
                }

                Array.Copy(tile, r * tileRowBytes, planes[plane], (y * rowBytes) + destXByte, copyBytes);
            }
        }
    }

    private byte[] Decompress(Ifd ifd, int index, int expected)
    {
        if (index >= ifd.ByteCounts.Length)
        {
            return new byte[expected];
        }

        long offset = ifd.Offsets[index];
        long count = ifd.ByteCounts[index];
        if (offset >= data.Length)
        {
            return new byte[expected];
        }

        count = Math.Min(count, data.Length - offset);
        ReadOnlySpan<byte> src = data.AsSpan((int)offset, (int)count);
        return ifd.CompressionRaw switch
        {
            1 => src.ToArray(),
            32773 => TiffCompressors.PackBitsDecode(src, expected),
            5 => TiffCompressors.LzwDecode(src, expected),
            8 or 32946 => Inflate(src, expected),
            _ => throw new NotSupportedImageFormatException($"TIFF compression {ifd.CompressionRaw} is not supported."),
        };
    }

    private static byte[] Inflate(ReadOnlySpan<byte> src, int expected)
    {
        byte[] result = new byte[expected];
        using var ms = new MemoryStream(src.ToArray());
        using var z = new ZLibStream(ms, CompressionMode.Decompress);
        int read = 0;
        try
        {
            while (read < expected)
            {
                int n = z.Read(result, read, expected - read);
                if (n == 0)
                {
                    break;
                }

                read += n;
            }
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidImageContentException("Corrupt TIFF deflate data.", ex);
        }

        return result;
    }

    private void ApplyPredictor(Ifd ifd, byte[] chunk, int rowBytes, int rows, int width, int samples)
    {
        if (ifd.Predictor != 2)
        {
            return;
        }

        int bps = ifd.Bps;
        for (int r = 0; r < rows; r++)
        {
            int start = r * rowBytes;
            if (start + rowBytes > chunk.Length)
            {
                break;
            }

            if (bps == 8)
            {
                for (int i = samples; i < width * samples; i++)
                {
                    chunk[start + i] += chunk[start + i - samples];
                }
            }
            else if (bps == 16)
            {
                Span<byte> row = chunk.AsSpan(start, rowBytes);
                for (int i = samples; i < width * samples; i++)
                {
                    ushort prev = ReadU16(row, (i - samples) * 2);
                    ushort cur = ReadU16(row, i * 2);
                    WriteU16(row, i * 2, (ushort)(prev + cur));
                }
            }
        }
    }

    private void ConvertToPixels<TPixel>(Ifd ifd, byte[][] planes, int rowBytes, bool planar, ImageFrame<TPixel> frame)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int w = ifd.Width;
        int spp = ifd.SamplesPerPixel;
        int bps = ifd.Bps;
        float max = bps == 32 ? 1f : (1 << bps) - 1;
        bool isFloat = ifd.SampleFormat == 3 && bps == 32;
        bool associatedAlpha = ifd.ExtraSamples.Length > 0 && ifd.ExtraSamples[0] == 1;
        int colorSamples = ifd.Photometric switch
        {
            TiffPhotometricInterpretation.Rgb => 3,
            TiffPhotometricInterpretation.Separated => 4,
            _ => 1,
        };
        bool hasAlpha = spp > colorSamples && (ifd.ExtraSamples.Length > 0 || ifd.Photometric == TiffPhotometricInterpretation.Rgb);

        Span<float> s = stackalloc float[Math.Max(spp, 4)];
        var row = new Vector4[w];
        for (int y = 0; y < ifd.Height; y++)
        {
            for (int x = 0; x < w; x++)
            {
                for (int c = 0; c < spp; c++)
                {
                    byte[] plane = planar ? planes[c] : planes[0];
                    int sampleIndex = planar ? x : (x * spp) + c;
                    s[c] = ReadSample(plane, y * rowBytes, sampleIndex, bps, isFloat);
                }

                Vector4 v;
                switch (ifd.Photometric)
                {
                    case TiffPhotometricInterpretation.WhiteIsZero:
                    {
                        float g = 1f - (s[0] / max);
                        v = new Vector4(g, g, g, 1);
                        break;
                    }

                    case TiffPhotometricInterpretation.PaletteColor:
                    {
                        int idx = (int)s[0];
                        ushort[]? map = ifd.ColorMap;
                        int n = 1 << bps;
                        v = map is not null && idx < n && (2 * n) + idx < map.Length
                            ? new Vector4((map[idx] >> 8) / 255f, (map[n + idx] >> 8) / 255f, (map[(2 * n) + idx] >> 8) / 255f, 1)
                            : new Vector4(0, 0, 0, 1);
                        break;
                    }

                    case TiffPhotometricInterpretation.Rgb:
                        v = spp >= 3 ? new Vector4(s[0] / max, s[1] / max, s[2] / max, 1) : new Vector4(s[0] / max, s[0] / max, s[0] / max, 1);
                        break;
                    case TiffPhotometricInterpretation.Separated:
                    {
                        float k = 1 - (s[3] / max);
                        v = new Vector4((1 - (s[0] / max)) * k, (1 - (s[1] / max)) * k, (1 - (s[2] / max)) * k, 1);
                        break;
                    }

                    default: // BlackIsZero / transparency mask
                    {
                        float g = s[0] / max;
                        v = new Vector4(g, g, g, 1);
                        break;
                    }
                }

                if (hasAlpha)
                {
                    float a = Math.Clamp(s[colorSamples] / max, 0, 1);
                    if (associatedAlpha && a > 0)
                    {
                        v = new Vector4(v.X / a, v.Y / a, v.Z / a, 1);
                    }

                    v.W = a;
                }

                row[x] = v;
            }

            PixelOperations.FromVector4<TPixel>(row, frame.PixelBuffer.DangerousGetRowSpan(y));
        }
    }

    private float ReadSample(byte[] plane, int rowStart, int index, int bps, bool isFloat)
    {
        switch (bps)
        {
            case 8:
                return plane[rowStart + index];
            case 16:
                return ReadU16(plane.AsSpan(rowStart), index * 2);
            case 32:
            {
                ReadOnlySpan<byte> p = plane.AsSpan(rowStart + (index * 4), 4);
                uint u = littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(p) : BinaryPrimitives.ReadUInt32BigEndian(p);
                return isFloat ? BitConverter.UInt32BitsToSingle(u) : u / (float)uint.MaxValue;
            }

            default:
            {
                int perByte = 8 / bps;
                int b = plane[rowStart + (index / perByte)];
                int shift = 8 - (((index % perByte) + 1) * bps);
                return (b >> shift) & ((1 << bps) - 1);
            }
        }
    }

    private Ifd ReadIfd(int offset, out uint next)
    {
        int count = U16(offset);
        var ifd = new Ifd();
        for (int i = 0; i < count; i++)
        {
            int e = offset + 2 + (i * 12);
            if (e + 12 > data.Length)
            {
                break;
            }

            ushort tag = U16(e);
            ushort type = U16(e + 2);
            uint n = U32(e + 4);
            if (type == 0 || type >= TypeSizes.Length || n > int.MaxValue / 8)
            {
                continue;
            }

            long size = (long)TypeSizes[type] * n;
            int valuePos = size <= 4 ? e + 8 : (int)U32(e + 8);
            if (valuePos < 0 || valuePos + size > data.Length)
            {
                continue;
            }

            switch (tag)
            {
                case TiffTags.NewSubfileType:
                    ifd.SubfileType = (int)ReadValues(type, n, valuePos)[0];
                    break;
                case TiffTags.ImageWidth:
                    ifd.Width = (int)ReadValues(type, n, valuePos)[0];
                    break;
                case TiffTags.ImageLength:
                    ifd.Height = (int)ReadValues(type, n, valuePos)[0];
                    break;
                case TiffTags.BitsPerSample:
                    ifd.BitsPerSample = ReadValues(type, n, valuePos).Select(v => (ushort)v).ToArray();
                    break;
                case TiffTags.Compression:
                    ifd.CompressionRaw = (ushort)ReadValues(type, n, valuePos)[0];
                    ifd.Compression = (TiffCompression)ifd.CompressionRaw;
                    break;
                case TiffTags.Photometric:
                    ifd.Photometric = (TiffPhotometricInterpretation)ReadValues(type, n, valuePos)[0];
                    break;
                case TiffTags.StripOffsets:
                case TiffTags.TileOffsets:
                    ifd.Offsets = ReadValues(type, n, valuePos);
                    break;
                case TiffTags.StripByteCounts:
                case TiffTags.TileByteCounts:
                    ifd.ByteCounts = ReadValues(type, n, valuePos);
                    break;
                case TiffTags.SamplesPerPixel:
                    ifd.SamplesPerPixel = (int)ReadValues(type, n, valuePos)[0];
                    break;
                case TiffTags.RowsPerStrip:
                    ifd.RowsPerStrip = (int)Math.Min(int.MaxValue, ReadValues(type, n, valuePos)[0]);
                    break;
                case TiffTags.TileWidth:
                    ifd.TileWidth = (int)ReadValues(type, n, valuePos)[0];
                    break;
                case TiffTags.TileLength:
                    ifd.TileHeight = (int)ReadValues(type, n, valuePos)[0];
                    break;
                case TiffTags.PlanarConfiguration:
                    ifd.Planar = (int)ReadValues(type, n, valuePos)[0];
                    break;
                case TiffTags.Predictor:
                    ifd.Predictor = (int)ReadValues(type, n, valuePos)[0];
                    break;
                case TiffTags.ColorMap:
                    ifd.ColorMap = ReadValues(type, n, valuePos).Select(v => (ushort)v).ToArray();
                    break;
                case TiffTags.ExtraSamples:
                    ifd.ExtraSamples = ReadValues(type, n, valuePos).Select(v => (int)v).ToArray();
                    break;
                case TiffTags.SampleFormat:
                    ifd.SampleFormat = (int)ReadValues(type, n, valuePos)[0];
                    break;
                case TiffTags.Orientation:
                    ifd.Orientation = (int)ReadValues(type, n, valuePos)[0];
                    break;
                case TiffTags.XResolution when type == 5:
                    ifd.XResolution = Rational(valuePos);
                    break;
                case TiffTags.YResolution when type == 5:
                    ifd.YResolution = Rational(valuePos);
                    break;
                case TiffTags.ResolutionUnit:
                    ifd.ResolutionUnit = (int)ReadValues(type, n, valuePos)[0];
                    break;
            }
        }

        int nextPos = offset + 2 + (count * 12);
        next = nextPos + 4 <= data.Length ? U32(nextPos) : 0;

        StreamHelpers.ValidateDimensions(ifd.Width, ifd.Height, "TIFF");
        if (ifd.BitsPerSample.Length < ifd.SamplesPerPixel)
        {
            ifd.BitsPerSample = Enumerable.Repeat(ifd.BitsPerSample[0], ifd.SamplesPerPixel).ToArray();
        }

        if (ifd.Offsets.Length == 0)
        {
            throw new InvalidImageContentException("TIFF directory has no strip or tile offsets.");
        }

        if (ifd.ByteCounts.Length == 0 && ifd.CompressionRaw == 1)
        {
            // Some writers omit byte counts for uncompressed data.
            int rowBytes = ((ifd.Width * ifd.SamplesPerPixel * ifd.Bps) + 7) / 8;
            ifd.ByteCounts = ifd.Offsets.Select(_ => (uint)(rowBytes * Math.Min(ifd.RowsPerStrip, ifd.Height))).ToArray();
        }

        return ifd;
    }

    private uint[] ReadValues(ushort type, uint count, int pos)
    {
        uint[] result = new uint[Math.Max(1, count)];
        for (int i = 0; i < count; i++)
        {
            result[i] = type switch
            {
                1 or 6 or 7 => data[pos + i],
                3 or 8 => U16(pos + (i * 2)),
                4 or 9 => U32(pos + (i * 4)),
                5 or 10 => U32(pos + (i * 8)),
                _ => 0,
            };
        }

        return result;
    }

    private double Rational(int pos)
    {
        uint num = U32(pos);
        uint den = U32(pos + 4);
        return den == 0 ? 0 : (double)num / den;
    }

    private ushort U16(int pos) => littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos)) : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos));

    private uint U32(int pos) => littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos)) : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos));

    private ushort ReadU16(ReadOnlySpan<byte> s, int pos) => littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(s[pos..]) : BinaryPrimitives.ReadUInt16BigEndian(s[pos..]);

    private void WriteU16(Span<byte> s, int pos, ushort v)
    {
        if (littleEndian)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(s[pos..], v);
        }
        else
        {
            BinaryPrimitives.WriteUInt16BigEndian(s[pos..], v);
        }
    }
}

/// <summary>TIFF PackBits and LZW codecs.</summary>
internal static class TiffCompressors
{
    public static byte[] PackBitsDecode(ReadOnlySpan<byte> src, int expected)
    {
        byte[] dst = new byte[expected];
        int i = 0, o = 0;
        while (i < src.Length && o < expected)
        {
            int n = (sbyte)src[i++];
            if (n >= 0)
            {
                int len = Math.Min(n + 1, Math.Min(expected - o, src.Length - i));
                src.Slice(i, len).CopyTo(dst.AsSpan(o));
                i += n + 1;
                o += len;
            }
            else if (n != -128)
            {
                if (i >= src.Length)
                {
                    break;
                }

                byte b = src[i++];
                int len = Math.Min(1 - n, expected - o);
                dst.AsSpan(o, len).Fill(b);
                o += len;
            }
        }

        return dst;
    }

    public static byte[] PackBitsEncode(ReadOnlySpan<byte> src)
    {
        using var ms = new MemoryStream();
        int i = 0;
        while (i < src.Length)
        {
            int run = 1;
            while (i + run < src.Length && run < 128 && src[i + run] == src[i])
            {
                run++;
            }

            if (run >= 2)
            {
                ms.WriteByte((byte)(sbyte)(1 - run));
                ms.WriteByte(src[i]);
                i += run;
                continue;
            }

            int start = i;
            int lit = 0;
            while (i < src.Length && lit < 128 && !(i + 1 < src.Length && src[i + 1] == src[i]))
            {
                i++;
                lit++;
            }

            if (lit == 0)
            {
                // A two byte run starts here; handled next iteration.
                continue;
            }

            ms.WriteByte((byte)(lit - 1));
            ms.Write(src.Slice(start, lit));
        }

        return ms.ToArray();
    }

    private const int Clear = 256;
    private const int Eoi = 257;

    public static byte[] LzwDecode(ReadOnlySpan<byte> src, int expected)
    {
        byte[] dst = new byte[expected];
        short[] prefix = new short[4096];
        byte[] suffix = new byte[4096];
        short[] length = new short[4096];
        for (int i = 0; i < 256; i++)
        {
            suffix[i] = (byte)i;
            length[i] = 1;
            prefix[i] = -1;
        }

        int codeLen = 9;
        int next = 258;
        int old = -1;
        int o = 0;
        long bitPos = 0;
        long totalBits = (long)src.Length * 8;

        while (o < expected && bitPos + codeLen <= totalBits)
        {
            int code = 0;
            for (int b = 0; b < codeLen; b++, bitPos++)
            {
                code = (code << 1) | ((src[(int)(bitPos >> 3)] >> (7 - (int)(bitPos & 7))) & 1);
            }

            if (code == Eoi)
            {
                break;
            }

            if (code == Clear)
            {
                codeLen = 9;
                next = 258;
                old = -1;
                continue;
            }

            if (old == -1)
            {
                if (code > 255)
                {
                    break; // corrupt
                }

                dst[o++] = (byte)code;
                old = code;
                continue;
            }

            int firstByte;
            if (code < next)
            {
                o = WriteString(code, prefix, suffix, length, dst, o);
                firstByte = FirstByte(code, prefix, suffix);
            }
            else if (code == next)
            {
                firstByte = FirstByte(old, prefix, suffix);
                o = WriteString(old, prefix, suffix, length, dst, o);
                if (o < expected)
                {
                    dst[o++] = (byte)firstByte;
                }
            }
            else
            {
                break; // corrupt
            }

            if (next < 4096)
            {
                prefix[next] = (short)old;
                suffix[next] = (byte)firstByte;
                length[next] = (short)(length[old] + 1);
                next++;
            }

            // TIFF uses "early change": widen one code earlier than GIF.
            if (next >= (1 << codeLen) - 1 && codeLen < 12)
            {
                codeLen++;
            }

            old = code;
        }

        return dst;
    }

    private static int FirstByte(int code, short[] prefix, byte[] suffix)
    {
        while (prefix[code] >= 0)
        {
            code = prefix[code];
        }

        return suffix[code];
    }

    private static int WriteString(int code, short[] prefix, byte[] suffix, short[] length, byte[] dst, int o)
    {
        int len = length[code];
        int end = o + len;
        int p = end - 1;
        while (code >= 0)
        {
            if (p < dst.Length)
            {
                dst[p] = suffix[code];
            }

            p--;
            code = prefix[code];
        }

        return Math.Min(end, dst.Length);
    }

    public static byte[] LzwEncode(ReadOnlySpan<byte> src)
    {
        using var ms = new MemoryStream();
        int codeLen = 9;
        int next = 258;
        var dict = new Dictionary<int, int>(4096);
        uint buffer = 0;
        int bits = 0;

        void Emit(int code)
        {
            buffer = (buffer << codeLen) | (uint)code;
            bits += codeLen;
            while (bits >= 8)
            {
                ms.WriteByte((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }

            buffer &= (1u << bits) - 1;
        }

        Emit(Clear);
        if (src.Length > 0)
        {
            int prefix = src[0];
            for (int i = 1; i < src.Length; i++)
            {
                int k = src[i];
                int key = (prefix << 8) | k;
                if (dict.TryGetValue(key, out int existing))
                {
                    prefix = existing;
                    continue;
                }

                Emit(prefix);
                dict[key] = next++;
                if (next == 4094)
                {
                    Emit(Clear);
                    dict.Clear();
                    next = 258;
                    codeLen = 9;
                }
                else if (next > (1 << codeLen) - 1 && codeLen < 12)
                {
                    codeLen++;
                }

                prefix = k;
            }

            Emit(prefix);
            next++;
            if (next > (1 << codeLen) - 1 && codeLen < 12)
            {
                codeLen++;
            }
        }

        Emit(Eoi);
        if (bits > 0)
        {
            ms.WriteByte((byte)(buffer << (8 - bits)));
        }

        return ms.ToArray();
    }
}
