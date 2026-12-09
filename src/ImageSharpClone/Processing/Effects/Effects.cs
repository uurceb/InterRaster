using System.Numerics;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone.Processing;

/// <summary>Replaces blocks of pixels with their average color.</summary>
public sealed class PixelateProcessor : FrameProcessor
{
    public PixelateProcessor(int size = 4) => Size = Math.Max(1, size);

    public int Size { get; }

    protected override void ProcessFrame<TPixel>(ImageFrame<TPixel> frame, Rectangle bounds, Configuration configuration)
    {
        int blocksY = (bounds.Height + Size - 1) / Size;
        Parallel.For(0, blocksY, configuration.GetParallelOptions(), by =>
        {
            int y0 = bounds.Y + (by * Size);
            int y1 = Math.Min(bounds.Bottom, y0 + Size);
            for (int x0 = bounds.X; x0 < bounds.Right; x0 += Size)
            {
                int x1 = Math.Min(bounds.Right, x0 + Size);
                Vector4 sum = Vector4.Zero;
                for (int y = y0; y < y1; y++)
                {
                    Span<TPixel> row = frame.PixelBuffer.DangerousGetRowSpan(y);
                    for (int x = x0; x < x1; x++)
                    {
                        sum += Numerics.Premultiply(row[x].ToVector4());
                    }
                }

                TPixel avg = TPixel.FromVector4(Numerics.UnPremultiply(sum / ((x1 - x0) * (y1 - y0))));
                for (int y = y0; y < y1; y++)
                {
                    frame.PixelBuffer.DangerousGetRowSpan(y)[x0..x1].Fill(avg);
                }
            }
        });
    }
}

/// <summary>Oil painting effect: each pixel takes the mean color of the most common intensity bucket nearby.</summary>
public sealed class OilPaintingProcessor : FrameProcessor
{
    public OilPaintingProcessor(int levels = 10, int brushSize = 15)
    {
        Levels = Math.Max(1, levels);
        BrushSize = Math.Max(1, brushSize);
    }

    public int Levels { get; }

    public int BrushSize { get; }

    protected override void ProcessFrame<TPixel>(ImageFrame<TPixel> frame, Rectangle bounds, Configuration configuration)
    {
        Vector4[] src = ConvolutionHelper.ReadRegion(frame, bounds, premultiply: false);
        int w = bounds.Width, h = bounds.Height, r = BrushSize / 2;
        var dst = new Vector4[src.Length];
        ParallelHelper.IterateRows(new Rectangle(0, 0, w, h), configuration, y =>
        {
            int[] counts = new int[Levels + 1];
            Vector4[] sums = new Vector4[Levels + 1];
            for (int x = 0; x < w; x++)
            {
                Array.Clear(counts);
                Array.Clear(sums);
                for (int dy = -r; dy <= r; dy++)
                {
                    int sy = Math.Clamp(y + dy, 0, h - 1);
                    for (int dx = -r; dx <= r; dx++)
                    {
                        Vector4 v = src[(sy * w) + Math.Clamp(x + dx, 0, w - 1)];
                        int bucket = (int)((v.X + v.Y + v.Z) / 3 * Levels);
                        counts[bucket]++;
                        sums[bucket] += v;
                    }
                }

                int best = 0;
                for (int i = 1; i <= Levels; i++)
                {
                    if (counts[i] > counts[best])
                    {
                        best = i;
                    }
                }

                Vector4 c = sums[best] / counts[best];
                c.W = src[(y * w) + x].W;
                dst[(y * w) + x] = c;
            }
        });
        ConvolutionHelper.WriteRegion(frame, bounds, dst, unpremultiply: false);
    }
}

/// <summary>Radial overlay: darkens the edges (vignette) or lights the center (glow).</summary>
public sealed class RadialOverlayProcessor : IImageProcessor
{
    public RadialOverlayProcessor(Color color, bool glow, float? radius = null)
    {
        Color = color;
        Glow = glow;
        Radius = radius;
    }

