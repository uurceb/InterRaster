using System.Numerics;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone.Processing;

/// <summary>Edge detection kernels.</summary>
public enum EdgeDetectorKernel
{
    Sobel,
    Prewitt,
    Scharr,
    RobertsCross,
    Kayyali,
    Laplacian3x3,
    Laplacian5x5,
    LaplacianOfGaussian,
}

/// <summary>Shared helpers for kernel based processors.</summary>
internal static class ConvolutionHelper
{
    /// <summary>Reads the frame region into premultiplied vectors.</summary>
    public static Vector4[] ReadRegion<TPixel>(ImageFrame<TPixel> frame, Rectangle bounds, bool premultiply)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        var data = new Vector4[bounds.Width * bounds.Height];
        for (int y = 0; y < bounds.Height; y++)
        {
            Span<Vector4> row = data.AsSpan(y * bounds.Width, bounds.Width);
            PixelOperations.ToVector4<TPixel>(frame.PixelBuffer.DangerousGetRowSpan(bounds.Y + y).Slice(bounds.X, bounds.Width), row);
            if (premultiply)
            {
                for (int i = 0; i < row.Length; i++)
                {
                    row[i] = Numerics.Premultiply(row[i]);
                }
            }
        }

        return data;
    }

    public static void WriteRegion<TPixel>(ImageFrame<TPixel> frame, Rectangle bounds, Vector4[] data, bool unpremultiply)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        for (int y = 0; y < bounds.Height; y++)
        {
            Span<Vector4> row = data.AsSpan(y * bounds.Width, bounds.Width);
            for (int i = 0; i < row.Length; i++)
            {
                Vector4 v = Numerics.Clamp01(row[i]);
                row[i] = unpremultiply ? Numerics.UnPremultiply(v) : v;
            }

            PixelOperations.FromVector4<TPixel>(row, frame.PixelBuffer.DangerousGetRowSpan(bounds.Y + y).Slice(bounds.X, bounds.Width));
        }
    }

    /// <summary>One dimensional convolution along rows (horizontal) or columns, clamping at the edges.</summary>
    public static Vector4[] Convolve1D(Vector4[] src, int w, int h, float[] kernel, bool horizontal, Configuration configuration)
    {
        var dst = new Vector4[src.Length];
        int r = kernel.Length / 2;
        ParallelHelper.IterateRows(new Rectangle(0, 0, w, h), configuration, y =>
        {
            for (int x = 0; x < w; x++)
            {
                Vector4 sum = Vector4.Zero;
                for (int k = 0; k < kernel.Length; k++)
                {
                    int sx = horizontal ? Math.Clamp(x + k - r, 0, w - 1) : x;
                    int sy = horizontal ? y : Math.Clamp(y + k - r, 0, h - 1);
                    sum += src[(sy * w) + sx] * kernel[k];
                }

                dst[(y * w) + x] = sum;
            }
        });
        return dst;
    }

    /// <summary>Two dimensional convolution, clamping at the edges.</summary>
    public static Vector4[] Convolve2D(Vector4[] src, int w, int h, float[,] kernel, Configuration configuration)
    {
        var dst = new Vector4[src.Length];
        int kh = kernel.GetLength(0), kw = kernel.GetLength(1);
        int ry = kh / 2, rx = kw / 2;
        ParallelHelper.IterateRows(new Rectangle(0, 0, w, h), configuration, y =>
        {
            for (int x = 0; x < w; x++)
            {
                Vector4 sum = Vector4.Zero;
                for (int ky = 0; ky < kh; ky++)
                {
                    int sy = Math.Clamp(y + ky - ry, 0, h - 1);
                    for (int kx = 0; kx < kw; kx++)
                    {
                        float k = kernel[ky, kx];
                        if (k != 0)
                        {
                            sum += src[(sy * w) + Math.Clamp(x + kx - rx, 0, w - 1)] * k;
                        }
                    }
                }

                dst[(y * w) + x] = sum;
            }
        });
        return dst;
    }

    public static float[] GaussianKernel(float sigma, int radius)
    {
        float[] k = new float[(radius * 2) + 1];
        float sum = 0;
        for (int i = -radius; i <= radius; i++)
        {
            float v = MathF.Exp(-(i * i) / (2 * sigma * sigma));
            k[i + radius] = v;
            sum += v;
        }

        for (int i = 0; i < k.Length; i++)
        {
            k[i] /= sum;
        }

        return k;
    }
}

