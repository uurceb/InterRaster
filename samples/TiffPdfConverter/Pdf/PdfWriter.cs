using System.Globalization;
using System.IO.Compression;
using System.Text;
using ImageSharpClone;
using ImageSharpClone.Formats.Jpeg;
using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;

namespace TiffPdfConverter.Pdf;

/// <summary>How page images are compressed inside the PDF.</summary>
public enum PdfImageCompression
{
    /// <summary>Lossless Flate (zip). Bilevel pages are stored with 1 bit per pixel.</summary>
    Flate,

    /// <summary>Lossy JPEG (DCTDecode). Much smaller for photos.</summary>
    Jpeg,
}

public sealed class PdfWriterOptions
{
    public PdfImageCompression Compression { get; init; } = PdfImageCompression.Flate;

    public int JpegQuality { get; init; } = 85;

    /// <summary>Gets the resolution used when the image has none. Default 72 (1 pixel = 1 point).</summary>
    public double FallbackDpi { get; init; } = 72;

    public string? Title { get; init; }
}

/// <summary>
/// Writes a minimal, standards compliant PDF 1.4 in which every page is one full-page image.
/// Each image frame becomes a page sized from the image resolution.
/// </summary>
public sealed class PdfImageWriter
{
    private readonly Stream output;
    private readonly PdfWriterOptions options;
    private readonly List<long> offsets = new() { 0 }; // object 0 is the free list head
    private readonly List<int> pageObjects = new();
    private long position;

    public PdfImageWriter(Stream output, PdfWriterOptions? options = null)
    {
        this.output = output;
        this.options = options ?? new PdfWriterOptions();
        WriteRaw("%PDF-1.4\n%âãÏÓ\n");

        // Reserve 1 = catalog, 2 = pages tree, 3 = info; written in Finish().
        offsets.AddRange(new long[] { 0, 0, 0 });
    }

    /// <summary>Adds every frame of <paramref name="image"/> as a page.</summary>
    public void AddImage(Image<Rgba32> image)
    {
        for (int i = 0; i < image.Frames.Count; i++)
        {
            AddPage(image.Frames[i], image.Metadata);
        }
    }

    public void AddPage(ImageFrame<Rgba32> frame, ImageMetadata metadata)
    {
        int w = frame.Width, h = frame.Height;
        var pixels = new Rgba32[w * h];
        frame.CopyPixelDataTo(pixels);

        bool hasAlpha = false, gray = true, bilevel = true;
        foreach (Rgba32 p in pixels)
        {
            hasAlpha |= p.A != 255;
            if (p.R != p.G || p.G != p.B)
            {
                gray = false;
                bilevel = false;
            }
            else if (p.R is not (0 or 255))
            {
                bilevel = false;
            }
        }

        // --- image XObject ---
        int? smaskRef = null;
        if (hasAlpha)
        {
            byte[] alpha = new byte[w * h];
            for (int i = 0; i < alpha.Length; i++)
            {
                alpha[i] = pixels[i].A;
            }

            smaskRef = WriteStreamObject(
                $"/Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode",
                Deflate(alpha));
        }

        string colorSpace = gray ? "/DeviceGray" : "/DeviceRGB";
        string smask = smaskRef is { } s ? $" /SMask {s} 0 R" : string.Empty;
        int imageRef;
        if (options.Compression == PdfImageCompression.Jpeg && !bilevel)
        {
            using Image<Rgba32> single = Image.LoadPixelData<Rgba32>(pixels, w, h);
            using var ms = new MemoryStream();
            single.SaveAsJpeg(ms, new JpegEncoder
            {
                Quality = options.JpegQuality,
                ColorType = gray ? JpegEncodingColor.Luminance : JpegEncodingColor.YCbCrRatio420,
            });
            imageRef = WriteStreamObject(
                $"/Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace {colorSpace} /BitsPerComponent 8 /Filter /DCTDecode{smask}",
                ms.ToArray());
        }
        else if (bilevel)
        {
            int stride = (w + 7) / 8;
            byte[] bits = new byte[stride * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (pixels[(y * w) + x].R != 0)
                    {
                        bits[(y * stride) + (x / 8)] |= (byte)(0x80 >> (x % 8));
                    }
                }
            }

            imageRef = WriteStreamObject(
                $"/Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceGray /BitsPerComponent 1 /Filter /FlateDecode{smask}",
                Deflate(bits));
        }
        else
        {
            int channels = gray ? 1 : 3;
            byte[] raw = new byte[w * h * channels];
            for (int i = 0; i < pixels.Length; i++)
            {
                if (gray)
                {
                    raw[i] = pixels[i].R;
                }
                else
                {
                    raw[i * 3] = pixels[i].R;
                    raw[(i * 3) + 1] = pixels[i].G;
                    raw[(i * 3) + 2] = pixels[i].B;
                }
            }

            imageRef = WriteStreamObject(
                $"/Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace {colorSpace} /BitsPerComponent 8 /Filter /FlateDecode{smask}",
                Deflate(raw));
        }