    public Color Color { get; }

    public bool Glow { get; }

    public float? Radius { get; }

    public void Execute<TPixel>(Image<TPixel> image, Rectangle bounds)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Rectangle area = bounds;
        Vector4 color = Color.ToVector4();
        float cx = area.X + (area.Width / 2f);
        float cy = area.Y + (area.Height / 2f);
        float maxR = Radius ?? (Glow ? MathF.Min(area.Width, area.Height) / 2f : MathF.Sqrt((area.Width * area.Width) + (area.Height * area.Height)) / 2f);
        foreach (ImageFrame<TPixel> frame in image.Frames)
        {
            ParallelHelper.IterateRows(bounds, image.Configuration, y =>
            {
                Span<TPixel> span = frame.PixelBuffer.DangerousGetRowSpan(y).Slice(bounds.X, bounds.Width);
                var row = new Vector4[span.Length];
                PixelOperations.ToVector4<TPixel>(span, row);
                for (int i = 0; i < row.Length; i++)
                {
                    float dx = bounds.X + i + 0.5f - cx;
                    float dy = y + 0.5f - cy;
                    float d = MathF.Sqrt((dx * dx) + (dy * dy)) / maxR;
                    float t = Glow ? MathF.Max(0, 1 - d) : SmoothStep(0.45f, 1f, d);
                    Vector4 overlay = color with { W = color.W * t };
                    row[i] = Numerics.Over(row[i], overlay);
                }

                PixelOperations.FromVector4<TPixel>(row, span);
            });
        }
    }

    private static float SmoothStep(float e0, float e1, float x)
    {
        float t = Math.Clamp((x - e0) / (e1 - e0), 0, 1);
        return t * t * (3 - (2 * t));
    }
}

/// <summary>Global histogram equalization of luminance.</summary>
public sealed class HistogramEqualizationProcessor : FrameProcessor
{
    protected override void ProcessFrame<TPixel>(ImageFrame<TPixel> frame, Rectangle bounds, Configuration configuration)
    {
        const int bins = 256;
        long[] hist = new long[bins];
        Vector4[] data = ConvolutionHelper.ReadRegion(frame, bounds, premultiply: false);
        foreach (Vector4 v in data)
        {
            hist[Bin(v)]++;
        }

        long[] cdf = new long[bins];
        long running = 0;
        for (int i = 0; i < bins; i++)
        {
            running += hist[i];
            cdf[i] = running;
        }

        long cdfMin = cdf.First(c => c > 0);
        long total = data.Length;
        for (int i = 0; i < data.Length; i++)
        {
            Vector4 v = data[i];
            float l = PixelPack.Luminance(v.X, v.Y, v.Z);
            float target = total == cdfMin ? l : (cdf[Bin(v)] - cdfMin) / (float)(total - cdfMin);
            float scale = l > 1e-5f ? target / l : 0;
            data[i] = l > 1e-5f ? new Vector4(v.X * scale, v.Y * scale, v.Z * scale, v.W) : new Vector4(target, target, target, v.W);
        }

        ConvolutionHelper.WriteRegion(frame, bounds, data, unpremultiply: false);
    }

    private static int Bin(Vector4 v) => Math.Clamp((int)(PixelPack.Luminance(v.X, v.Y, v.Z) * 255 + 0.5f), 0, 255);
}

/// <summary>Sets pixels to <c>upper</c> or <c>lower</c> depending on luminance.</summary>
public sealed class BinaryThresholdProcessor : RowVectorProcessor
{
    public BinaryThresholdProcessor(float threshold, Color upper, Color lower)
    {
        Threshold = Math.Clamp(threshold, 0, 1);
        Upper = upper;
        Lower = lower;
    }

    public float Threshold { get; }

    public Color Upper { get; }

    public Color Lower { get; }

