using ImageSharpClone;
using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;
using TiffPdfConverter.Pdf;

namespace ImageSharpClone.Tests;

/// <summary>Tests for the TIFF &lt;-&gt; PDF sample (from-scratch PDF writer, parser and image extractor).</summary>
public class PdfConverterTests
{
    private static List<ExtractedPage> Extract(byte[] pdf, out List<string> warnings)
    {
        var extractor = new PdfImageExtractor(PdfDocument.Open(pdf));
        List<ExtractedPage> pages = extractor.ExtractPages();
        warnings = extractor.Warnings;
        return pages;
    }

    private static byte[] WritePdf(Image<Rgba32> image, PdfWriterOptions? options = null)
    {
        using var ms = new MemoryStream();
        var writer = new PdfImageWriter(ms, options);
        writer.AddImage(image);
        writer.Finish();
        return ms.ToArray();
    }

    [Fact]
    public void Writer_RoundTrip_RgbGrayBilevelAlpha_IsLossless()
    {
        using Image<Rgba32> doc = TestUtils.CreatePattern(64, 48, alpha: true);
        ImageFrame<Rgba32> gray = doc.Frames.CreateFrame();
        ImageFrame<Rgba32> bw = doc.Frames.CreateFrame();
        for (int y = 0; y < 48; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                byte v = (byte)(x * 4);
                gray.DangerousGetPixelRowSpan(y)[x] = new Rgba32(v, v, v);
                bw.DangerousGetPixelRowSpan(y)[x] = (x ^ y) % 3 == 0 ? new Rgba32(0, 0, 0) : new Rgba32(255, 255, 255);
            }
        }

        doc.Metadata.HorizontalResolution = 300;
        doc.Metadata.VerticalResolution = 300;
        doc.Metadata.ResolutionUnits = PixelResolutionUnit.PixelsPerInch;

        byte[] pdf = WritePdf(doc);
        List<ExtractedPage> pages = Extract(pdf, out List<string> warnings);

        Assert.Empty(warnings);
        Assert.Equal(3, pages.Count);
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(300, pages[i].DpiX, 1);
            Rgba32[] expected = new Rgba32[64 * 48];
            doc.Frames[i].CopyPixelDataTo(expected);
            Assert.Equal((0, 0.0), TestUtils.Compare(expected, TestUtils.GetPixels(pages[i].Image)));
        }

        Assert.Contains("RGB 8bpc", pages[0].Description);
        Assert.Contains("+alpha", pages[0].Description);
        Assert.Contains("Gray 8bpc", pages[1].Description);
        Assert.Contains("Gray 1bpc", pages[2].Description);
    }

    [Fact]
    public void Writer_Jpeg_IsCloseAndSmaller()
    {
        using Image<Rgba32> image = TestUtils.CreatePattern(128, 96, alpha: false);
        byte[] flate = WritePdf(image);
        byte[] jpeg = WritePdf(image, new PdfWriterOptions { Compression = PdfImageCompression.Jpeg, JpegQuality = 90 });

        List<ExtractedPage> pages = Extract(jpeg, out _);
        Assert.Single(pages);
        Assert.StartsWith("JPEG", pages[0].Description);
        Assert.True(TestUtils.Compare(image, pages[0].Image).Mean < 4);
        Assert.True(jpeg.Length < flate.Length);
    }

    [Fact]
    public void Writer_PageSize_FollowsResolution()
    {
        using var image = new Image<Rgba32>(300, 150);
        image.Metadata.HorizontalResolution = 150;
        image.Metadata.VerticalResolution = 150;
        image.Metadata.ResolutionUnits = PixelResolutionUnit.PixelsPerInch;
        PdfDocument doc = PdfDocument.Open(WritePdf(image));
        PdfPage page = Assert.Single(doc.GetPages());
        Assert.Equal(144, page.WidthPt, 3); // 300 px at 150 dpi = 2 in = 144 pt
        Assert.Equal(72, page.HeightPt, 3);
    }

    [Theory]
    [InlineData("cc_g4.pdf", "G4")]
    [InlineData("cc_g3_1d.pdf", "G3-1D")]
    [InlineData("cc_g3_2d.pdf", "G3-2D")]
    public void Ccitt_DecodesExactly(string file, string kind)
    {
        List<ExtractedPage> pages = Extract(File.ReadAllBytes(TestUtils.FixturePath("pdf/" + file)), out _);
        using Image<Rgba32> expected = Image.Load<Rgba32>(TestUtils.FixturePath("pdf/fax_ref.png"));
        ExtractedPage page = Assert.Single(pages);
        Assert.Contains(kind, page.Description);
        Assert.Equal((0, 0.0), TestUtils.Compare(expected, page.Image));
        Assert.Equal(200, page.DpiX, 1); // 1700 px drawn 612 pt wide
    }

    [Theory]
    [InlineData("objstm.pdf", "objstm_ref.png")] // PDF 1.5 object + xref streams, PNG predictor, indirect /Length
    [InlineData("im_pal.pdf", "im_pal_ref.png")] // ImageMagick, /Indexed color space
    [InlineData("im_alpha.pdf", "im_alpha_ref.png")] // ImageMagick, /SMask
    public void ThirdPartyPdfs_MatchPoppler(string file, string reference)
    {
        List<ExtractedPage> pages = Extract(File.ReadAllBytes(TestUtils.FixturePath("pdf/" + file)), out _);
        using Image<Rgba32> expected = Image.Load<Rgba32>(TestUtils.FixturePath("pdf/" + reference));
        Assert.Equal((0, 0.0), TestUtils.Compare(expected, Assert.Single(pages).Image));
    }

    [Fact]
    public void Pillow_MultiPage_JpegAndCcitt()
    {
        List<ExtractedPage> pages = Extract(File.ReadAllBytes(TestUtils.FixturePath("pdf/pil_multi.pdf")), out List<string> warnings);
        Assert.Empty(warnings);
        Assert.Equal(3, pages.Count);
        Assert.All(pages, p => Assert.Equal(200, p.DpiX, 1));
        Assert.Contains("CCITT G4", pages[2].Description);

        using var bilevel = Image.Load<Rgba32>(TestUtils.FixturePath("bilevel.tif"));
        Assert.Equal((0, 0.0), TestUtils.Compare(bilevel, pages[2].Image));
    }

    [Fact]
    public void NotAPdf_Throws() =>
        Assert.Throws<InvalidDataException>(() => PdfDocument.Open("hello"u8.ToArray()));
}