        // --- page size from resolution ---
        (double dpiX, double dpiY) = metadata.ResolutionUnits == PixelResolutionUnit.AspectRatio
            ? (options.FallbackDpi, options.FallbackDpi)
            : metadata.GetResolutionInPpi();
        if (dpiX <= 1 || dpiY <= 1)
        {
            (dpiX, dpiY) = (options.FallbackDpi, options.FallbackDpi);
        }

        string pw = Num(w * 72.0 / dpiX);
        string ph = Num(h * 72.0 / dpiY);

        // --- content stream: scale the unit square image to the page ---
        byte[] content = Encoding.ASCII.GetBytes($"q {pw} 0 0 {ph} 0 0 cm /Im0 Do Q\n");
        int contentRef = WriteStreamObject(string.Empty, content);

        int pageRef = WriteObject(
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {pw} {ph}] " +
            $"/Resources << /XObject << /Im0 {imageRef} 0 R >> /ProcSet [/PDF /ImageB /ImageC] >> /Contents {contentRef} 0 R >>");
        pageObjects.Add(pageRef);
    }

    /// <summary>Writes the page tree, catalog, info, cross reference table and trailer.</summary>
    public void Finish()
    {
        if (pageObjects.Count == 0)
        {
            throw new InvalidOperationException("A PDF needs at least one page.");
        }

        string kids = string.Join(" ", pageObjects.Select(p => $"{p} 0 R"));
        WriteObject(2, $"<< /Type /Pages /Kids [{kids}] /Count {pageObjects.Count} >>");
        WriteObject(1, "<< /Type /Catalog /Pages 2 0 R >>");
        string title = options.Title is null ? string.Empty : $" /Title {PdfString(options.Title)}";
        string date = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        WriteObject(3, $"<< /Producer (ImageSharpClone TiffPdfConverter){title} /CreationDate (D:{date}Z) >>");

        long xref = position;
        var sb = new StringBuilder();
        sb.Append("xref\n0 ").Append(offsets.Count).Append('\n');
        sb.Append("0000000000 65535 f \n");
        for (int i = 1; i < offsets.Count; i++)
        {
            sb.Append(offsets[i].ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        }

        sb.Append("trailer\n<< /Size ").Append(offsets.Count).Append(" /Root 1 0 R /Info 3 0 R >>\n");
        sb.Append("startxref\n").Append(xref).Append("\n%%EOF\n");
        WriteRaw(sb.ToString());
        output.Flush();
    }

    private int WriteObject(string body)
    {
        offsets.Add(0);
        int num = offsets.Count - 1;
        WriteObject(num, body);
        return num;
    }

    private void WriteObject(int num, string body)
    {
        offsets[num] = position;
        WriteRaw($"{num} 0 obj\n{body}\nendobj\n");
    }

    private int WriteStreamObject(string dictEntries, byte[] data)
    {
        offsets.Add(position);
        int num = offsets.Count - 1;
        WriteRaw($"{num} 0 obj\n<< {dictEntries} /Length {data.Length} >>\nstream\n");
        output.Write(data);
        position += data.Length;
        WriteRaw("\nendstream\nendobj\n");
        return num;
    }

    private void WriteRaw(string s)
    {
        byte[] b = Encoding.Latin1.GetBytes(s);
        output.Write(b);
        position += b.Length;
    }

    private static byte[] Deflate(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            z.Write(data);
        }

        return ms.ToArray();
    }

    private static string Num(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);

    private static string PdfString(string s) =>
        "(" + s.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)") + ")";
}