    protected override void ProcessRow(Span<Vector4> row, int x, int y)
    {
        Vector4 up = Upper.ToVector4(), low = Lower.ToVector4();
        for (int i = 0; i < row.Length; i++)
        {
            Vector4 v = row[i];
            row[i] = PixelPack.Luminance(v.X, v.Y, v.Z) >= Threshold ? up : low;
        }
    }
}

/// <summary>Reduces the colors of each frame to a palette (with optional dithering).</summary>
public sealed class QuantizeProcessor : FrameProcessor
{
    public QuantizeProcessor(IQuantizer quantizer) => Quantizer = quantizer;

    public IQuantizer Quantizer { get; }

    protected override void ProcessFrame<TPixel>(ImageFrame<TPixel> frame, Rectangle bounds, Configuration configuration)
    {
        IndexedImageFrame indexed = Quantizer.Quantize(frame);
        for (int y = bounds.Top; y < bounds.Bottom; y++)
        {
            ReadOnlySpan<byte> idx = indexed.GetRow(y);
            Span<TPixel> row = frame.PixelBuffer.DangerousGetRowSpan(y);
            for (int x = bounds.Left; x < bounds.Right; x++)
            {
                row[x] = TPixel.FromRgba32(indexed.Palette[idx[x]]);
            }
        }
    }
}

public static class EffectExtensions
{
    public static IImageProcessingContext Pixelate(this IImageProcessingContext ctx, int size = 4) =>
        ctx.ApplyProcessor(new PixelateProcessor(size));

    public static IImageProcessingContext Pixelate(this IImageProcessingContext ctx, int size, Rectangle rectangle) =>
        ctx.ApplyProcessor(new PixelateProcessor(size), rectangle);

    public static IImageProcessingContext OilPaint(this IImageProcessingContext ctx, int levels = 10, int brushSize = 15) =>
        ctx.ApplyProcessor(new OilPaintingProcessor(levels, brushSize));

    public static IImageProcessingContext Vignette(this IImageProcessingContext ctx) => ctx.Vignette(Color.Black);

    public static IImageProcessingContext Vignette(this IImageProcessingContext ctx, Color color, float? radius = null) =>
        ctx.ApplyProcessor(new RadialOverlayProcessor(color, glow: false, radius));

    public static IImageProcessingContext Glow(this IImageProcessingContext ctx) => ctx.Glow(Color.White.WithAlpha(0.6f));

    public static IImageProcessingContext Glow(this IImageProcessingContext ctx, Color color, float? radius = null) =>
        ctx.ApplyProcessor(new RadialOverlayProcessor(color, glow: true, radius));

    public static IImageProcessingContext HistogramEqualization(this IImageProcessingContext ctx) =>
        ctx.ApplyProcessor(new HistogramEqualizationProcessor());

    /// <summary>Pixels with luminance &gt;= threshold become white, the rest black.</summary>
    public static IImageProcessingContext BinaryThreshold(this IImageProcessingContext ctx, float threshold) =>
        ctx.BinaryThreshold(threshold, Color.White, Color.Black);

    public static IImageProcessingContext BinaryThreshold(this IImageProcessingContext ctx, float threshold, Color upper, Color lower) =>
        ctx.ApplyProcessor(new BinaryThresholdProcessor(threshold, upper, lower));

    public static IImageProcessingContext Quantize(this IImageProcessingContext ctx) => ctx.Quantize(new OctreeQuantizer());

    public static IImageProcessingContext Quantize(this IImageProcessingContext ctx, IQuantizer quantizer) =>
        ctx.ApplyProcessor(new QuantizeProcessor(quantizer));

    /// <summary>Dithers to black and white.</summary>
    public static IImageProcessingContext BinaryDither(this IImageProcessingContext ctx, IDither? dither = null) =>
        ctx.Quantize(new PaletteQuantizer(new[] { Color.Black, Color.White }, new QuantizerOptions { Dither = dither ?? KnownDitherings.FloydSteinberg }));
}