/// <summary>Separable gaussian blur.</summary>
public sealed class GaussianBlurProcessor : FrameProcessor
{
    public GaussianBlurProcessor(float sigma = 3f, int? radius = null)
    {
        Sigma = Math.Max(0.01f, sigma);
        Radius = radius ?? (int)MathF.Ceiling(Sigma * 3);
    }

    public float Sigma { get; }

    public int Radius { get; }

    protected override void ProcessFrame<TPixel>(ImageFrame<TPixel> frame, Rectangle bounds, Configuration configuration)
    {
        float[] k = ConvolutionHelper.GaussianKernel(Sigma, Radius);
        Vector4[] data = ConvolutionHelper.ReadRegion(frame, bounds, premultiply: true);
        data = ConvolutionHelper.Convolve1D(data, bounds.Width, bounds.Height, k, true, configuration);
        data = ConvolutionHelper.Convolve1D(data, bounds.Width, bounds.Height, k, false, configuration);
        ConvolutionHelper.WriteRegion(frame, bounds, data, unpremultiply: true);
    }
}

/// <summary>Unsharp style gaussian sharpening: <c>original + (original - blurred)</c>.</summary>
public sealed class GaussianSharpenProcessor : FrameProcessor
{
    public GaussianSharpenProcessor(float sigma = 3f) => Sigma = Math.Max(0.01f, sigma);

    public float Sigma { get; }

    protected override void ProcessFrame<TPixel>(ImageFrame<TPixel> frame, Rectangle bounds, Configuration configuration)
    {
        float[] k = ConvolutionHelper.GaussianKernel(Sigma, (int)MathF.Ceiling(Sigma * 3));
        Vector4[] original = ConvolutionHelper.ReadRegion(frame, bounds, premultiply: true);
        Vector4[] blurred = ConvolutionHelper.Convolve1D(original, bounds.Width, bounds.Height, k, true, configuration);
        blurred = ConvolutionHelper.Convolve1D(blurred, bounds.Width, bounds.Height, k, false, configuration);
        for (int i = 0; i < original.Length; i++)
        {
            Vector4 o = original[i];
            Vector4 s = (2 * o) - blurred[i];
            s.W = o.W;
            original[i] = Vector4.Clamp(s, Vector4.Zero, new Vector4(o.W, o.W, o.W, 1));
        }

        ConvolutionHelper.WriteRegion(frame, bounds, original, unpremultiply: true);
    }
}

/// <summary>Separable box (mean) blur.</summary>
public sealed class BoxBlurProcessor : FrameProcessor
{
    public BoxBlurProcessor(int radius = 7) => Radius = Math.Max(1, radius);

    public int Radius { get; }

    protected override void ProcessFrame<TPixel>(ImageFrame<TPixel> frame, Rectangle bounds, Configuration configuration)
    {
        float[] k = Enumerable.Repeat(1f / ((Radius * 2) + 1), (Radius * 2) + 1).ToArray();
        Vector4[] data = ConvolutionHelper.ReadRegion(frame, bounds, premultiply: true);
        data = ConvolutionHelper.Convolve1D(data, bounds.Width, bounds.Height, k, true, configuration);
        data = ConvolutionHelper.Convolve1D(data, bounds.Width, bounds.Height, k, false, configuration);
        ConvolutionHelper.WriteRegion(frame, bounds, data, unpremultiply: true);
    }
}

/// <summary>Applies a user supplied 2D kernel.</summary>
public sealed class ConvolutionProcessor : FrameProcessor
{
    public ConvolutionProcessor(float[,] kernel, bool preserveAlpha = true)
    {
        Kernel = kernel;
        PreserveAlpha = preserveAlpha;
    }

    public float[,] Kernel { get; }

    public bool PreserveAlpha { get; }

    protected override void ProcessFrame<TPixel>(ImageFrame<TPixel> frame, Rectangle bounds, Configuration configuration)
    {
        Vector4[] data = ConvolutionHelper.ReadRegion(frame, bounds, premultiply: false);
        Vector4[] result = ConvolutionHelper.Convolve2D(data, bounds.Width, bounds.Height, Kernel, configuration);
        if (PreserveAlpha)
        {
            for (int i = 0; i < result.Length; i++)
            {
                result[i].W = data[i].W;
            }
        }

        ConvolutionHelper.WriteRegion(frame, bounds, result, unpremultiply: false);
    }
}

