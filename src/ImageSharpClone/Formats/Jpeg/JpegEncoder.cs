using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone.Formats.Jpeg;

/// <summary>Encodes baseline JPEGs with standard Huffman tables.</summary>
public sealed class JpegEncoder : IImageEncoder
{
    /// <summary>Gets the quality, 1 (worst) to 100 (best). Null: metadata quality or 75.</summary>
    public int? Quality { get; init; }

    /// <summary>Gets the color layout. Null: <see cref="JpegEncodingColor.YCbCrRatio420"/> (or luminance for gray pixel types).</summary>
    public JpegEncodingColor? ColorType { get; init; }

    public void Encode<TPixel>(Image<TPixel> image, Stream stream)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        JpegMetadata meta = image.Metadata.GetJpegMetadata();
        int quality = Math.Clamp(Quality ?? meta.Quality, 1, 100);
        bool grayPixels = typeof(TPixel) == typeof(L8) || typeof(TPixel) == typeof(L16) || typeof(TPixel) == typeof(La16);
        JpegEncodingColor color = ColorType ?? (grayPixels ? JpegEncodingColor.Luminance : meta.ColorType ?? JpegEncodingColor.YCbCrRatio420);

        new Writer(stream, quality, color).Write(image);
    }

    private sealed class Writer
    {
        private readonly Stream stream;
        private readonly JpegEncodingColor color;
        private readonly byte[] lumQuant;
        private readonly byte[] chromQuant;
        private readonly HuffmanCode[] dcLum;
        private readonly HuffmanCode[] acLum;
        private readonly HuffmanCode[] dcChrom;
        private readonly HuffmanCode[] acChrom;
        private uint bitBuffer;
        private int bitCount;

        public Writer(Stream stream, int quality, JpegEncodingColor color)
        {
            this.stream = stream;
            this.color = color;
            lumQuant = JpegConstants.ScaleQuant(JpegConstants.LuminanceQuant, quality);
            chromQuant = JpegConstants.ScaleQuant(JpegConstants.ChrominanceQuant, quality);
            dcLum = BuildCodes(JpegConstants.DcLuminanceBits, JpegConstants.DcLuminanceValues);
            acLum = BuildCodes(JpegConstants.AcLuminanceBits, JpegConstants.AcLuminanceValues);
            dcChrom = BuildCodes(JpegConstants.DcChrominanceBits, JpegConstants.DcChrominanceValues);
            acChrom = BuildCodes(JpegConstants.AcChrominanceBits, JpegConstants.AcChrominanceValues);
        }

        private readonly record struct HuffmanCode(ushort Code, byte Length);

        public void Write<TPixel>(Image<TPixel> image)
            where TPixel : unmanaged, IPixel<TPixel>
        {
            int w = image.Width;
            int h = image.Height;
            bool gray = color == JpegEncodingColor.Luminance;
            int hs = color is JpegEncodingColor.YCbCrRatio420 or JpegEncodingColor.YCbCrRatio422 ? 2 : 1;
            int vs = color == JpegEncodingColor.YCbCrRatio420 ? 2 : 1;

            // Convert to planar Y, Cb, Cr floats.
            float[] yPlane = new float[w * h];
            float[]? cbPlane = gray ? null : new float[w * h];
            float[]? crPlane = gray ? null : new float[w * h];
            var row = new Rgba32[w];
            for (int y = 0; y < h; y++)
            {
                PixelOperations.ToRgba32<TPixel>(image.DangerousGetPixelRowSpan(y), row);
                for (int x = 0; x < w; x++)
                {
                    Rgba32 p = row[x];
                    int i = (y * w) + x;
                    yPlane[i] = (0.299f * p.R) + (0.587f * p.G) + (0.114f * p.B);
                    if (!gray)
                    {
                        cbPlane![i] = (-0.168736f * p.R) - (0.331264f * p.G) + (0.5f * p.B) + 128f;
                        crPlane![i] = (0.5f * p.R) - (0.418688f * p.G) - (0.081312f * p.B) + 128f;
                    }
                }
            }

            WriteHeaders(image.Metadata, w, h, gray, hs, vs);

            int mcuW = 8 * hs;
            int mcuH = 8 * vs;
            int dcY = 0, dcCb = 0, dcCr = 0;
            Span<float> block = stackalloc float[64];
            for (int my = 0; my < h; my += mcuH)
            {
                for (int mx = 0; mx < w; mx += mcuW)
                {
                    for (int by = 0; by < vs; by++)
                    {
                        for (int bx = 0; bx < hs; bx++)
                        {
                            LoadBlock(yPlane, w, h, mx + (bx * 8), my + (by * 8), 1, 1, block);
                            dcY = EncodeBlock(block, lumQuant, dcY, dcLum, acLum);
                        }
                    }

                    if (!gray)
                    {
                        LoadBlock(cbPlane!, w, h, mx, my, hs, vs, block);
                        dcCb = EncodeBlock(block, chromQuant, dcCb, dcChrom, acChrom);
                        LoadBlock(crPlane!, w, h, mx, my, hs, vs, block);
                        dcCr = EncodeBlock(block, chromQuant, dcCr, dcChrom, acChrom);
                    }
                }
            }

            // Pad the final byte with 1 bits.
            if (bitCount > 0)
            {
                WriteBits(0x7F, 7);
            }

            stream.WriteByte(0xFF);
            stream.WriteByte(0xD9);
        }

        /// <summary>Loads an 8x8 block, averaging sx*sy source pixels per sample (chroma subsampling) and clamping at edges.</summary>
        private static void LoadBlock(float[] plane, int w, int h, int x0, int y0, int sx, int sy, Span<float> block)
        {
            float norm = 1f / (sx * sy);
            for (int y = 0; y < 8; y++)
            {
                for (int x = 0; x < 8; x++)
                {
                    float sum = 0;
                    for (int dy = 0; dy < sy; dy++)
                    {
                        int py = Math.Min(y0 + (y * sy) + dy, h - 1);
                        for (int dx = 0; dx < sx; dx++)
                        {
                            int px = Math.Min(x0 + (x * sx) + dx, w - 1);
                            sum += plane[(py * w) + px];
                        }
                    }

                    block[(y * 8) + x] = (sum * norm) - 128f;
                }
            }
        }

        private int EncodeBlock(Span<float> block, byte[] quant, int prevDc, HuffmanCode[] dcCodes, HuffmanCode[] acCodes)
        {
            Dct.Forward(block);
            Span<int> q = stackalloc int[64];
            for (int i = 0; i < 64; i++)
            {
                int nat = JpegConstants.ZigZag[i];
                q[i] = (int)MathF.Round(block[nat] / quant[nat]);
            }

            int diff = q[0] - prevDc;
            int cat = Category(diff);
            Emit(dcCodes[cat]);
            if (cat > 0)
            {
                WriteBits(Magnitude(diff, cat), cat);
            }

            int run = 0;
            for (int k = 1; k < 64; k++)
            {
                if (q[k] == 0)
                {
                    run++;
                    continue;
                }

                while (run > 15)
                {
                    Emit(acCodes[0xF0]);
                    run -= 16;
                }

                int c = Category(q[k]);
                Emit(acCodes[(run << 4) | c]);
                WriteBits(Magnitude(q[k], c), c);
                run = 0;
            }

            if (run > 0)
            {
                Emit(acCodes[0x00]);
            }

            return q[0];
        }

        private static int Category(int v)
        {
            v = Math.Abs(v);
            int n = 0;
            while (v > 0)
            {
                n++;
                v >>= 1;
            }

            return n;
        }

        private static int Magnitude(int v, int cat) => v >= 0 ? v : v + (1 << cat) - 1;

        private void Emit(HuffmanCode code)
        {
            if (code.Length == 0)
            {
                throw new InvalidOperationException("Missing Huffman code.");
            }

            WriteBits(code.Code, code.Length);
        }

        private void WriteBits(int value, int count)
        {
            bitBuffer = (bitBuffer << count) | (uint)(value & ((1 << count) - 1));
            bitCount += count;
            while (bitCount >= 8)
            {
                byte b = (byte)(bitBuffer >> (bitCount - 8));
                stream.WriteByte(b);
                if (b == 0xFF)
                {
                    stream.WriteByte(0); // byte stuffing
                }

                bitCount -= 8;
            }

            bitBuffer &= (1u << bitCount) - 1;
        }

        private static HuffmanCode[] BuildCodes(byte[] bits, byte[] values)
        {
            var codes = new HuffmanCode[256];
            int code = 0;
            int k = 0;
            for (int len = 1; len <= 16; len++)
            {
                for (int i = 0; i < bits[len - 1]; i++)
                {
                    codes[values[k++]] = new HuffmanCode((ushort)code, (byte)len);
                    code++;
                }

                code <<= 1;
            }

            return codes;
        }

        private void WriteHeaders(ImageMetadata meta, int w, int h, bool gray, int hs, int vs)
        {
            stream.WriteByte(0xFF);
            stream.WriteByte(0xD8);

            // APP0 / JFIF
            (byte units, ushort dx, ushort dy) = meta.ResolutionUnits switch
            {
                PixelResolutionUnit.PixelsPerInch => ((byte)1, Res(meta.HorizontalResolution), Res(meta.VerticalResolution)),
                PixelResolutionUnit.PixelsPerCentimeter => ((byte)2, Res(meta.HorizontalResolution), Res(meta.VerticalResolution)),
                PixelResolutionUnit.PixelsPerMeter => ((byte)2, Res(meta.HorizontalResolution / 100), Res(meta.VerticalResolution / 100)),
                _ => ((byte)0, Res(meta.HorizontalResolution), Res(meta.VerticalResolution)),
            };
            WriteMarker(0xE0, 16);
            stream.Write("JFIF\0"u8);
            stream.WriteByte(1);
            stream.WriteByte(1);
            stream.WriteByte(units);
            stream.WriteUInt16BigEndian(dx);
            stream.WriteUInt16BigEndian(dy);
            stream.WriteByte(0);
            stream.WriteByte(0);

            // EXIF orientation, if set (keeps AutoOrient semantics across re-encodes).
            if (meta.Orientation is not (ExifOrientationMode.Unknown or ExifOrientationMode.TopLeft))
            {
                byte[] exif =
                {
                    (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
                    (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8,
                    0, 1, // one entry
                    0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)meta.Orientation, 0, 0,
                    0, 0, 0, 0,
                };
                WriteMarker(0xE1, exif.Length + 2);
                stream.Write(exif);
            }

            // DQT
            int tables = gray ? 1 : 2;
            WriteMarker(0xDB, 2 + (tables * 65));
            WriteQuant(0, lumQuant);
            if (!gray)
            {
                WriteQuant(1, chromQuant);
            }

            // SOF0
            int comps = gray ? 1 : 3;
            WriteMarker(0xC0, 8 + (comps * 3));
            stream.WriteByte(8);
            stream.WriteUInt16BigEndian((ushort)h);
            stream.WriteUInt16BigEndian((ushort)w);
            stream.WriteByte((byte)comps);
            stream.WriteByte(1);
            stream.WriteByte((byte)((hs << 4) | vs));
            stream.WriteByte(0);
            if (!gray)
            {
                stream.WriteByte(2);
                stream.WriteByte(0x11);
                stream.WriteByte(1);
                stream.WriteByte(3);
                stream.WriteByte(0x11);
                stream.WriteByte(1);
            }

            // DHT
            WriteHuffman(0x00, JpegConstants.DcLuminanceBits, JpegConstants.DcLuminanceValues);
            WriteHuffman(0x10, JpegConstants.AcLuminanceBits, JpegConstants.AcLuminanceValues);
            if (!gray)
            {
                WriteHuffman(0x01, JpegConstants.DcChrominanceBits, JpegConstants.DcChrominanceValues);
                WriteHuffman(0x11, JpegConstants.AcChrominanceBits, JpegConstants.AcChrominanceValues);
            }

            // SOS
            WriteMarker(0xDA, 6 + (comps * 2));
            stream.WriteByte((byte)comps);
            stream.WriteByte(1);
            stream.WriteByte(0x00);
            if (!gray)
            {
                stream.WriteByte(2);
                stream.WriteByte(0x11);
                stream.WriteByte(3);
                stream.WriteByte(0x11);
            }

            stream.WriteByte(0);
            stream.WriteByte(63);
            stream.WriteByte(0);
        }

        private static ushort Res(double v) => (ushort)Math.Clamp(Math.Round(v), 1, ushort.MaxValue);

        private void WriteMarker(byte marker, int length)
        {
            stream.WriteByte(0xFF);
            stream.WriteByte(marker);
            stream.WriteUInt16BigEndian((ushort)length);
        }

        private void WriteQuant(byte id, byte[] naturalTable)
        {
            stream.WriteByte(id);
            for (int i = 0; i < 64; i++)
            {
                stream.WriteByte(naturalTable[JpegConstants.ZigZag[i]]);
            }
        }

        private void WriteHuffman(byte classAndId, byte[] bits, byte[] values)
        {
            WriteMarker(0xC4, 2 + 1 + 16 + values.Length);
            stream.WriteByte(classAndId);
            stream.Write(bits);
            stream.Write(values);
        }
    }
}
