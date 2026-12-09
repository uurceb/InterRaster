// TIFF <-> PDF converter built on ImageSharpClone, with a from-scratch PDF writer/reader (no PDF library).
//
//   dotnet run -- tiff2pdf  input.tif  output.pdf  [--jpeg [quality]] [--dpi 300]
//   dotnet run -- pdf2tiff  input.pdf  output.tif  [--compression lzw|deflate|packbits|none]
//   dotnet run                       (demo: builds a 3 page TIFF, converts it to PDF and back, compares)
using System.Diagnostics;
using ImageSharpClone;
using ImageSharpClone.Formats.Tiff;
using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;
using ImageSharpClone.Processing;
using TiffPdfConverter.Pdf;

if (args.Length == 0)
{
    return RunDemo();
}

try
{
    switch (args[0].ToLowerInvariant())
    {
        case "tiff2pdf" when args.Length >= 3:
            TiffToPdf(args[1], args[2], ParseWriterOptions(args.Skip(3).ToArray(), Path.GetFileNameWithoutExtension(args[1])));
            return 0;
        case "pdf2tiff" when args.Length >= 3:
            PdfToTiff(args[1], args[2], ParseCompression(args.Skip(3).ToArray()));
            return 0;
        default:
            PrintUsage();
            return 1;
    }
}
catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or ImageProcessingException)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 2;
}

static void TiffToPdf(string input, string output, PdfWriterOptions options)
{
    var sw = Stopwatch.StartNew();
    using Image<Rgba32> tiff = Image.Load<Rgba32>(input);
    using (FileStream fs = File.Create(output))
    {
        var writer = new PdfImageWriter(fs, options);
        writer.AddImage(tiff);
        writer.Finish();
    }

    (double dx, double dy) = tiff.Metadata.GetResolutionInPpi();
    Console.WriteLine($"TIFF -> PDF  {input} ({tiff.Frames.Count} page(s), {tiff.Width}x{tiff.Height}, {dx:0.#} dpi)");
    Console.WriteLine($"             {output} ({new FileInfo(output).Length / 1024.0:0.0} KB, {options.Compression}) in {sw.ElapsedMilliseconds} ms");
}

static void PdfToTiff(string input, string output, TiffCompression compression)
{
    var sw = Stopwatch.StartNew();
    PdfDocument doc = PdfDocument.Open(input);
    var extractor = new PdfImageExtractor(doc);
    List<ExtractedPage> pages = extractor.ExtractPages();
    foreach (string warning in extractor.Warnings)
    {
        Console.WriteLine($"  ! {warning}");
    }

    if (pages.Count == 0)
    {
        throw new InvalidDataException("No page with a raster image was found.");
    }

    var encoder = new TiffEncoder { Compression = compression };
    var written = new List<string>();

    // A TIFF image here holds frames of one size, so pages are grouped into runs of equal size.
    bool sameSize = pages.All(p => p.Image.Width == pages[0].Image.Width && p.Image.Height == pages[0].Image.Height);
    if (sameSize)
    {
        using Image<Rgba32> multi = pages[0].Image.Clone();
        for (int i = 1; i < pages.Count; i++)
        {
            multi.Frames.AddFrame(pages[i].Image.Frames.RootFrame);
        }

        multi.Save(output, encoder);
        written.Add(output);
    }
    else
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(output))!;
        string stem = Path.GetFileNameWithoutExtension(output);
        string ext = Path.GetExtension(output);
        foreach (ExtractedPage page in pages)
        {
            string path = Path.Combine(dir, $"{stem}-p{page.PageNumber}{ext}");
            page.Image.Save(path, encoder);
            written.Add(path);
        }

        Console.WriteLine("  ! pages differ in size: one TIFF per page");
    }

    Console.WriteLine($"PDF -> TIFF  {input} ({doc.GetPages().Count} page(s))");
    foreach (ExtractedPage p in pages)
    {
        Console.WriteLine($"   page {p.PageNumber}: {p.Description}, {p.DpiX:0.#} dpi");
        p.Image.Dispose();
    }

    foreach (string path in written)
    {
        Console.WriteLine($"             {path} ({new FileInfo(path).Length / 1024.0:0.0} KB, {compression}) in {sw.ElapsedMilliseconds} ms");
    }
}

static PdfWriterOptions ParseWriterOptions(string[] opts, string title)
{
    var compression = PdfImageCompression.Flate;
    int quality = 85;
    double dpi = 72;
    for (int i = 0; i < opts.Length; i++)
    {
        switch (opts[i])
        {
            case "--jpeg":
                compression = PdfImageCompression.Jpeg;
                if (i + 1 < opts.Length && int.TryParse(opts[i + 1], out int q))
                {
                    quality = q;
                    i++;
                }

                break;
            case "--dpi" when i + 1 < opts.Length:
                dpi = double.Parse(opts[++i], System.Globalization.CultureInfo.InvariantCulture);
                break;
        }
    }

    return new PdfWriterOptions { Compression = compression, JpegQuality = quality, FallbackDpi = dpi, Title = title };
}

