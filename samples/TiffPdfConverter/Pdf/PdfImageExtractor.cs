using ImageSharpClone;
using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;
using ImageSharpClone.Processing;

namespace TiffPdfConverter.Pdf;

/// <summary>One page converted to a raster.</summary>
public sealed record ExtractedPage(int PageNumber, Image<Rgba32> Image, double DpiX, double DpiY, string Description);

/// <summary>
/// Turns image-only PDF pages (scans, faxes, photos, files written by <see cref="PdfImageWriter"/>) back into
/// raster images. It does not render vector graphics or text: for each page the largest image XObject is used.
/// </summary>
public sealed class PdfImageExtractor
{
    private readonly PdfDocument doc;

    public PdfImageExtractor(PdfDocument doc) => this.doc = doc;

    public List<string> Warnings { get; } = new();

    public List<ExtractedPage> ExtractPages()
    {
        var result = new List<ExtractedPage>();
        List<PdfPage> pages = doc.GetPages();
        for (int i = 0; i < pages.Count; i++)
        {
            PdfPage page = pages[i];
            PdfStream? best = null;
            long bestArea = 0;
            foreach (PdfStream img in FindImages(page.Resources, new HashSet<PdfDict>()))
            {
                long area = (long)(doc.GetNumber(img.Dict, "Width") ?? 0) * (long)(doc.GetNumber(img.Dict, "Height") ?? 0);
                if (area > bestArea)
                {
                    (best, bestArea) = (img, area);
                }
            }

            if (best is null)
            {
                Warnings.Add($"Page {i + 1}: no raster image (vector/text pages are not rendered) - skipped.");
                continue;
            }

            Image<Rgba32> image;
            string info;
            try
            {
                (image, info) = DecodeImage(best);
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidDataException or ImageProcessingException)
            {
                Warnings.Add($"Page {i + 1}: {ex.Message} - skipped.");
                continue;
            }

            if (page.Rotate != 0)
            {
                RotateMode mode = page.Rotate switch { 90 => RotateMode.Rotate90, 180 => RotateMode.Rotate180, _ => RotateMode.Rotate270 };
                image.Mutate(x => x.Rotate(mode));
            }

            // Resolution = pixels / (drawn size in points / 72). The drawn size comes from the
            // transformation matrix active at "Do"; when unknown the image is assumed to fill the page.
            (double wPt, double hPt) = FindDrawnSize(page, best) ?? (page.WidthPt, page.HeightPt);
            if (page.Rotate is 90 or 270)
            {
                (wPt, hPt) = (hPt, wPt);
            }

            double dpiX = wPt > 0 ? Math.Round(image.Width * 72.0 / wPt, 2) : 72;
            double dpiY = hPt > 0 ? Math.Round(image.Height * 72.0 / hPt, 2) : 72;
            image.Metadata.HorizontalResolution = dpiX;
            image.Metadata.VerticalResolution = dpiY;
            image.Metadata.ResolutionUnits = PixelResolutionUnit.PixelsPerInch;
            result.Add(new ExtractedPage(i + 1, image, dpiX, dpiY, info));
        }

        return result;
    }

