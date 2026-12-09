using ImageSharpClone;
using ImageSharpClone.Formats;
using ImageSharpClone.Formats.Bmp;
using ImageSharpClone.Formats.Gif;
using ImageSharpClone.Formats.Jpeg;
using ImageSharpClone.Formats.Pbm;
using ImageSharpClone.Formats.Png;
using ImageSharpClone.Formats.Qoi;
using ImageSharpClone.Formats.Tga;
using ImageSharpClone.Formats.Tiff;
using ImageSharpClone.PixelFormats;
using ImageSharpClone.Processing;

namespace ImageSharpClone.Tests;

public class EncoderRoundTripTests
{
    public static TheoryData<string, IImageEncoder> LosslessEncoders => new()
    {
        { "png-auto", new PngEncoder() },
        { "png-none-filter", new PngEncoder { FilterMethod = PngFilterMethod.None, CompressionLevel = 0 } },
        { "png-paeth", new PngEncoder { FilterMethod = PngFilterMethod.Paeth } },
        { "png-16", new PngEncoder { BitDepth = PngBitDepth.Bit16 } },
        { "bmp32", new BmpEncoder { BitsPerPixel = BmpBitsPerPixel.Pixel32 } },
        { "tga-rle", new TgaEncoder { Compression = TgaCompression.RunLength } },
        { "tga-raw", new TgaEncoder { Compression = TgaCompression.None } },
        { "qoi", new QoiEncoder() },
        { "tiff-lzw", new TiffEncoder { Compression = TiffCompression.Lzw } },
        { "tiff-lzw-nopred", new TiffEncoder { Compression = TiffCompression.Lzw, Predictor = TiffPredictor.None } },
        { "tiff-deflate", new TiffEncoder { Compression = TiffCompression.Deflate } },
        { "tiff-packbits", new TiffEncoder { Compression = TiffCompression.PackBits } },
        { "tiff-none", new TiffEncoder { Compression = TiffCompression.None } },
        { "tiff-64", new TiffEncoder { BitsPerPixel = TiffBitsPerPixel.Bit64 } },
    };

    [Theory]
    [MemberData(nameof(LosslessEncoders))]
    public void LosslessRoundTripIsExact(string name, IImageEncoder encoder)
    {
        using Image<Rgba32> source = TestUtils.CreatePattern(67, 45);
        using var ms = new MemoryStream();
        source.Save(ms, encoder);
        ms.Position = 0;
        using Image<Rgba32> decoded = Image.Load<Rgba32>(ms);

        (int max, _) = TestUtils.Compare(source, decoded);
        Assert.True(max == 0, $"{name}: max difference {max}");
    }

    [Theory]
    [InlineData(BmpBitsPerPixel.Pixel24)]
    [InlineData(BmpBitsPerPixel.Pixel8)]
    public void BmpOpaqueRoundTrip(BmpBitsPerPixel bpp)
    {
        using Image<Rgba32> source = TestUtils.CreatePattern(33, 21, alpha: false);
        using var ms = new MemoryStream();
        source.SaveAsBmp(ms, new BmpEncoder { BitsPerPixel = bpp, Quantizer = new OctreeQuantizer(new QuantizerOptions { Dither = null }) });
        ms.Position = 0;
        using Image<Rgba32> decoded = Image.Load<Rgba32>(ms);
        (int max, double mean) = TestUtils.Compare(source, decoded);
        if (bpp == BmpBitsPerPixel.Pixel24)
        {
            Assert.Equal(0, max);
        }
        else
        {
            Assert.True(mean < 10, $"mean {mean}");
        }
    }