/// <summary>Edge detection; by default converts to grayscale first.</summary>
public sealed class EdgeDetectorProcessor : FrameProcessor
{
    public EdgeDetectorProcessor(EdgeDetectorKernel kernel, bool grayscale = true)
    {
        Kernel = kernel;
        Grayscale = grayscale;
    }

    public EdgeDetectorKernel Kernel { get; }

    public bool Grayscale { get; }

    protected override void ProcessFrame<TPixel>(ImageFrame<TPixel> frame, Rectangle bounds, Configuration configuration)
    {
        Vector4[] data = ConvolutionHelper.ReadRegion(frame, bounds, premultiply: false);
        if (Grayscale)
        {
            for (int i = 0; i < data.Length; i++)
            {
                float l = PixelPack.Luminance(data[i].X, data[i].Y, data[i].Z);
                data[i] = new Vector4(l, l, l, data[i].W);
            }
        }

        int w = bounds.Width, h = bounds.Height;
        Vector4[] result;
        (float[,]? kx, float[,]? ky, float[,]? single) = GetKernels(Kernel);
        if (single is not null)
        {
            result = ConvolutionHelper.Convolve2D(data, w, h, single, configuration);
            for (int i = 0; i < result.Length; i++)
            {
                result[i] = Vector4.Abs(result[i]);
            }
        }
        else
        {
            Vector4[] gx = ConvolutionHelper.Convolve2D(data, w, h, kx!, configuration);
            Vector4[] gy = ConvolutionHelper.Convolve2D(data, w, h, ky!, configuration);
            result = new Vector4[data.Length];
            for (int i = 0; i < result.Length; i++)
            {
                result[i] = Vector4.SquareRoot((gx[i] * gx[i]) + (gy[i] * gy[i]));
            }
        }

        for (int i = 0; i < result.Length; i++)
        {
            result[i].W = data[i].W;
        }

        ConvolutionHelper.WriteRegion(frame, bounds, result, unpremultiply: false);
    }

    private static (float[,]?, float[,]?, float[,]?) GetKernels(EdgeDetectorKernel k) => k switch
    {
        EdgeDetectorKernel.Sobel => (new float[,] { { -1, 0, 1 }, { -2, 0, 2 }, { -1, 0, 1 } }, new float[,] { { -1, -2, -1 }, { 0, 0, 0 }, { 1, 2, 1 } }, null),
        EdgeDetectorKernel.Prewitt => (new float[,] { { -1, 0, 1 }, { -1, 0, 1 }, { -1, 0, 1 } }, new float[,] { { -1, -1, -1 }, { 0, 0, 0 }, { 1, 1, 1 } }, null),
        EdgeDetectorKernel.Scharr => (new float[,] { { -3, 0, 3 }, { -10, 0, 10 }, { -3, 0, 3 } }, new float[,] { { -3, -10, -3 }, { 0, 0, 0 }, { 3, 10, 3 } }, null),
        EdgeDetectorKernel.RobertsCross => (new float[,] { { 1, 0 }, { 0, -1 } }, new float[,] { { 0, 1 }, { -1, 0 } }, null),
        EdgeDetectorKernel.Kayyali => (new float[,] { { 6, 0, -6 }, { 0, 0, 0 }, { -6, 0, 6 } }, new float[,] { { -6, 0, 6 }, { 0, 0, 0 }, { 6, 0, -6 } }, null),
        EdgeDetectorKernel.Laplacian3x3 => (null, null, new float[,] { { -1, -1, -1 }, { -1, 8, -1 }, { -1, -1, -1 } }),
        EdgeDetectorKernel.Laplacian5x5 => (null, null, new float[,]
        {
            { -1, -1, -1, -1, -1 }, { -1, -1, -1, -1, -1 }, { -1, -1, 24, -1, -1 }, { -1, -1, -1, -1, -1 }, { -1, -1, -1, -1, -1 },
        }),
        _ => (null, null, new float[,]
        {
            { 0, 0, -1, 0, 0 }, { 0, -1, -2, -1, 0 }, { -1, -2, 16, -2, -1 }, { 0, -1, -2, -1, 0 }, { 0, 0, -1, 0, 0 },
        }),
    };
}

