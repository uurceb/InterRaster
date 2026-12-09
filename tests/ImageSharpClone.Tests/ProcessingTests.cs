using System.Numerics;
using ImageSharpClone;
using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;
using ImageSharpClone.Processing;

namespace ImageSharpClone.Tests;

public class ProcessingTests
{
    private static Image<Rgba32> Numbered(int w, int h)
    {
        var img = new Image<Rgba32>(w, h);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                img[x, y] = new Rgba32((byte)x, (byte)y, 0, 255);
            }
        }

        return img;
    }

    [Theory]
    [InlineData(100, 50)]
    [InlineData(13, 77)]
    [InlineData(400, 300)]
    public void ResizeProducesRequestedSize(int w, int h)
    {
        using Image<Rgba32> img = TestUtils.CreatePattern(64, 48);
        img.Mutate(x => x.Resize(w, h));
        Assert.Equal(new Size(w, h), img.Size);
    }

    [Fact]
    public void ResizeWithZeroKeepsAspectRatio()
    {
        using Image<Rgba32> img = TestUtils.CreatePattern(200, 100);
        img.Mutate(x => x.Resize(50, 0));
        Assert.Equal(new Size(50, 25), img.Size);
    }

    [Theory]
    [InlineData(ResizeMode.Max, 100, 100, 100, 50)]
    [InlineData(ResizeMode.Crop, 100, 100, 100, 100)]
    [InlineData(ResizeMode.Pad, 100, 100, 100, 100)]
    [InlineData(ResizeMode.Stretch, 30, 90, 30, 90)]
    [InlineData(ResizeMode.Min, 400, 400, 200, 100)]
    [InlineData(ResizeMode.BoxPad, 300, 300, 300, 300)]
    public void ResizeModes(ResizeMode mode, int tw, int th, int ew, int eh)
    {
        using Image<Rgba32> img = TestUtils.CreatePattern(200, 100);
        img.Mutate(x => x.Resize(new ResizeOptions { Size = new Size(tw, th), Mode = mode }));
        Assert.Equal(new Size(ew, eh), img.Size);
    }

    [Fact]
    public void PadModeFillsBorders()
    {
        using var img = new Image<Rgba32>(100, 50, new Rgba32(255, 0, 0));
        img.Mutate(x => x.Resize(new ResizeOptions { Size = new Size(100, 100), Mode = ResizeMode.Pad, PadColor = Color.Blue }));
        Assert.Equal(new Rgba32(0, 0, 255), img[50, 5]);
        Assert.Equal(new Rgba32(255, 0, 0), img[50, 50]);
    }

    [Theory]
    [MemberData(nameof(AllResamplers))]
    public void ResizingASolidColorKeepsTheColor(string name, IResampler sampler)
    {
        var c = new Rgba32(10, 200, 77, 255);
        using var img = new Image<Rgba32>(37, 29, c);
        img.Mutate(x => x.Resize(71, 13, sampler));
        foreach (Rgba32 p in TestUtils.GetPixels(img))
        {
            Assert.True(Math.Abs(p.G - c.G) <= 1 && Math.Abs(p.R - c.R) <= 1, $"{name}: {p}");
        }
    }

    public static TheoryData<string, IResampler> AllResamplers => new()
    {
        { "nearest", KnownResamplers.NearestNeighbor },
        { "box", KnownResamplers.Box },
        { "triangle", KnownResamplers.Triangle },
        { "bicubic", KnownResamplers.Bicubic },
        { "mitchell", KnownResamplers.MitchellNetravali },
        { "spline", KnownResamplers.Spline },
        { "lanczos3", KnownResamplers.Lanczos3 },
        { "lanczos8", KnownResamplers.Lanczos8 },
        { "welch", KnownResamplers.Welch },
    };

    [Fact]
    public void CropCopiesTheRegion()
    {
        using Image<Rgba32> img = Numbered(10, 10);
        img.Mutate(x => x.Crop(new Rectangle(2, 3, 4, 5)));
        Assert.Equal(new Size(4, 5), img.Size);
        Assert.Equal(new Rgba32(2, 3, 0), img[0, 0]);
        Assert.Equal(new Rgba32(5, 7, 0), img[3, 4]);
    }

    [Fact]
    public void CropOutsideBoundsThrows()
    {
        using Image<Rgba32> img = Numbered(10, 10);
        Assert.Throws<ArgumentOutOfRangeException>(() => img.Mutate(x => x.Crop(new Rectangle(5, 5, 10, 10))));
    }

    [Fact]
    public void Rotate90MovesPixelsClockwise()
    {
        using Image<Rgba32> img = Numbered(4, 3);
        img.Mutate(x => x.Rotate(RotateMode.Rotate90));
        Assert.Equal(new Size(3, 4), img.Size);

        // top-left goes to top-right
        Assert.Equal(new Rgba32(0, 0, 0), img[2, 0]);

        // bottom-left goes to top-left
        Assert.Equal(new Rgba32(0, 2, 0), img[0, 0]);
    }

    [Fact]
    public void RotateByDegreesMultipleOf90IsLossless()
    {
        using Image<Rgba32> img = TestUtils.CreatePattern(31, 17);
        using Image<Rgba32> a = img.Clone(x => x.Rotate(270));
        using Image<Rgba32> b = img.Clone(x => x.Rotate(RotateMode.Rotate270));
        Assert.Equal(0, TestUtils.Compare(a, b).Max);

        using Image<Rgba32> full = img.Clone(x => x.Rotate(90).Rotate(90).Rotate(180));
        Assert.Equal(0, TestUtils.Compare(img, full).Max);
    }

    [Fact]
    public void ArbitraryRotationEnlargesCanvas()
    {
        using var img = new Image<Rgba32>(100, 50, new Rgba32(255, 255, 255));
        img.Mutate(x => x.Rotate(45));
        Assert.InRange(img.Width, 105, 108);
        Assert.InRange(img.Height, 105, 108);
        Assert.Equal(0, img[0, 0].A); // corners are transparent
        Assert.Equal(255, img[img.Width / 2, img.Height / 2].A);
    }

    [Fact]
    public void FlipHorizontalAndVertical()
    {
        using Image<Rgba32> img = Numbered(5, 4);
        img.Mutate(x => x.Flip(FlipMode.Horizontal));
        Assert.Equal(new Rgba32(4, 0, 0), img[0, 0]);
        img.Mutate(x => x.Flip(FlipMode.Vertical));
        Assert.Equal(new Rgba32(4, 3, 0), img[0, 0]);
    }

    [Theory]
    [InlineData(ExifOrientationMode.RightTop, 3, 4)]
    [InlineData(ExifOrientationMode.BottomRight, 4, 3)]
    [InlineData(ExifOrientationMode.LeftBottom, 3, 4)]
    [InlineData(ExifOrientationMode.TopRight, 4, 3)]
    public void AutoOrientAppliesExifOrientation(ExifOrientationMode mode, int w, int h)
    {
        using Image<Rgba32> img = Numbered(4, 3);
        img.Metadata.Orientation = mode;
        img.Mutate(x => x.AutoOrient());
        Assert.Equal(new Size(w, h), img.Size);
        Assert.Equal(ExifOrientationMode.TopLeft, img.Metadata.Orientation);
    }

    [Fact]
    public void GrayscaleMakesChannelsEqual()
    {
        using Image<Rgba32> img = TestUtils.CreatePattern(20, 20, alpha: false);
        img.Mutate(x => x.Grayscale());
        foreach (Rgba32 p in TestUtils.GetPixels(img))
        {
            Assert.True(Math.Abs(p.R - p.G) <= 1 && Math.Abs(p.G - p.B) <= 1, p.ToString());
        }
    }

    [Fact]
    public void InvertTwiceIsIdentity()
    {
        using Image<Rgba32> img = TestUtils.CreatePattern(20, 20);
        using Image<Rgba32> twice = img.Clone(x => x.Invert().Invert());
        Assert.Equal(0, TestUtils.Compare(img, twice).Max);
        using Image<Rgba32> once = img.Clone(x => x.Invert());
        Assert.Equal((byte)(255 - img[3, 3].R), once[3, 3].R);
    }

    [Fact]
    public void FiltersWithNeutralAmountsAreNoOps()
    {
        using Image<Rgba32> img = TestUtils.CreatePattern(24, 24);
        using Image<Rgba32> result = img.Clone(x => x.Brightness(1).Contrast(1).Saturate(1).Hue(0).Lightness(1).Opacity(1).Sepia(0));
        Assert.True(TestUtils.Compare(img, result).Max <= 1);
    }

    [Fact]
    public void ColorMatrixCompositionMatchesSequentialApplication()
    {
        ColorMatrix a = KnownFilterMatrices.CreateHueFilter(40);
        ColorMatrix b = KnownFilterMatrices.CreateContrastFilter(1.3f);
        var v = new Vector4(0.2f, 0.5f, 0.7f, 1);
        Vector4 seq = b.Transform(a.Transform(v));
        Vector4 composed = (a * b).Transform(v);
        Assert.True(Vector4.Distance(seq, composed) < 1e-5f);
    }

    [Fact]
    public void BlurOfSolidColorIsUnchanged()
    {
        var c = new Rgba32(30, 60, 90, 200);
        using var img = new Image<Rgba32>(30, 20, c);
        img.Mutate(x => x.GaussianBlur(2).BoxBlur(3).MedianBlur(1));
        Assert.All(TestUtils.GetPixels(img), p => Assert.True(Math.Abs(p.R - c.R) <= 1 && Math.Abs(p.A - c.A) <= 1));
    }

    [Fact]
    public void BlurSmoothsAHardEdge()
    {
        using var img = new Image<Rgba32>(20, 5, new Rgba32(0, 0, 0));
        img.Mutate(x => x.Fill(Color.White, new Rectangle(10, 0, 10, 5)).GaussianBlur(2));
        Assert.InRange(img[9, 2].R, 60, 200);
        Assert.InRange(img[10, 2].R, 60, 200);
        Assert.True(img[0, 2].R < 10 && img[19, 2].R > 245);
    }

    [Fact]
    public void RegionProcessingOnlyTouchesTheRegion()
    {
        using Image<Rgba32> img = TestUtils.CreatePattern(40, 40, alpha: false);
        using Image<Rgba32> result = img.Clone(x => x.Invert(new Rectangle(0, 0, 20, 40)));
        Assert.Equal(img[30, 10], result[30, 10]);
        Assert.NotEqual(img[10, 10], result[10, 10]);
    }

    [Fact]
    public void EdgeDetectionFindsEdgesOnly()
    {
        using var img = new Image<Rgba32>(20, 20, new Rgba32(0, 0, 0));
        img.Mutate(x => x.Fill(Color.White, new Rectangle(10, 0, 10, 20)).DetectEdges());
        Assert.Equal(0, img[3, 10].R);
        Assert.Equal(0, img[16, 10].R);
        Assert.True(img[10, 10].R > 200);
    }

    [Fact]
    public void BinaryThresholdProducesTwoColors()
    {
        using Image<Rgba32> img = TestUtils.CreatePattern(30, 30, alpha: false);
        img.Mutate(x => x.BinaryThreshold(0.5f));
        Assert.All(TestUtils.GetPixels(img), p => Assert.True(p == new Rgba32(0, 0, 0) || p == new Rgba32(255, 255, 255)));
    }

    [Fact]
    public void QuantizeLimitsColorCount()
    {
        using Image<Rgba32> img = TestUtils.CreatePattern(64, 64, alpha: false);
        img.Mutate(x => x.Quantize(new OctreeQuantizer(new QuantizerOptions { MaxColors = 8 })));
        Assert.True(TestUtils.GetPixels(img).Distinct().Count() <= 8);
    }

    [Fact]
    public void PixelateMakesUniformBlocks()
    {
        using Image<Rgba32> img = TestUtils.CreatePattern(16, 16, alpha: false);
        img.Mutate(x => x.Pixelate(4));
        Assert.Equal(img[0, 0], img[3, 3]);
        Assert.Equal(img[4, 4], img[7, 7]);
    }

    [Fact]
    public void DrawImageBlendsWithOpacity()
    {
        using var bg = new Image<Rgba32>(10, 10, new Rgba32(0, 0, 0));
        using var fg = new Image<Rgba32>(4, 4, new Rgba32(255, 255, 255));
        bg.Mutate(x => x.DrawImage(fg, new Point(8, 8), 0.5f)); // partially outside
        Assert.InRange(bg[9, 9].R, 126, 129);
        Assert.Equal(0, bg[7, 7].R);
    }

    [Fact]
    public void BackgroundColorRemovesTransparency()
    {
        using var img = new Image<Rgba32>(4, 4, new Rgba32(0, 0, 0, 0));
        img.Mutate(x => x.BackgroundColor(Color.Red));
        Assert.Equal(new Rgba32(255, 0, 0, 255), img[1, 1]);
    }

    [Fact]
    public void ProcessingAppliesToAllFrames()
    {
        using var img = new Image<Rgba32>(8, 8, new Rgba32(255, 0, 0));
        img.Frames.CreateFrame(new Rgba32(0, 255, 0));
        img.Mutate(x => x.Resize(4, 2).Invert());
        Assert.All(img.Frames, f => Assert.Equal(new Size(4, 2), f.Size));
        Assert.Equal(new Rgba32(255, 0, 255), img.Frames[1][1, 1]);
    }

    [Fact]
    public void CloneLeavesSourceUntouched()
    {
        using Image<Rgba32> img = TestUtils.CreatePattern(20, 10);
        Rgba32 before = img[5, 5];
        using Image<Rgba32> clone = img.Clone(x => x.Resize(5, 5).Grayscale());
        Assert.Equal(new Size(20, 10), img.Size);
        Assert.Equal(before, img[5, 5]);
        Assert.Equal(new Size(5, 5), clone.Size);
    }

    [Fact]
    public void NonGenericMutateWorks()
    {
        using Image img = TestUtils.CreatePattern(20, 10);
        img.Mutate(x => x.Resize(10, 5).Flip(FlipMode.Vertical));
        Assert.Equal(new Size(10, 5), img.Size);
        using Image clone = img.Clone(x => x.Pad(20, 20));
        Assert.Equal(new Size(20, 20), clone.Size);
    }

    [Fact]
    public void ResultsAreIndependentOfParallelism()
    {
        using Image<Rgba32> img = TestUtils.CreatePattern(300, 200);
        Configuration single = Configuration.Default.Clone();
        single.MaxDegreeOfParallelism = 1;
        using Image<Rgba32> parallel = img.Clone(x => x.GaussianBlur(3).Resize(123, 77));
        using Image<Rgba32> serial = Image.LoadPixelData<Rgba32>(single, TestUtils.GetPixels(img), 300, 200);
        serial.Mutate(x => x.GaussianBlur(3).Resize(123, 77));
        Assert.Equal(0, TestUtils.Compare(parallel, serial).Max);
    }
}