    [Fact]
    public void PaletteFormatsAreExactForFewColors()
    {
        // 16 colors + transparency fits any palette exactly.
        using var source = new Image<Rgba32>(40, 30);
        for (int y = 0; y < 30; y++)
        {
            for (int x = 0; x < 40; x++)
            {
                source[x, y] = x < 4 ? new Rgba32(0, 0, 0, 0) : new Rgba32((byte)((x / 10) * 80), (byte)((y / 10) * 100), 200, 255);
            }
        }

        foreach (IImageEncoder enc in new IImageEncoder[] { new GifEncoder(), new PngEncoder { ColorType = PngColorType.Palette } })
        {
            using var ms = new MemoryStream();
            source.Save(ms, enc);
            ms.Position = 0;
            using Image<Rgba32> decoded = Image.Load<Rgba32>(ms);
            (int max, _) = TestUtils.Compare(source, decoded);
            Assert.True(max == 0, $"{enc.GetType().Name}: {max}");
        }
    }

    [Theory]
    [InlineData(JpegEncodingColor.YCbCrRatio420, 90, 32)]
    [InlineData(JpegEncodingColor.YCbCrRatio422, 90, 32)]
    [InlineData(JpegEncodingColor.YCbCrRatio444, 95, 36)]
    [InlineData(JpegEncodingColor.Luminance, 90, 34)]
    public void JpegRoundTripHasHighPsnr(JpegEncodingColor color, int quality, double minPsnr)
    {
        using Image<Rgba32> source = TestUtils.CreatePattern(97, 75, alpha: false);
        if (color == JpegEncodingColor.Luminance)
        {
            source.Mutate(x => x.Grayscale());
        }

        using var ms = new MemoryStream();
        source.SaveAsJpeg(ms, new JpegEncoder { Quality = quality, ColorType = color });
        ms.Position = 0;
        using Image<Rgba32> decoded = Image.Load<Rgba32>(ms);

        double psnr = Psnr(TestUtils.GetPixels(source), TestUtils.GetPixels(decoded));
        Assert.True(psnr >= minPsnr, $"PSNR {psnr:F1} dB");
        Assert.InRange(decoded.Metadata.GetFormatMetadata<JpegMetadata>().Quality, quality - 3, quality + 3);
    }

    [Fact]
    public void JpegQualityAffectsSize()
    {
        using Image<Rgba32> source = TestUtils.CreatePattern(128, 128, alpha: false);
        long Size(int q)
        {
            using var ms = new MemoryStream();
            source.SaveAsJpeg(ms, new JpegEncoder { Quality = q });
            return ms.Length;
        }

        Assert.True(Size(20) < Size(60));
        Assert.True(Size(60) < Size(98));
    }

    [Fact]
    public void AnimatedGifRoundTripKeepsFramesAndTiming()
    {
        using Image<Rgba32> image = TestUtils.CreatePattern(32, 32, alpha: false);
        foreach (Color c in new[] { Color.Red, Color.Lime, Color.Blue })
        {
            using var frame = new Image<Rgba32>(32, 32, c.ToPixel<Rgba32>());
            image.Frames.AddFrame(frame.Frames.RootFrame).Metadata.GetFormatMetadata<GifFrameMetadata>().FrameDelay = 25;
        }

        image.Metadata.GetGifMetadata().RepeatCount = 3;
        using var ms = new MemoryStream();
        image.SaveAsGif(ms);
        ms.Position = 0;
        using Image<Rgba32> decoded = Image.Load<Rgba32>(ms);

        Assert.Equal(4, decoded.Frames.Count);
        Assert.Equal(3, decoded.Metadata.GetGifMetadata().RepeatCount);
        Assert.Equal(25, decoded.Frames[2].Metadata.GetGifMetadata().FrameDelay);
        Assert.Equal(new Rgba32(0, 255, 0), decoded.Frames[2][5, 5]);
    }

    [Fact]
    public void MultiPageTiffRoundTrip()
    {
        using var image = new Image<Rgba32>(20, 10, new Rgba32(10, 20, 30));
        image.Frames.CreateFrame(new Rgba32(200, 100, 50));
        using var ms = new MemoryStream();
        image.SaveAsTiff(ms);
        ms.Position = 0;
        using Image<Rgba32> decoded = Image.Load<Rgba32>(ms);
        Assert.Equal(2, decoded.Frames.Count);
        Assert.Equal(new Rgba32(200, 100, 50, 255), decoded.Frames[1][3, 3]);
    }