    /// <summary>Interprets q/Q/cm/Do in the page content to find the size an image is painted at.</summary>
    private (double W, double H)? FindDrawnSize(PdfPage page, PdfStream image)
    {
        if (page.Resources is null || doc.GetDict(page.Resources, "XObject") is not { } xobjects)
        {
            return null;
        }

        using var content = new MemoryStream();
        PdfObject? contents = doc.Resolve(page.Dict["Contents"]);
        IEnumerable<PdfObject> parts = contents is PdfArray arr ? arr.Items : contents is null ? Array.Empty<PdfObject>() : new[] { contents };
        foreach (PdfObject part in parts)
        {
            if (doc.Resolve(part) is PdfStream s)
            {
                try
                {
                    content.Write(PdfFilters.Decode(doc, s, out _));
                    content.WriteByte((byte)'\n');
                }
                catch (NotSupportedException)
                {
                    return null;
                }
            }
        }

        var lexer = new PdfLexer(content.ToArray(), 0, doc);
        var stack = new Stack<double[]>();
        double[] ctm = { 1, 0, 0, 1, 0, 0 };
        var operands = new List<PdfObject>();
        for (int guard = 0; !lexer.AtEnd && guard < 5_000_000; guard++)
        {
            PdfObject token = lexer.ReadObject(false);
            if (token is not PdfKeyword op)
            {
                operands.Add(token);
                continue;
            }

            switch (op.Value)
            {
                case "q":
                    stack.Push((double[])ctm.Clone());
                    break;
                case "Q":
                    if (stack.Count > 0)
                    {
                        ctm = stack.Pop();
                    }

                    break;
                case "cm" when operands.Count >= 6 && operands.TakeLast(6).All(o => o is PdfNumber):
                {
                    double[] m = operands.TakeLast(6).Select(o => ((PdfNumber)o).Value).ToArray();
                    ctm = new[]
                    {
                        (m[0] * ctm[0]) + (m[1] * ctm[2]), (m[0] * ctm[1]) + (m[1] * ctm[3]),
                        (m[2] * ctm[0]) + (m[3] * ctm[2]), (m[2] * ctm[1]) + (m[3] * ctm[3]),
                        (m[4] * ctm[0]) + (m[5] * ctm[2]) + ctm[4], (m[4] * ctm[1]) + (m[5] * ctm[3]) + ctm[5],
                    };
                    break;
                }

                case "Do" when operands.Count > 0 && operands[^1] is PdfName name
                    && ReferenceEquals(doc.Resolve(xobjects[name.Value]), image):
                    return (Math.Sqrt((ctm[0] * ctm[0]) + (ctm[1] * ctm[1])), Math.Sqrt((ctm[2] * ctm[2]) + (ctm[3] * ctm[3])));
                case "ID":
                    lexer.SkipInlineImage();
                    break;
            }

            operands.Clear();
        }

        return null;
    }

    private IEnumerable<PdfStream> FindImages(PdfDict? resources, HashSet<PdfDict> visited)
    {
        if (resources is null || !visited.Add(resources) || doc.GetDict(resources, "XObject") is not { } xobjects)
        {
            yield break;
        }

        foreach (PdfObject value in xobjects.Entries.Values)
        {
            if (doc.Resolve(value) is not PdfStream s)
            {
                continue;
            }

            string? subtype = doc.GetName(s.Dict, "Subtype");
            if (subtype == "Image")
            {
                yield return s;
            }
            else if (subtype == "Form")
            {
                // Images wrapped in form XObjects (common in scanner software).
                foreach (PdfStream inner in FindImages(doc.GetDict(s.Dict, "Resources"), visited))
                {
                    yield return inner;
                }
            }
        }
    }

    private (Image<Rgba32> Image, string Info) DecodeImage(PdfStream stream)
    {
        PdfDict dict = stream.Dict;
        int w = (int)(doc.GetNumber(dict, "Width") ?? 0);
        int h = (int)(doc.GetNumber(dict, "Height") ?? 0);
        if (w <= 0 || h <= 0)
        {
            throw new InvalidDataException("image has no size");
        }

        byte[] data = PdfFilters.Decode(doc, stream, out string? codec, out PdfDict? codecParms);
        bool imageMask = doc.Resolve(dict["ImageMask"]) is PdfBool { Value: true };
        ColorSpace cs = imageMask ? ColorSpace.Gray : ReadColorSpace(dict["ColorSpace"]);
        Image<Rgba32> image;
        string info;

        if (codec is "DCTDecode" or "DCT")
        {
            image = ImageSharpClone.Image.Load<Rgba32>(data);
            info = $"JPEG {image.Width}x{image.Height} {cs.Name}";
            if (cs.Components == 4)
            {
                Warnings.Add("CMYK JPEG: colors are approximate.");
            }
        }
        else if (codec is "CCITTFaxDecode" or "CCF")
        {
            PdfDict p = codecParms ?? new PdfDict();
            int k = (int)(doc.GetNumber(p, "K") ?? 0);
            int columns = (int)(doc.GetNumber(p, "Columns") ?? 1728);
            int rows = (int)(doc.GetNumber(p, "Rows") ?? h);
            bool blackIs1 = doc.Resolve(p["BlackIs1"]) is PdfBool { Value: true };
            bool align = doc.Resolve(p["EncodedByteAlign"]) is PdfBool { Value: true };
            byte[] bits = CcittFaxDecoder.Decode(data, k, columns, rows, blackIs1, align);
            double[] decode = ReadDecode(dict, ColorSpace.Gray, 1, imageMask);
            image = DecodeRaw(bits, columns, h, 1, ColorSpace.Gray, decode);
            info = $"CCITT {(k < 0 ? "G4" : k == 0 ? "G3-1D" : "G3-2D")} {w}x{h}";
        }
        else if (codec is not null)
        {
            throw new NotSupportedException($"image filter /{codec} is not supported");
        }
        else
        {
            int bpc = imageMask ? 1 : (int)(doc.GetNumber(dict, "BitsPerComponent") ?? 8);
            double[] decode = ReadDecode(dict, cs, bpc, imageMask);
            image = DecodeRaw(data, w, h, bpc, cs, decode);
            info = $"{(imageMask ? "Mask" : cs.Name)} {bpc}bpc {w}x{h}";
        }

        // Soft mask -> alpha channel.
        if (doc.Resolve(dict["SMask"]) is PdfStream smask)
        {
            try
            {
                (Image<Rgba32> alpha, _) = DecodeImage(smask);
                using (alpha)
                {
                    if (alpha.Width != image.Width || alpha.Height != image.Height)
                    {
                        alpha.Mutate(x => x.Resize(image.Width, image.Height));
                    }

                    for (int y = 0; y < image.Height; y++)
                    {
                        Span<Rgba32> row = image.DangerousGetPixelRowSpan(y);
                        Span<Rgba32> a = alpha.DangerousGetPixelRowSpan(y);
                        for (int x = 0; x < row.Length; x++)
                        {
                            row[x].A = a[x].R;
                        }
                    }
                }

                info += " +alpha";
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidDataException)
            {
                Warnings.Add($"SMask ignored: {ex.Message}");
            }
        }

        return (image, info);
    }