static TiffCompression ParseCompression(string[] opts)
{
    int i = Array.IndexOf(opts, "--compression");
    string value = i >= 0 && i + 1 < opts.Length ? opts[i + 1].ToLowerInvariant() : "lzw";
    return value switch
    {
        "none" => TiffCompression.None,
        "deflate" or "zip" => TiffCompression.Deflate,
        "packbits" => TiffCompression.PackBits,
        _ => TiffCompression.Lzw,
    };
}

static void PrintUsage()
{
    Console.WriteLine("""
        TiffPdfConverter
          tiff2pdf <input.tif> <output.pdf> [--jpeg [quality]] [--dpi <fallback dpi>]
          pdf2tiff <input.pdf> <output.tif> [--compression lzw|deflate|packbits|none]
          (no arguments: round-trip demo)
        """);
}

static int RunDemo()
{
    string outDir = Path.Combine(AppContext.BaseDirectory, "output");
    Directory.CreateDirectory(outDir);
    string tif = Path.Combine(outDir, "demo.tif");
    string pdf = Path.Combine(outDir, "demo.pdf");
    string pdfJpeg = Path.Combine(outDir, "demo-jpeg.pdf");
    string back = Path.Combine(outDir, "demo-roundtrip.tif");

    // 1) A three page, 150 dpi TIFF: color gradient, gray ramp, black & white "fax".
    const int W = 600, H = 800;
    using (var doc = new Image<Rgba32>(W, H))
    {
        doc.ProcessPixelRows(a =>
        {
            for (int y = 0; y < H; y++)
            {
                Span<Rgba32> row = a.GetRowSpan(y);
                for (int x = 0; x < W; x++)
                {
                    row[x] = new Rgba32((byte)(x * 255 / W), (byte)(y * 255 / H), (byte)(255 - (x * 255 / W)));
                }
            }
        });

        ImageFrame<Rgba32> gray = doc.Frames.CreateFrame();
        ImageFrame<Rgba32> fax = doc.Frames.CreateFrame();
        for (int y = 0; y < H; y++)
        {
            Span<Rgba32> g = gray.DangerousGetPixelRowSpan(y);
            Span<Rgba32> f = fax.DangerousGetPixelRowSpan(y);
            for (int x = 0; x < W; x++)
            {
                byte v = (byte)((x + y) * 255 / (W + H));
                g[x] = new Rgba32(v, v, v);
                bool ink = ((x / 40) + (y / 40)) % 2 == 0 || (y > 380 && y < 420);
                f[x] = ink ? new Rgba32(0, 0, 0) : new Rgba32(255, 255, 255);
            }
        }

        doc.Metadata.HorizontalResolution = 150;
        doc.Metadata.VerticalResolution = 150;
        doc.Metadata.ResolutionUnits = PixelResolutionUnit.PixelsPerInch;
        doc.Save(tif, new TiffEncoder { Compression = TiffCompression.Lzw });
    }

    Console.WriteLine("=== 1) TIFF -> PDF (lossless Flate) ===");
    TiffToPdf(tif, pdf, new PdfWriterOptions { Title = "demo" });
    Console.WriteLine("=== 2) TIFF -> PDF (JPEG q85) ===");
    TiffToPdf(tif, pdfJpeg, new PdfWriterOptions { Compression = PdfImageCompression.Jpeg, Title = "demo" });
    Console.WriteLine("=== 3) PDF -> TIFF ===");
    PdfToTiff(pdf, back, TiffCompression.Lzw);

    // 4) Lossless round trip must be pixel exact.
    using Image<Rgba32> a = Image.Load<Rgba32>(tif);
    using Image<Rgba32> b = Image.Load<Rgba32>(back);
    bool identical = a.Frames.Count == b.Frames.Count;
    for (int i = 0; identical && i < a.Frames.Count; i++)
    {
        for (int y = 0; identical && y < a.Height; y++)
        {
            identical = a.Frames[i].DangerousGetPixelRowSpan(y).SequenceEqual(b.Frames[i].DangerousGetPixelRowSpan(y));
        }
    }

    (double dx, _) = b.Metadata.GetResolutionInPpi();
    Console.WriteLine($"=== 4) round trip: {(identical ? "pixel identical" : "DIFFERENT")}, {b.Frames.Count} pages, {dx} dpi ===");
    Console.WriteLine($"Output: {outDir}");
    return identical ? 0 : 3;
}