    [Theory]
    [InlineData(PbmColorType.Rgb, PbmEncoding.Binary)]
    [InlineData(PbmColorType.Rgb, PbmEncoding.Plain)]
    [InlineData(PbmColorType.Grayscale, PbmEncoding.Binary)]
    [InlineData(PbmColorType.BlackAndWhite, PbmEncoding.Binary)]
    [InlineData(PbmColorType.BlackAndWhite, PbmEncoding.Plain)]
    public void PbmRoundTrip(PbmColorType type, PbmEncoding encoding)
    {
        using Image<Rgba32> source = TestUtils.CreatePattern(19, 13, alpha: false);
        if (type == PbmColorType.BlackAndWhite)
        {
            source.Mutate(x => x.BinaryThreshold(0.5f));
        }
        else if (type == PbmColorType.Grayscale)
        {
            source.Mutate(x => x.Grayscale());
        }

        using var ms = new MemoryStream();
        source.SaveAsPbm(ms, new PbmEncoder { ColorType = type, Encoding = encoding });
        ms.Position = 0;
        using Image<Rgba32> decoded = Image.Load<Rgba32>(ms);
        (int max, _) = TestUtils.Compare(source, decoded);
        Assert.True(max <= 1, $"max {max}");
    }

    [Fact]
    public void HighPrecisionPngKeeps16Bits()
    {
        using var image = new Image<Rgba64>(4, 1);
        image[0, 0] = new Rgba64(1, 2, 65534, 12345);
        image[3, 0] = new Rgba64(40000, 50000, 60000, 65535);
        using var ms = new MemoryStream();
        image.SaveAsPng(ms);
        ms.Position = 0;
        using Image<Rgba64> decoded = Image.Load<Rgba64>(ms);
        Assert.Equal(image[0, 0], decoded[0, 0]);
        Assert.Equal(image[3, 0], decoded[3, 0]);
    }

    [Fact]
    public void SaveByExtensionAndDetectFormat()
    {
        string dir = Path.Combine(Path.GetTempPath(), "isc-" + Guid.NewGuid().ToString("N"));
        using Image<Rgba32> image = TestUtils.CreatePattern(16, 16);
        foreach (string ext in new[] { "png", "jpg", "gif", "bmp", "tif", "tga", "qoi", "ppm" })
        {
            string path = Path.Combine(dir, "out." + ext);
            image.Save(path);
            IImageFormat format = Image.DetectFormat(path);
            Assert.Contains(ext, format.FileExtensions);
            using Image loaded = Image.Load(path);
            Assert.Equal(image.Size, loaded.Size);
        }

        Directory.Delete(dir, true);
    }

    [Fact]
    public void LoadingGarbageThrowsUnknownFormat()
    {
        Assert.Throws<UnknownImageFormatException>(() => Image.Load(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }));
    }

    [Fact]
    public void TruncatedPngThrowsOrDecodesPartially()
    {
        using Image<Rgba32> image = TestUtils.CreatePattern(50, 50);
        using var ms = new MemoryStream();
        image.SaveAsPng(ms);
        byte[] truncated = ms.ToArray()[..(int)(ms.Length / 2)];
        try
        {
            using Image<Rgba32> partial = Image.Load<Rgba32>(truncated);
            Assert.Equal(50, partial.Width);
        }
        catch (InvalidImageContentException)
        {
            // acceptable
        }
    }

    private static double Psnr(Rgba32[] a, Rgba32[] b)
    {
        double mse = 0;
        for (int i = 0; i < a.Length; i++)
        {
            mse += Math.Pow(a[i].R - b[i].R, 2) + Math.Pow(a[i].G - b[i].G, 2) + Math.Pow(a[i].B - b[i].B, 2);
        }

        mse /= a.Length * 3;
        return mse == 0 ? 99 : 10 * Math.Log10(255 * 255 / mse);
    }
}