    private Image<Rgba32> DecodeRaw(byte[] data, int w, int h, int bpc, ColorSpace cs, double[] decode)
    {
        int n = cs.Components;
        int rowBits = w * n * bpc;
        int stride = (rowBits + 7) / 8;
        if (data.Length < stride * h)
        {
            Warnings.Add($"Image data is short ({data.Length} of {stride * h} bytes); missing rows are white.");
            Array.Resize(ref data, stride * h);
        }

        int maxVal = (1 << bpc) - 1;
        var image = new Image<Rgba32>(w, h);
        Span<double> comp = stackalloc double[4];
        for (int y = 0; y < h; y++)
        {
            Span<Rgba32> row = image.DangerousGetPixelRowSpan(y);
            int bitPos = y * stride * 8;
            for (int x = 0; x < w; x++)
            {
                for (int c = 0; c < n; c++)
                {
                    int v = ReadSample(data, bitPos, bpc);
                    bitPos += bpc;
                    double t = (double)v / maxVal;
                    comp[c] = decode[c * 2] + (t * (decode[(c * 2) + 1] - decode[c * 2]));
                }

                row[x] = cs.ToRgba(comp);
            }
        }

        return image;
    }

    private static int ReadSample(byte[] data, int bitPos, int bpc)
    {
        switch (bpc)
        {
            case 8:
                return data[bitPos >> 3];
            case 16:
                return (data[bitPos >> 3] << 8) | data[(bitPos >> 3) + 1];
            default:
                int b = data[bitPos >> 3];
                int shift = 8 - (bitPos & 7) - bpc;
                return (b >> shift) & ((1 << bpc) - 1);
        }
    }

    private double[] ReadDecode(PdfDict dict, ColorSpace cs, int bpc, bool imageMask)
    {
        if (doc.Resolve(dict["Decode"]) is PdfArray arr && arr.Count >= 2)
        {
            double[] values = arr.Items.Select(i => doc.Resolve(i) is PdfNumber num ? num.Value : 0).ToArray();
            if (imageMask)
            {
                // ImageMask: sample 0 paints (black) by default; [1 0] flips it.
                return values[0] > values[1] ? new double[] { 0, 1 } : new double[] { 1, 0 };
            }

            return values;
        }

        if (imageMask)
        {
            return new double[] { 0, 1 }; // 0 = painted = black, 1 = unpainted = white
        }

        if (cs.Lookup is not null)
        {
            return new double[] { 0, (1 << bpc) - 1 };
        }

        var d = new double[cs.Components * 2];
        for (int c = 0; c < cs.Components; c++)
        {
            d[(c * 2) + 1] = 1;
        }

        return d;
    }

