using ImageSharpClone;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone.Tests;

/// <summary>Decodes files written by Pillow / ImageMagick and compares against Pillow's own decode.</summary>
public class DecoderReferenceTests
{
    [Theory]
    [InlineData("rgba.png", "PNG")]
    [InlineData("rgb_interlaced.png", "PNG")]
    [InlineData("palette.png", "PNG")]
    [InlineData("gray.png", "PNG")]
    [InlineData("bilevel.png", "PNG")]
    [InlineData("gray_alpha.png", "PNG")]
    [InlineData("gray16.png", "PNG")]
    [InlineData("static.gif", "GIF")]
    [InlineData("animated.gif", "GIF")]
    [InlineData("rgb24.bmp", "BMP")]
    [InlineData("pal8.bmp", "BMP")]
    [InlineData("mono.bmp", "BMP")]
    [InlineData("rgba32.bmp", "BMP")]
    [InlineData("none.tif", "TIFF")]
    [InlineData("lzw.tif", "TIFF")]
    [InlineData("deflate_rgba.tif", "TIFF")]
    [InlineData("packbits.tif", "TIFF")]
    [InlineData("gray.tif", "TIFF")]
    [InlineData("palette.tif", "TIFF")]
    [InlineData("bilevel.tif", "TIFF")]
    [InlineData("tiled.tif", "TIFF")]
    [InlineData("planar.tif", "TIFF")]
    [InlineData("rgba.tga", "TGA")]
    [InlineData("rle.tga", "TGA")]
    [InlineData("rgb.ppm", "PBM")]
    [InlineData("gray.pgm", "PBM")]
    [InlineData("rgba.qoi", "QOI")]
    public void LosslessFormatsMatchReferenceExactly(string file, string format)
    {
        using Image<Rgba32> image = Image.Load<Rgba32>(TestUtils.FixturePath(file));
        (int w, int h, Rgba32[] expected) = TestUtils.LoadReference(file);

        Assert.Equal(format, image.Metadata.DecodedImageFormat?.Name);
        Assert.Equal(w, image.Width);
        Assert.Equal(h, image.Height);

        (int max, _) = TestUtils.Compare(TestUtils.GetPixels(image), expected);

        // 16 bit gray: Pillow truncates to 8 bit (>> 8) while we round; allow 1.
        Assert.True(max <= (file == "gray16.png" ? 1 : 0), $"{file}: max channel difference {max}");
    }

    [Theory]
    [InlineData("baseline420.jpg", 3.0)]
    [InlineData("baseline444.jpg", 1.5)]
    [InlineData("progressive.jpg", 3.0)]
    [InlineData("restart.jpg", 3.0)]
    [InlineData("gray.jpg", 1.5)]
    [InlineData("cmyk.jpg", 3.0)]
    public void JpegMatchesReferenceClosely(string file, double maxMean)
    {
        using Image<Rgba32> image = Image.Load<Rgba32>(TestUtils.FixturePath(file));
        (int w, int h, Rgba32[] expected) = TestUtils.LoadReference(file);
        Assert.Equal(w, image.Width);
        Assert.Equal(h, image.Height);

        (int _, double mean) = TestUtils.Compare(TestUtils.GetPixels(image), expected);
        Assert.True(mean <= maxMean, $"{file}: mean channel difference {mean:F2}");
    }

    [Fact]
    public void AnimatedGifDecodesAllFrames()
    {
        using Image<Rgba32> image = Image.Load<Rgba32>(TestUtils.FixturePath("animated.gif"));
        Assert.Equal(4, image.Frames.Count);
        Assert.Equal(8, image.Frames[1].Metadata.GetFormatMetadata<Formats.Gif.GifFrameMetadata>().FrameDelay);
    }

    [Theory]
    [InlineData("rgba.png", 61, 47)]
    [InlineData("progressive.jpg", 61, 47)]
    [InlineData("lzw.tif", 61, 47)]
    [InlineData("animated.gif", 61, 47)]
    public void IdentifyReadsHeaderOnly(string file, int w, int h)
    {
        Formats.ImageInfo info = Image.Identify(TestUtils.FixturePath(file));
        Assert.Equal(w, info.Width);
        Assert.Equal(h, info.Height);
        Assert.NotNull(info.Format);
    }
}
