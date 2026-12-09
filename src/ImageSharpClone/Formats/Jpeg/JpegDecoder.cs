using System.Buffers.Binary;
using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone.Formats.Jpeg;

/// <summary>
/// Decodes baseline, extended and progressive Huffman JPEGs with 1, 3 (YCbCr / RGB) or 4 (CMYK / YCCK)
/// components, any chroma subsampling, restart markers and EXIF orientation.
/// </summary>
public sealed class JpegDecoder : IImageDecoder
{
    public Image<TPixel> Decode<TPixel>(DecoderOptions options, Stream stream)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        var core = new JpegDecoderCore(StreamHelpers.ReadAll(stream), options);
        core.Parse(metadataOnly: false);
        return core.CreateImage<TPixel>();
    }

    public ImageInfo Identify(DecoderOptions options, Stream stream)
    {
        var core = new JpegDecoderCore(StreamHelpers.ReadAll(stream), options);
        core.Parse(metadataOnly: true);
        return new ImageInfo(core.Width, core.Height, core.ComponentCount * 8, 1, core.Metadata);
    }
}

internal sealed class JpegDecoderCore
{
    private readonly byte[] data;
    private readonly DecoderOptions options;
    private readonly ushort[]?[] quantTables = new ushort[4][];
    private readonly HuffmanTable?[] dcTables = new HuffmanTable[4];
    private readonly HuffmanTable?[] acTables = new HuffmanTable[4];
    private Component[] components = Array.Empty<Component>();
    private bool progressive;
    private int restartInterval;
    private bool hasAdobe;
    private int adobeTransform = -1;
    private bool hasJfif;
    private int maxH = 1;
    private int maxV = 1;
    private int mcusPerLine;
    private int mcusPerColumn;
    private bool frameSeen;

    // bit reader state
    private int pos;
    private int bitBuffer;
    private int bitCount;
    private int eobrun;

    public JpegDecoderCore(byte[] data, DecoderOptions options)
    {
        this.data = data;
        this.options = options;
    }

    public int Width { get; private set; }

    public int Height { get; private set; }

    public int ComponentCount => components.Length;

    public ImageMetadata Metadata { get; } = new();

    public void Parse(bool metadataOnly)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
        {
            throw new InvalidImageContentException("Not a JPEG file (missing SOI).");
        }

        pos = 2;
        while (pos < data.Length)
        {
            // Find the next marker, skipping fill bytes.
            if (data[pos] != 0xFF)
            {
                pos++;
                continue;
            }

            while (pos < data.Length && data[pos] == 0xFF)
            {
                pos++;
            }

            if (pos >= data.Length)
            {
                break;
            }

            byte marker = data[pos++];
            if (marker == 0xD9)
            {
                break; // EOI
            }

            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                continue; // standalone markers
            }