    private ColorSpace ReadColorSpace(PdfObject? obj)
    {
        obj = doc.Resolve(obj);
        switch (obj)
        {
            case PdfName name:
                return name.Value switch
                {
                    "DeviceRGB" or "RGB" or "CalRGB" => ColorSpace.Rgb,
                    "DeviceCMYK" or "CMYK" => ColorSpace.Cmyk,
                    "DeviceGray" or "G" or "CalGray" => ColorSpace.Gray,
                    _ => throw new NotSupportedException($"color space /{name.Value} (named resource) is not supported"),
                };
            case PdfArray arr when arr.Count > 0 && doc.Resolve(arr[0]) is PdfName kind:
                switch (kind.Value)
                {
                    case "ICCBased":
                        int components = doc.Resolve(arr[1]) is PdfStream icc ? (int)(doc.GetNumber(icc.Dict, "N") ?? 3) : 3;
                        return components switch { 1 => ColorSpace.Gray, 4 => ColorSpace.Cmyk, _ => ColorSpace.Rgb };
                    case "CalRGB":
                    case "Lab":
                        return ColorSpace.Rgb;
                    case "CalGray":
                        return ColorSpace.Gray;
                    case "Indexed" or "I":
                    {
                        ColorSpace baseCs = ReadColorSpace(arr[1]);
                        int hival = doc.Resolve(arr[2]) is PdfNumber hv ? hv.Int : 255;
                        byte[] table = doc.Resolve(arr[3]) switch
                        {
                            PdfString s => s.Bytes,
                            PdfStream s => PdfFilters.Decode(doc, s, out _),
                            _ => Array.Empty<byte>(),
                        };
                        var lookup = new Rgba32[hival + 1];
                        Span<double> comp = stackalloc double[4];
                        for (int i = 0; i <= hival; i++)
                        {
                            for (int c = 0; c < baseCs.Components; c++)
                            {
                                int idx = (i * baseCs.Components) + c;
                                comp[c] = idx < table.Length ? table[idx] / 255.0 : 0;
                            }

                            lookup[i] = baseCs.ToRgba(comp);
                        }

                        return ColorSpace.Indexed(lookup);
                    }

                    case "Separation":
                    case "DeviceN":
                        // Approximation: treat the tint as ink coverage (1 = full ink = black).
                        Warnings.Add($"/{kind.Value} color space approximated as gray ink.");
                        return ColorSpace.Ink;
                    default:
                        return ReadColorSpace(arr[0]);
                }

            default:
                return ColorSpace.Rgb;
        }
    }

    private sealed class ColorSpace
    {
        public static readonly ColorSpace Gray = new("Gray", 1);
        public static readonly ColorSpace Rgb = new("RGB", 3);
        public static readonly ColorSpace Cmyk = new("CMYK", 4);
        public static readonly ColorSpace Ink = new("Ink", 1);

        private ColorSpace(string name, int components, Rgba32[]? lookup = null)
        {
            Name = name;
            Components = components;
            Lookup = lookup;
        }

        public string Name { get; }

        public int Components { get; }

        public Rgba32[]? Lookup { get; }

        public static ColorSpace Indexed(Rgba32[] lookup) => new("Indexed", 1, lookup);

        public Rgba32 ToRgba(ReadOnlySpan<double> c)
        {
            if (Lookup is not null)
            {
                int i = Math.Clamp((int)Math.Round(c[0]), 0, Lookup.Length - 1);
                return Lookup[i];
            }

            switch (Components)
            {
                case 1:
                    byte g = ToByte(ReferenceEquals(this, Ink) ? 1 - c[0] : c[0]);
                    return new Rgba32(g, g, g, 255);
                case 3:
                    return new Rgba32(ToByte(c[0]), ToByte(c[1]), ToByte(c[2]), 255);
                default:
                    double k = c[3];
                    return new Rgba32(ToByte((1 - c[0]) * (1 - k)), ToByte((1 - c[1]) * (1 - k)), ToByte((1 - c[2]) * (1 - k)), 255);
            }
        }

        private static byte ToByte(double v) => (byte)Math.Clamp((int)Math.Round(v * 255), 0, 255);
    }
}
