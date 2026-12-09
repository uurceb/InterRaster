using System.Numerics;
using ImageSharpClone;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone.Tests;

public class CoreTests
{
    [Fact]
    public void PixelConversionsRoundTrip()
    {
        var c = new Rgba32(12, 34, 56, 78);
        Assert.Equal(c, Bgra32.FromRgba32(c).ToRgba32());
        Assert.Equal(c, Argb32.FromRgba32(c).ToRgba32());
        Assert.Equal(c, Rgba64.FromRgba32(c).ToRgba32());
        Assert.Equal(c, RgbaVector.FromRgba32(c).ToRgba32());
        Assert.Equal(c with { A = 255 }, Rgb24.FromRgba32(c).ToRgba32());
        Assert.Equal(c with { A = 255 }, Rgb48.FromRgba32(c).ToRgba32());
        Assert.Equal(c, Rgba32.FromVector4(c.ToVector4()));
    }

    [Fact]
    public void LuminanceUsesBt709()
    {
        Assert.Equal(54, L8.FromRgba32(new Rgba32(255, 0, 0)).PackedValue);
        Assert.Equal(182, L8.FromRgba32(new Rgba32(0, 255, 0)).PackedValue);
        Assert.Equal(255, L8.FromRgba32(new Rgba32(255, 255, 255)).PackedValue);
    }

    [Fact]
    public void FromVector4Clamps()
    {
        Assert.Equal(new Rgba32(0, 255, 128, 255), Rgba32.FromVector4(new Vector4(-1, 2, 0.5f, float.NaN) with { W = 5 }));
    }

    [Theory]
    [InlineData("#FF8000", 255, 128, 0, 255)]
    [InlineData("f80", 255, 136, 0, 255)]
    [InlineData("#11223344", 0x11, 0x22, 0x33, 0x44)]
    [InlineData("CornflowerBlue", 100, 149, 237, 255)]
    [InlineData("transparent", 0, 0, 0, 0)]
    public void ColorParsing(string input, byte r, byte g, byte b, byte a)
    {
        Assert.Equal(new Rgba32(r, g, b, a), Color.Parse(input).ToPixel<Rgba32>());
    }

    [Fact]
    public void InvalidColorFailsToParse()
    {
        Assert.False(Color.TryParse("not-a-color", out _));
        Assert.Throws<ArgumentException>(() => Color.ParseHex("#12345"));
    }

    [Fact]
    public void ColorToHexAndAlpha()
    {
        Assert.Equal("FF000080", Color.Red.WithAlpha(128 / 255f).ToHex());
    }

    [Fact]
    public void ImageIndexerAndRowAccess()
    {
        using var img = new Image<Rgba32>(5, 3, new Rgba32(1, 2, 3));
        img[4, 2] = new Rgba32(9, 9, 9);
        Assert.Equal(new Rgba32(9, 9, 9), img[4, 2]);
        img.ProcessPixelRows(a =>
        {
            Assert.Equal(3, a.Height);
            a.GetRowSpan(0).Fill(new Rgba32(7, 7, 7));
        });
        Assert.Equal(new Rgba32(7, 7, 7), img[2, 0]);
        Assert.Throws<ArgumentOutOfRangeException>(() => img[5, 0]);
    }

    [Fact]
    public void CloneAsConvertsPixelFormat()
    {
        using var img = new Image<Rgba32>(2, 2, new Rgba32(255, 0, 0, 128));
        using Image<L8> gray = img.CloneAs<L8>();
        Assert.Equal(54, gray[0, 0].PackedValue);
        using Image<Rgba64> deep = img.CloneAs<Rgba64>();
        Assert.Equal(65535, deep[1, 1].R);
    }

    [Fact]
    public void LoadPixelDataFromBytes()
    {
        byte[] bytes = { 1, 2, 3, 4, 5, 6, 7, 8 };
        using Image<Rgba32> img = Image.LoadPixelData<Rgba32>(bytes, 2, 1);
        Assert.Equal(new Rgba32(5, 6, 7, 8), img[1, 0]);
    }

    [Fact]
    public void FrameCollectionOperations()
    {
        using var img = new Image<Rgba32>(4, 4, new Rgba32(1, 0, 0));
        img.Frames.CreateFrame(new Rgba32(2, 0, 0));
        img.Frames.CreateFrame(new Rgba32(3, 0, 0));
        Assert.Equal(3, img.Frames.Count);

        img.Frames.MoveFrame(2, 0);
        Assert.Equal(3, img.Frames.RootFrame[0, 0].R);

        using Image<Rgba32> exported = img.Frames.ExportFrame(1);
        Assert.Equal(1, exported[0, 0].R);
        Assert.Equal(2, img.Frames.Count);
        Assert.Throws<ArgumentException>(() => img.Frames.AddFrame(new Rgba32[3]));
    }

    [Fact]
    public void DisposedImageThrows()
    {
        var img = new Image<Rgba32>(2, 2);
        img.Dispose();
        Assert.Throws<ObjectDisposedException>(() => img.Clone());
    }

    [Fact]
    public void ToBase64DataUri()
    {
        using var img = new Image<Rgba32>(1, 1);
        string uri = img.ToBase64String(Formats.Png.PngFormat.Instance);
        Assert.StartsWith("data:image/png;base64,iVBORw0KGgo", uri);
    }
}