            if (pos + 2 > data.Length)
            {
                break;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos));
            if (length < 2 || pos + length > data.Length)
            {
                if (frameSeen && marker != 0xDA)
                {
                    break; // truncated tail
                }

                throw new InvalidImageContentException("JPEG segment exceeds file length.");
            }

            int segStart = pos + 2;
            int segLen = length - 2;
            ReadOnlySpan<byte> seg = data.AsSpan(segStart, segLen);
            pos += length;

            switch (marker)
            {
                case 0xC0:
                case 0xC1:
                case 0xC2:
                    ReadFrame(seg, marker == 0xC2);
                    if (metadataOnly)
                    {
                        return;
                    }

                    break;
                case 0xC3:
                case >= 0xC5 and <= 0xC7:
                case >= 0xC9 and <= 0xCB:
                case >= 0xCD and <= 0xCF:
                    throw new NotSupportedImageFormatException($"JPEG process SOF{marker - 0xC0} (lossless/arithmetic/hierarchical) is not supported.");
                case 0xC4:
                    ReadHuffmanTables(seg);
                    break;
                case 0xDB:
                    ReadQuantTables(seg);
                    break;
                case 0xDD:
                    restartInterval = BinaryPrimitives.ReadUInt16BigEndian(seg);
                    break;
                case 0xDA:
                    if (!frameSeen)
                    {
                        throw new InvalidImageContentException("JPEG scan before frame header.");
                    }

                    pos = DecodeScan(seg, pos);
                    break;
                case 0xE0:
                    ReadApp0(seg);
                    break;
                case 0xE1:
                    ReadExif(seg);
                    break;
                case 0xEE:
                    if (seg.Length >= 12 && seg[..5].SequenceEqual("Adobe"u8))
                    {
                        hasAdobe = true;
                        adobeTransform = seg[11];
                    }

                    break;
                case 0xFE:
                    if (!options.SkipMetadata)
                    {
                        Metadata.Text["Comment"] = System.Text.Encoding.Latin1.GetString(seg);
                    }

                    break;
            }
        }

        if (!frameSeen)
        {
            throw new InvalidImageContentException("JPEG has no frame header.");
        }
    }

    public Image<TPixel> CreateImage<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Dequantize + IDCT every block into a sample plane per component.
        foreach (Component c in components)
        {
            ushort[] q = quantTables[c.QuantTableId] ?? throw new InvalidImageContentException("Missing JPEG quantization table.");
            int planeWidth = c.BlocksPerLineForMcu * 8;
            c.Plane = new byte[planeWidth * c.BlocksPerColumnForMcu * 8];
            Parallel.For(0, c.BlocksPerColumnForMcu, options.Configuration.GetParallelOptions(), by =>
            {
                Span<float> block = stackalloc float[64];
                for (int bx = 0; bx < c.BlocksPerLineForMcu; bx++)
                {
                    int offset = ((by * c.BlocksPerLineForMcu) + bx) * 64;
                    for (int i = 0; i < 64; i++)
                    {
                        block[i] = c.Coefficients[offset + i] * q[i];
                    }

                    Dct.Inverse(block);
                    for (int y = 0; y < 8; y++)
                    {
                        int rowStart = (((by * 8) + y) * planeWidth) + (bx * 8);
                        for (int x = 0; x < 8; x++)
                        {
                            float v = block[(y * 8) + x] + 128f;
                            c.Plane[rowStart + x] = v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)(v + 0.5f);
                        }
                    }
                }
            });
        }

        var image = new Image<TPixel>(options.Configuration, Width, Height);
        CopyMetadata(image.Metadata);
        PrepareUpsampling();
        ColorSpace space = DetermineColorSpace();

        Parallel.For(0, Height, options.Configuration.GetParallelOptions(), y =>
        {
            var row = new Rgba32[Width];
            int n = components.Length;
            var sy = new RowSample[n];
            for (int i = 0; i < n; i++)
            {
                sy[i] = RowSample.Create(y, components[i].V, maxV, components[i].ValidHeight);
            }

            for (int x = 0; x < Width; x++)
            {
                byte c0 = Sample(0, x, sy[0]);
                switch (space)
                {
                    case ColorSpace.Gray:
                        row[x] = new Rgba32(c0, c0, c0, 255);
                        break;
                    case ColorSpace.Rgb:
                        row[x] = new Rgba32(c0, Sample(1, x, sy[1]), Sample(2, x, sy[2]), 255);
                        break;
                    case ColorSpace.YCbCr:
                        row[x] = YccToRgb(c0, Sample(1, x, sy[1]), Sample(2, x, sy[2]));
                        break;
                    case ColorSpace.Cmyk:
                    case ColorSpace.Ycck:
                    {
                        byte c1 = Sample(1, x, sy[1]);
                        byte c2 = Sample(2, x, sy[2]);
                        byte k = Sample(3, x, sy[3]);
                        if (space == ColorSpace.Ycck)
                        {
                            Rgba32 rgb = YccToRgb(c0, c1, c2);
                            (c0, c1, c2) = ((byte)(255 - rgb.R), (byte)(255 - rgb.G), (byte)(255 - rgb.B));
                        }

                        // Adobe stores CMYK inverted (0 = full ink).
                        bool inverted = hasAdobe;
                        int cc = inverted ? c0 : 255 - c0;
                        int mm = inverted ? c1 : 255 - c1;
                        int yy = inverted ? c2 : 255 - c2;
                        int kk = inverted ? k : 255 - k;
                        row[x] = new Rgba32((byte)(cc * kk / 255), (byte)(mm * kk / 255), (byte)(yy * kk / 255), 255);
                        break;
                    }
                }
            }

            PixelOperations.FromRgba32<TPixel>(row, image.DangerousGetPixelRowSpan(y));
        });

        return image;
    }

    /// <summary>
    /// Samples a component at output pixel (x, row). Subsampled chroma is reconstructed with centered bilinear
    /// interpolation, equivalent to libjpeg's "fancy upsampling" triangle filter.
    /// </summary>
    private byte Sample(int ci, int x, RowSample row)
    {
        Component c = components[ci];
        int stride = c.BlocksPerLineForMcu * 8;
        byte[] plane = c.Plane!;
        if (c.H == maxH && c.V == maxV)
        {
            return plane[(row.Y0 * stride) + x];
        }

        int x0 = c.X0[x], x1 = c.X1[x];
        float fx = c.Fx[x];
        float top = plane[(row.Y0 * stride) + x0] + ((plane[(row.Y0 * stride) + x1] - plane[(row.Y0 * stride) + x0]) * fx);
        float bottom = plane[(row.Y1 * stride) + x0] + ((plane[(row.Y1 * stride) + x1] - plane[(row.Y1 * stride) + x0]) * fx);
        return (byte)(top + ((bottom - top) * row.Fy) + 0.5f);
    }

    private readonly record struct RowSample(int Y0, int Y1, float Fy)
    {
        public static RowSample Create(int y, int v, int maxV, int validHeight)
        {
            if (v == maxV)
            {
                return new RowSample(y, y, 0);
            }

            float pos = ((y + 0.5f) * v / maxV) - 0.5f;
            int y0 = (int)MathF.Floor(pos);
            float f = pos - y0;
            int a = Math.Clamp(y0, 0, validHeight - 1);
            int b = Math.Clamp(y0 + 1, 0, validHeight - 1);
            return new RowSample(a, b, f);
        }
    }

    private void PrepareUpsampling()
    {
        foreach (Component c in components)
        {
            c.ValidWidth = (int)Math.Ceiling(Width * c.H / (double)maxH);
            c.ValidHeight = (int)Math.Ceiling(Height * c.V / (double)maxV);
            c.X0 = new int[Width];
            c.X1 = new int[Width];
            c.Fx = new float[Width];
            for (int x = 0; x < Width; x++)
            {
                if (c.H == maxH)
                {
                    c.X0[x] = c.X1[x] = x;
                    continue;
                }

                float pos = ((x + 0.5f) * c.H / maxH) - 0.5f;
                int x0 = (int)MathF.Floor(pos);
                c.Fx[x] = pos - x0;
                c.X0[x] = Math.Clamp(x0, 0, c.ValidWidth - 1);
                c.X1[x] = Math.Clamp(x0 + 1, 0, c.ValidWidth - 1);
            }
        }
    }

    private static Rgba32 YccToRgb(byte yb, byte cbb, byte crb)
    {
        float y = yb;
        float cb = cbb - 128f;
        float cr = crb - 128f;
        return new Rgba32(
            Clamp(y + (1.402f * cr)),
            Clamp(y - (0.344136f * cb) - (0.714136f * cr)),
            Clamp(y + (1.772f * cb)),
            255);
    }

    private static byte Clamp(float v) => v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)(v + 0.5f);

    private enum ColorSpace
    {
        Gray,
        YCbCr,
        Rgb,
        Cmyk,
        Ycck,
    }

    private ColorSpace DetermineColorSpace()
    {
        switch (components.Length)
        {
            case 1:
                return ColorSpace.Gray;
            case 3:
                if (hasAdobe && adobeTransform == 0)
                {
                    return ColorSpace.Rgb;
                }

                if (!hasJfif && components[0].Id == 'R' && components[1].Id == 'G' && components[2].Id == 'B')
                {
                    return ColorSpace.Rgb;
                }

                return ColorSpace.YCbCr;
            case 4:
                return hasAdobe && adobeTransform == 2 ? ColorSpace.Ycck : ColorSpace.Cmyk;
            default:
                throw new NotSupportedImageFormatException($"JPEG with {components.Length} components is not supported.");
        }
    }

    private void CopyMetadata(ImageMetadata target)
    {
        target.HorizontalResolution = Metadata.HorizontalResolution;
        target.VerticalResolution = Metadata.VerticalResolution;
        target.ResolutionUnits = Metadata.ResolutionUnits;
        target.Orientation = Metadata.Orientation;
        foreach (KeyValuePair<string, string> kv in Metadata.Text)
        {
            target.Text[kv.Key] = kv.Value;
        }

        JpegMetadata jm = target.GetJpegMetadata();
        jm.Progressive = progressive;
        jm.ColorType = components.Length == 1 ? JpegEncodingColor.Luminance
            : components.Length == 3 && components[1].H == maxH && components[1].V == maxV ? JpegEncodingColor.YCbCrRatio444
            : components.Length == 3 && components[1].V == maxV ? JpegEncodingColor.YCbCrRatio422
            : JpegEncodingColor.YCbCrRatio420;
        if (quantTables[components[0].QuantTableId] is { } lq)
        {
            jm.Quality = JpegConstants.EstimateQuality(lq);
        }
    }

    // ---- segment readers -------------------------------------------------------------------------

    private void ReadApp0(ReadOnlySpan<byte> s)
    {
        if (s.Length >= 12 && s[..5].SequenceEqual("JFIF\0"u8))
        {
            hasJfif = true;
            int units = s[7];
            int xd = BinaryPrimitives.ReadUInt16BigEndian(s[8..]);
            int yd = BinaryPrimitives.ReadUInt16BigEndian(s[10..]);
            if (xd > 0 && yd > 0)
            {
                Metadata.HorizontalResolution = xd;
                Metadata.VerticalResolution = yd;
                Metadata.ResolutionUnits = units switch
                {
                    1 => PixelResolutionUnit.PixelsPerInch,
                    2 => PixelResolutionUnit.PixelsPerCentimeter,
                    _ => PixelResolutionUnit.AspectRatio,
                };
            }
        }
    }

    private void ReadExif(ReadOnlySpan<byte> s)
    {
        if (options.SkipMetadata || s.Length < 14 || !s[..6].SequenceEqual("Exif\0\0"u8))
        {
            return;
        }

        byte[] tiff = s[6..].ToArray();
        bool le = tiff[0] == 'I';
        ushort U16(int o) => o + 2 <= tiff.Length ? (le ? BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(o)) : BinaryPrimitives.ReadUInt16BigEndian(tiff.AsSpan(o))) : (ushort)0;
        uint U32(int o) => o + 4 <= tiff.Length ? (le ? BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan(o)) : BinaryPrimitives.ReadUInt32BigEndian(tiff.AsSpan(o))) : 0;
        int ifd = (int)U32(4);
        if (ifd <= 0 || ifd + 2 > tiff.Length)
        {
            return;
        }

        int count = U16(ifd);
        for (int i = 0; i < count; i++)
        {
            int e = ifd + 2 + (i * 12);
            if (e + 12 > tiff.Length)
            {
                break;
            }

            if (U16(e) == 0x0112)
            {
                ushort v = U16(e + 8);
                if (v is >= 1 and <= 8)
                {
                    Metadata.Orientation = (ExifOrientationMode)v;
                }
            }
        }
    }

    private void ReadQuantTables(ReadOnlySpan<byte> s)
    {
        int p = 0;
        while (p < s.Length)
        {
            int pq = s[p] >> 4;
            int tq = s[p] & 15;
            p++;
            if (tq > 3)
            {
                throw new InvalidImageContentException("Invalid JPEG quantization table id.");
            }

            var table = new ushort[64];
            for (int i = 0; i < 64; i++)
            {
                ushort v = pq == 0 ? s[p + i] : BinaryPrimitives.ReadUInt16BigEndian(s[(p + (i * 2))..]);
                table[JpegConstants.ZigZag[i]] = v;
            }

            p += pq == 0 ? 64 : 128;
            quantTables[tq] = table;
        }
    }

    private void ReadHuffmanTables(ReadOnlySpan<byte> s)
    {
        int p = 0;
        while (p + 17 <= s.Length)
        {
            int tc = s[p] >> 4;
            int th = s[p] & 15;
            if (th > 3)
            {
                throw new InvalidImageContentException("Invalid JPEG Huffman table id.");
            }

            ReadOnlySpan<byte> counts = s.Slice(p + 1, 16);
            int total = 0;
            foreach (byte c in counts)
            {
                total += c;
            }

            p += 17;
            var table = new HuffmanTable(counts, s.Slice(p, total));
            p += total;
            if (tc == 0)
            {
                dcTables[th] = table;
            }
            else
            {
                acTables[th] = table;
            }
        }
    }

    private void ReadFrame(ReadOnlySpan<byte> s, bool isProgressive)
    {
        if (frameSeen)
        {
            throw new InvalidImageContentException("Multiple JPEG frames are not supported.");
        }

        frameSeen = true;
        progressive = isProgressive;
        if (s[0] != 8)
        {
            throw new NotSupportedImageFormatException($"JPEG sample precision {s[0]} is not supported.");
        }

        Height = BinaryPrimitives.ReadUInt16BigEndian(s[1..]);
        Width = BinaryPrimitives.ReadUInt16BigEndian(s[3..]);
        StreamHelpers.ValidateDimensions(Width, Height, "JPEG");
        int n = s[5];
        components = new Component[n];
        for (int i = 0; i < n; i++)
        {
            int o = 6 + (i * 3);
            int h = Math.Max(1, s[o + 1] >> 4);
            int v = Math.Max(1, s[o + 1] & 15);
            components[i] = new Component { Id = s[o], H = h, V = v, QuantTableId = s[o + 2] & 3 };
            maxH = Math.Max(maxH, h);
            maxV = Math.Max(maxV, v);
        }

        mcusPerLine = (int)Math.Ceiling(Width / (8.0 * maxH));
        mcusPerColumn = (int)Math.Ceiling(Height / (8.0 * maxV));
        foreach (Component c in components)
        {
            c.BlocksPerLine = (int)Math.Ceiling(Math.Ceiling(Width * c.H / (double)maxH) / 8);
            c.BlocksPerColumn = (int)Math.Ceiling(Math.Ceiling(Height * c.V / (double)maxV) / 8);
            c.BlocksPerLineForMcu = mcusPerLine * c.H;
            c.BlocksPerColumnForMcu = mcusPerColumn * c.V;
            c.Coefficients = new short[c.BlocksPerLineForMcu * c.BlocksPerColumnForMcu * 64];
        }
    }

    // ---- entropy decoding ------------------------------------------------------------------------

    private int DecodeScan(ReadOnlySpan<byte> s, int dataStart)
    {
        int n = s[0];
        var scanComponents = new Component[n];
        for (int i = 0; i < n; i++)
        {
            int id = s[1 + (i * 2)];
            int tables = s[2 + (i * 2)];
            Component c = components.FirstOrDefault(x => x.Id == id) ?? throw new InvalidImageContentException("Unknown JPEG scan component.");
            c.DcTable = tables >> 4;
            c.AcTable = tables & 15;
            scanComponents[i] = c;
        }

        int p = 1 + (n * 2);
        int ss = s[p];
        int se = s[p + 1];
        int ah = s[p + 2] >> 4;
        int al = s[p + 2] & 15;

        pos = dataStart;
        bitCount = 0;
        bitBuffer = 0;
        eobrun = 0;

        int expected = n == 1
            ? scanComponents[0].BlocksPerLine * scanComponents[0].BlocksPerColumn
            : mcusPerLine * mcusPerColumn;

        int mcu = 0;
        while (mcu < expected)
        {
            int toRead = restartInterval > 0 ? Math.Min(expected - mcu, restartInterval) : expected - mcu;
            foreach (Component c in scanComponents)
            {
                c.Pred = 0;
            }

            eobrun = 0;
            acState = 0;

            for (int i = 0; i < toRead; i++, mcu++)
            {
                if (n == 1)
                {
                    Component c = scanComponents[0];
                    int row = mcu / c.BlocksPerLine;
                    int col = mcu % c.BlocksPerLine;
                    DecodeBlock(c, ((row * c.BlocksPerLineForMcu) + col) * 64, ss, se, ah, al);
                }
                else
                {
                    int mcuRow = mcu / mcusPerLine;
                    int mcuCol = mcu % mcusPerLine;
                    foreach (Component c in scanComponents)
                    {
                        for (int v = 0; v < c.V; v++)
                        {
                            for (int h = 0; h < c.H; h++)
                            {
                                int row = (mcuRow * c.V) + v;
                                int col = (mcuCol * c.H) + h;
                                DecodeBlock(c, ((row * c.BlocksPerLineForMcu) + col) * 64, ss, se, ah, al);
                            }
                        }
                    }
                }
            }

            // Byte align and look for a restart (or any other) marker.
            bitCount = 0;
            bitBuffer = 0;
            int marker = FindMarker();
            if (marker is >= 0xD0 and <= 0xD7)
            {
                pos += 2;
                continue;
            }

            break;
        }

        // Position on the next marker for the segment parser.
        FindMarker();
        return pos;
    }

    private int FindMarker()
    {
        while (pos + 1 < data.Length)
        {
            if (data[pos] == 0xFF && data[pos + 1] != 0x00 && data[pos + 1] != 0xFF)
            {
                return data[pos + 1];
            }

            pos++;
        }

        pos = data.Length;
        return -1;
    }

    private void DecodeBlock(Component c, int offset, int ss, int se, int ah, int al)
    {
        if (!progressive)
        {
            DecodeBaseline(c, offset);
        }
        else if (ss == 0)
        {
            if (ah == 0)
            {
                DecodeDcFirst(c, offset, al);
            }
            else if (ReadBit() != 0)
            {
                c.Coefficients[offset] |= (short)(1 << al);
            }
        }
        else if (ah == 0)
        {
            DecodeAcFirst(c, offset, ss, se, al);
        }
        else
        {
            DecodeAcRefine(c, offset, ss, se, al);
        }
    }

    private void DecodeBaseline(Component c, int offset)
    {
        HuffmanTable dc = dcTables[c.DcTable] ?? throw new InvalidImageContentException("Missing JPEG DC table.");
        HuffmanTable ac = acTables[c.AcTable] ?? throw new InvalidImageContentException("Missing JPEG AC table.");
        int t = DecodeHuffman(dc);
        int diff = t == 0 ? 0 : ReceiveExtend(t);
        c.Pred += diff;
        Span<short> block = c.Coefficients.AsSpan(offset, 64);
        block[0] = (short)c.Pred;
        int k = 1;
        while (k < 64)
        {
            int rs = DecodeHuffman(ac);
            int sBits = rs & 15;
            int r = rs >> 4;
            if (sBits == 0)
            {
                if (r < 15)
                {
                    break;
                }

                k += 16;
                continue;
            }

            k += r;
            if (k > 63)
            {
                break;
            }

            block[JpegConstants.ZigZag[k]] = (short)ReceiveExtend(sBits);
            k++;
        }
    }

    private void DecodeDcFirst(Component c, int offset, int al)
    {
        HuffmanTable dc = dcTables[c.DcTable] ?? throw new InvalidImageContentException("Missing JPEG DC table.");
        int t = DecodeHuffman(dc);
        int diff = t == 0 ? 0 : ReceiveExtend(t) << al;
        c.Pred += diff;
        c.Coefficients[offset] = (short)c.Pred;
    }

    private void DecodeAcFirst(Component c, int offset, int ss, int se, int al)
    {
        if (eobrun > 0)
        {
            eobrun--;
            return;
        }

        HuffmanTable ac = acTables[c.AcTable] ?? throw new InvalidImageContentException("Missing JPEG AC table.");
        int k = ss;
        while (k <= se)
        {
            int rs = DecodeHuffman(ac);
            int sBits = rs & 15;
            int r = rs >> 4;
            if (sBits == 0)
            {
                if (r < 15)
                {
                    eobrun = Receive(r) + (1 << r) - 1;
                    break;
                }

                k += 16;
                continue;
            }

            k += r;
            if (k > 63)
            {
                break;
            }

            c.Coefficients[offset + JpegConstants.ZigZag[k]] = (short)(ReceiveExtend(sBits) * (1 << al));
            k++;
        }
    }

    private int acState;
    private int acNextValue;

    private void DecodeAcRefine(Component c, int offset, int ss, int se, int al)
    {
        HuffmanTable ac = acTables[c.AcTable] ?? throw new InvalidImageContentException("Missing JPEG AC table.");
        int k = ss;
        int r = 0;
        short[] coef = c.Coefficients;
        while (k <= se)
        {
            int z = offset + JpegConstants.ZigZag[k];
            int sign = coef[z] < 0 ? -1 : 1;
            switch (acState)
            {
                case 0:
                {
                    int rs = DecodeHuffman(ac);
                    int sBits = rs & 15;
                    r = rs >> 4;
                    if (sBits == 0)
                    {
                        if (r < 15)
                        {
                            eobrun = Receive(r) + (1 << r);
                            acState = 4;
                        }
                        else
                        {
                            r = 16;
                            acState = 1;
                        }
                    }
                    else
                    {
                        acNextValue = ReceiveExtend(sBits);
                        acState = r != 0 ? 2 : 3;
                    }

                    continue;
                }

                case 1:
                case 2:
                    if (coef[z] != 0)
                    {
                        coef[z] += (short)(sign * (ReadBit() << al));
                    }
                    else
                    {
                        r--;
                        if (r == 0)
                        {
                            acState = acState == 2 ? 3 : 0;
                        }
                    }

                    break;
                case 3:
                    if (coef[z] != 0)
                    {
                        coef[z] += (short)(sign * (ReadBit() << al));
                    }
                    else
                    {
                        coef[z] = (short)(acNextValue << al);
                        acState = 0;
                    }

                    break;
                case 4:
                    if (coef[z] != 0)
                    {
                        coef[z] += (short)(sign * (ReadBit() << al));
                    }

                    break;
            }

            k++;
        }

        if (acState == 4)
        {
            eobrun--;
            if (eobrun == 0)
            {
                acState = 0;
            }
        }
    }

    private int ReadBit()
    {
        if (bitCount == 0)
        {
            if (pos >= data.Length)
            {
                return 0;
            }

            int b = data[pos];
            if (b == 0xFF)
            {
                int next = pos + 1 < data.Length ? data[pos + 1] : 0xD9;
                if (next == 0x00)
                {
                    pos += 2;
                }
                else
                {
                    // Hit a marker: feed zeros without consuming it.
                    return 0;
                }
            }
            else
            {
                pos++;
            }

            bitBuffer = b;
            bitCount = 8;
        }

        bitCount--;
        return (bitBuffer >> bitCount) & 1;
    }

    private int Receive(int length)
    {
        int n = 0;
        while (length-- > 0)
        {
            n = (n << 1) | ReadBit();
        }

        return n;
    }

    private int ReceiveExtend(int length)
    {
        if (length == 1)
        {
            return ReadBit() != 0 ? 1 : -1;
        }

        int n = Receive(length);
        return n >= 1 << (length - 1) ? n : n - (1 << length) + 1;
    }

    private int DecodeHuffman(HuffmanTable t)
    {
        int code = ReadBit();
        for (int len = 1; len <= 16; len++)
        {
            if (t.MaxCode[len] >= 0 && code <= t.MaxCode[len])
            {
                int idx = t.ValPtr[len] + code - t.MinCode[len];
                return (uint)idx < (uint)t.Values.Length ? t.Values[idx] : 0;
            }

            code = (code << 1) | ReadBit();
        }

        return 0; // corrupt data
    }

    private sealed class Component
    {
        public int Id;
        public int H;
        public int V;
        public int QuantTableId;
        public int DcTable;
        public int AcTable;
        public int Pred;
        public int BlocksPerLine;
        public int BlocksPerColumn;
        public int BlocksPerLineForMcu;
        public int BlocksPerColumnForMcu;
        public short[] Coefficients = Array.Empty<short>();
        public byte[]? Plane;
        public int ValidWidth;
        public int ValidHeight;
        public int[] X0 = Array.Empty<int>();
        public int[] X1 = Array.Empty<int>();
        public float[] Fx = Array.Empty<float>();
    }

    internal sealed class HuffmanTable
    {
        public readonly int[] MinCode = new int[17];
        public readonly int[] MaxCode = new int[17];
        public readonly int[] ValPtr = new int[17];
        public readonly byte[] Values;

        public HuffmanTable(ReadOnlySpan<byte> counts, ReadOnlySpan<byte> values)
        {
            Values = values.ToArray();
            int code = 0;
            int k = 0;
            for (int len = 1; len <= 16; len++)
            {
                int n = counts[len - 1];
                ValPtr[len] = k;
                MinCode[len] = code;
                code += n;
                k += n;
                MaxCode[len] = n > 0 ? code - 1 : -1;
                code <<= 1;
            }
        }
    }
}