/// <summary>Median filter (good at removing salt and pepper noise).</summary>
public sealed class MedianBlurProcessor : FrameProcessor
{
    public MedianBlurProcessor(int radius = 1) => Radius = Math.Max(1, radius);

    public int Radius { get; }

    protected override void ProcessFrame<TPixel>(ImageFrame<TPixel> frame, Rectangle bounds, Configuration configuration)
    {
        Vector4[] src = ConvolutionHelper.ReadRegion(frame, bounds, premultiply: false);
        int w = bounds.Width, h = bounds.Height, r = Radius;
        var dst = new Vector4[src.Length];
        int n = ((2 * r) + 1) * ((2 * r) + 1);
        ParallelHelper.IterateRows(new Rectangle(0, 0, w, h), configuration, y =>
        {
            float[] cr = new float[n], cg = new float[n], cb = new float[n], ca = new float[n];
            for (int x = 0; x < w; x++)
            {
                int i = 0;
                for (int dy = -r; dy <= r; dy++)
                {
                    int sy = Math.Clamp(y + dy, 0, h - 1);
                    for (int dx = -r; dx <= r; dx++)
                    {
                        Vector4 v = src[(sy * w) + Math.Clamp(x + dx, 0, w - 1)];
                        cr[i] = v.X;
                        cg[i] = v.Y;
                        cb[i] = v.Z;
                        ca[i] = v.W;
                        i++;
                    }
                }

                Array.Sort(cr);
                Array.Sort(cg);
                Array.Sort(cb);
                Array.Sort(ca);
                dst[(y * w) + x] = new Vector4(cr[n / 2], cg[n / 2], cb[n / 2], ca[n / 2]);
            }
        });
        ConvolutionHelper.WriteRegion(frame, bounds, dst, unpremultiply: false);
    }
}

public static class ConvolutionExtensions
{
    public static IImageProcessingContext GaussianBlur(this IImageProcessingContext ctx, float sigma = 3f) =>
        ctx.ApplyProcessor(new GaussianBlurProcessor(sigma));

    public static IImageProcessingContext GaussianBlur(this IImageProcessingContext ctx, float sigma, Rectangle rectangle) =>
        ctx.ApplyProcessor(new GaussianBlurProcessor(sigma), rectangle);

    public static IImageProcessingContext GaussianSharpen(this IImageProcessingContext ctx, float sigma = 3f) =>
        ctx.ApplyProcessor(new GaussianSharpenProcessor(sigma));

    public static IImageProcessingContext GaussianSharpen(this IImageProcessingContext ctx, float sigma, Rectangle rectangle) =>
        ctx.ApplyProcessor(new GaussianSharpenProcessor(sigma), rectangle);

    public static IImageProcessingContext BoxBlur(this IImageProcessingContext ctx, int radius = 7) =>
        ctx.ApplyProcessor(new BoxBlurProcessor(radius));

    public static IImageProcessingContext BoxBlur(this IImageProcessingContext ctx, int radius, Rectangle rectangle) =>
        ctx.ApplyProcessor(new BoxBlurProcessor(radius), rectangle);

    public static IImageProcessingContext MedianBlur(this IImageProcessingContext ctx, int radius = 1) =>
        ctx.ApplyProcessor(new MedianBlurProcessor(radius));

    public static IImageProcessingContext DetectEdges(this IImageProcessingContext ctx, EdgeDetectorKernel kernel = EdgeDetectorKernel.Sobel, bool grayscale = true) =>
        ctx.ApplyProcessor(new EdgeDetectorProcessor(kernel, grayscale));

    public static IImageProcessingContext DetectEdges(this IImageProcessingContext ctx, Rectangle rectangle) =>
        ctx.ApplyProcessor(new EdgeDetectorProcessor(EdgeDetectorKernel.Sobel), rectangle);

    public static IImageProcessingContext Convolve(this IImageProcessingContext ctx, float[,] kernel, bool preserveAlpha = true) =>
        ctx.ApplyProcessor(new ConvolutionProcessor(kernel, preserveAlpha));
}
