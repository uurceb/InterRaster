using ImageSharpClone;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone.Tests;

internal static class TestUtils
{
    public static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    /// <summary>A deterministic RGBA test pattern: gradients, a sine pattern and an alpha checkerboard.</summary>
    public static Image<Rgba32> CreatePattern(int w = 64, int h = 48, bool alpha = true)
    {
        var image = new Image<Rgba32>(w, h);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                byte r = (byte)(255 * x / Math.Max(1, w - 1));
                byte g = (byte)(255 * y / Math.Max(1, h - 1));
                byte b = (byte)(128 + (127 * Math.Sin(x / 5.0) * Math.Cos(y / 7.0)));
                byte a = !alpha || ((x / 8) + (y / 8)) % 3 != 0 ? (byte)255 : (byte)(255 * x / w);
                image[x, y] = new Rgba32(r, g, b, a);
            }
        }

        return image;
    }

    public static (int Width, int Height, Rgba32[] Pixels) LoadReference(string name)
    {
        string[] size = File.ReadAllText(FixturePath(name) + ".size").Split(' ');
        byte[] raw = File.ReadAllBytes(FixturePath(name) + ".rgba");
        var pixels = new Rgba32[raw.Length / 4];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = new Rgba32(raw[i * 4], raw[(i * 4) + 1], raw[(i * 4) + 2], raw[(i * 4) + 3]);
        }

        return (int.Parse(size[0]), int.Parse(size[1]), pixels);
    }

    public static Rgba32[] GetPixels(Image<Rgba32> image)
    {
        var data = new Rgba32[image.Width * image.Height];
        image.CopyPixelDataTo(data);
        return data;
    }

    /// <summary>Returns (max absolute channel difference, mean absolute channel difference). Fully transparent pixels compare alpha only.</summary>
    public static (int Max, double Mean) Compare(ReadOnlySpan<Rgba32> a, ReadOnlySpan<Rgba32> b)
    {
        Assert.Equal(a.Length, b.Length);
        int max = 0;
        long sum = 0;
        for (int i = 0; i < a.Length; i++)
        {
            Rgba32 p = a[i], q = b[i];
            int da = Math.Abs(p.A - q.A);
            int d = (p.A == 0 && q.A == 0) ? 0 : Math.Max(Math.Max(Math.Abs(p.R - q.R), Math.Abs(p.G - q.G)), Math.Abs(p.B - q.B));
            d = Math.Max(d, da);
            max = Math.Max(max, d);
            sum += d;
        }

        return (max, sum / (double)a.Length);
    }

    public static (int Max, double Mean) Compare(Image<Rgba32> a, Image<Rgba32> b)
    {
        Assert.Equal(a.Size, b.Size);
        return Compare(GetPixels(a), GetPixels(b));
    }
}
