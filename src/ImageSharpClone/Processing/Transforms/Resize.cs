using System.Numerics;
using ImageSharpClone.Memory;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone.Processing;

public enum ResizeMode
{
    /// <summary>Fills the target, cropping overflow (aspect ratio preserved).</summary>
    Crop,

    /// <summary>Fits inside the target, padding the remainder (aspect ratio preserved).</summary>
    Pad,

    /// <summary>Like <see cref="Pad"/>, but never upscales: small images are centered on the canvas.</summary>
    BoxPad,

    /// <summary>Fits inside the target; the output can be smaller than the target in one dimension.</summary>
    Max,

    /// <summary>Scales down until the target covers the image; never upscales.</summary>
    Min,

    /// <summary>Stretches to exactly the target size, ignoring aspect ratio.</summary>
    Stretch,

    /// <summary>Uses <see cref="ResizeOptions.TargetRectangle"/> as the destination on a <see cref="ResizeOptions.Size"/> canvas.</summary>
    Manual,
}

public enum AnchorPositionMode
{
    Center,
    Top,
    Bottom,
    Left,
    Right,
    TopLeft,
    TopRight,
    BottomRight,
    BottomLeft,
}

/// <summary>Options for <see cref="ResizeExtensions.Resize(IImageProcessingContext, ResizeOptions)"/>.</summary>
public sealed class ResizeOptions
{
    /// <summary>Gets or sets the target size. A 0 dimension is derived from the other, preserving aspect ratio.</summary>
    public Size Size { get; set; }

    public ResizeMode Mode { get; set; } = ResizeMode.Crop;

    public AnchorPositionMode Position { get; set; } = AnchorPositionMode.Center;

    public IResampler Sampler { get; set; } = KnownResamplers.Bicubic;

    /// <summary>Gets or sets a value indicating whether to resample in linear light (sRGB expansion).</summary>
    public bool Compand { get; set; }

    /// <summary>Gets or sets the canvas color used by the pad modes.</summary>
    public Color PadColor { get; set; } = Color.Transparent;

    public Rectangle? TargetRectangle { get; set; }

    /// <summary>Gets or sets a value indicating whether to premultiply alpha (avoids dark halos). Default true.</summary>
    public bool PremultiplyAlpha { get; set; } = true;
}

/// <summary>Computes output canvas and destination rectangles for resize modes.</summary>
public static class ResizeHelper
{
    public static (Size Canvas, Rectangle Destination) Calculate(Size source, ResizeOptions options)
    {
        int sw = source.Width, sh = source.Height;
        int tw = options.Size.Width, th = options.Size.Height;
        if (tw <= 0 && th <= 0)
        {
            throw new ArgumentException("At least one of the target dimensions must be positive.");
        }

        if (tw <= 0)
        {
            tw = Math.Max(1, (int)MathF.Round(sw * th / (float)sh));
        }

        if (th <= 0)
        {
            th = Math.Max(1, (int)MathF.Round(sh * tw / (float)sw));
        }

        float rx = tw / (float)sw;
        float ry = th / (float)sh;

        switch (options.Mode)
        {
            case ResizeMode.Stretch:
                return (new Size(tw, th), new Rectangle(0, 0, tw, th));
            case ResizeMode.Manual:
                return (new Size(tw, th), options.TargetRectangle ?? new Rectangle(0, 0, tw, th));
            case ResizeMode.Max:
            {
                float r = MathF.Min(rx, ry);
                var size = new Size(Math.Max(1, (int)MathF.Round(sw * r)), Math.Max(1, (int)MathF.Round(sh * r)));
                return (size, new Rectangle(Point.Empty, size));
            }

            case ResizeMode.Min:
            {
                float r = MathF.Min(1, MathF.Max(rx, ry));
                var size = new Size(Math.Max(1, (int)MathF.Round(sw * r)), Math.Max(1, (int)MathF.Round(sh * r)));
                return (size, new Rectangle(Point.Empty, size));
            }

            case ResizeMode.Crop:
            {
                float r = MathF.Max(rx, ry);
                var scaled = new Size(Math.Max(1, (int)MathF.Round(sw * r)), Math.Max(1, (int)MathF.Round(sh * r)));
                var canvas = new Size(tw, th);
                return (canvas, new Rectangle(Anchor(canvas, scaled, options.Position), scaled));
            }

            case ResizeMode.BoxPad when sw <= tw && sh <= th:
            {
                var canvas = new Size(tw, th);
                return (canvas, new Rectangle(Anchor(canvas, source, options.Position), source));
            }

            default: // Pad, BoxPad (downscaling)
            {
                float r = MathF.Min(rx, ry);
                var scaled = new Size(Math.Max(1, (int)MathF.Round(sw * r)), Math.Max(1, (int)MathF.Round(sh * r)));
                var canvas = new Size(tw, th);
                return (canvas, new Rectangle(Anchor(canvas, scaled, options.Position), scaled));
            }
        }
    }

    private static Point Anchor(Size canvas, Size content, AnchorPositionMode mode)
    {
        int dx = canvas.Width - content.Width;
        int dy = canvas.Height - content.Height;
        int x = mode switch
        {
            AnchorPositionMode.Left or AnchorPositionMode.TopLeft or AnchorPositionMode.BottomLeft => 0,
            AnchorPositionMode.Right or AnchorPositionMode.TopRight or AnchorPositionMode.BottomRight => dx,
            _ => dx / 2,
        };
        int y = mode switch
        {
            AnchorPositionMode.Top or AnchorPositionMode.TopLeft or AnchorPositionMode.TopRight => 0,
            AnchorPositionMode.Bottom or AnchorPositionMode.BottomLeft or AnchorPositionMode.BottomRight => dy,
            _ => dy / 2,
        };
        return new Point(x, y);
    }
}

/// <summary>Separable two-pass resampler.</summary>
public sealed class ResizeProcessor : IImageProcessor
{
    public ResizeProcessor(ResizeOptions options) => Options = options;

    public ResizeOptions Options { get; }

    public void Execute<TPixel>(Image<TPixel> image, Rectangle bounds)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        (Size canvas, Rectangle dest) = ResizeHelper.Calculate(image.Size, Options);
        if (canvas == image.Size && dest == image.Bounds)
        {
            return; // nothing to do
        }

        foreach (ImageFrame<TPixel> frame in image.Frames)
        {
            var target = new ImageFrame<TPixel>(canvas.Width, canvas.Height, Options.PadColor.ToPixel<TPixel>());
            ResizeFrame(frame, target, dest, image.Configuration);
            frame.SwapOrCopyPixelsBufferFrom(target);
        }
    }

    private void ResizeFrame<TPixel>(ImageFrame<TPixel> source, ImageFrame<TPixel> target, Rectangle dest, Configuration configuration)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int sw = source.Width, sh = source.Height;
        int x0 = Math.Max(0, dest.X), x1 = Math.Min(target.Width, dest.Right);
        int y0 = Math.Max(0, dest.Y), y1 = Math.Min(target.Height, dest.Bottom);
        if (x1 <= x0 || y1 <= y0)
        {
            return;
        }

        Buffer2D<TPixel> src = source.PixelBuffer;
        Buffer2D<TPixel> dst = target.PixelBuffer;

        if (KnownResamplers.IsNearest(Options.Sampler))
        {
            ParallelHelper.IterateRows(Rectangle.FromLTRB(x0, y0, x1, y1), configuration, y =>
            {
                int sy = Math.Min(sh - 1, (int)((y - dest.Y + 0.5f) * sh / dest.Height));
                Span<TPixel> srow = src.DangerousGetRowSpan(sy);
                Span<TPixel> drow = dst.DangerousGetRowSpan(y);
                for (int x = x0; x < x1; x++)
                {
                    drow[x] = srow[Math.Min(sw - 1, (int)((x - dest.X + 0.5f) * sw / dest.Width))];
                }
            });
            return;
        }

        KernelMap hMap = KernelMap.Create(Options.Sampler, sw, dest.Width, dest.X, x0, x1);
        KernelMap vMap = KernelMap.Create(Options.Sampler, sh, dest.Height, dest.Y, y0, y1);
        bool premultiply = Options.PremultiplyAlpha && TPixel.HasAlpha;
        bool compand = Options.Compand;
        int outW = x1 - x0;

        // Only source rows actually referenced by the vertical kernel are needed.
        int firstRow = vMap.MinSource;
        int lastRow = vMap.MaxSource;
        int rows = lastRow - firstRow + 1;
        var horizontal = new Vector4[rows * outW];

        ParallelHelper.IterateRows(new Rectangle(0, firstRow, sw, rows), configuration, sy =>
        {
            var line = new Vector4[sw];
            PixelOperations.ToVector4<TPixel>(src.DangerousGetRowSpan(sy), line);
            for (int i = 0; i < sw; i++)
            {
                Vector4 v = line[i];
                if (compand)
                {
                    v = Numerics.Expand(v);
                }

                line[i] = premultiply ? Numerics.Premultiply(v) : v;
            }

            Span<Vector4> outRow = horizontal.AsSpan((sy - firstRow) * outW, outW);
            for (int x = 0; x < outW; x++)
            {
                outRow[x] = hMap.Convolve(x, line);
            }
        });

        ParallelHelper.IterateRows(Rectangle.FromLTRB(x0, y0, x1, y1), configuration, y =>
        {
            var result = new Vector4[outW];
            int k = y - y0;
            int start = vMap.Starts[k];
            ReadOnlySpan<float> weights = vMap.GetWeights(k);
            for (int x = 0; x < outW; x++)
            {
                Vector4 sum = Vector4.Zero;
                for (int i = 0; i < weights.Length; i++)
                {
                    sum += horizontal[((start + i - firstRow) * outW) + x] * weights[i];
                }

                if (premultiply)
                {
                    sum = Numerics.UnPremultiply(Numerics.Clamp01(sum));
                }

                if (compand)
                {
                    sum = Numerics.Compress(sum);
                }

                result[x] = sum;
            }

            PixelOperations.FromVector4<TPixel>(result, dst.DangerousGetRowSpan(y).Slice(x0, outW));
        });
    }

    /// <summary>Precomputed, normalised kernel weights for each destination coordinate.</summary>
    private sealed class KernelMap
    {
        private readonly float[] weights;
        private readonly int[] lengths;
        private readonly int stride;

        private KernelMap(int count, int stride)
        {
            this.stride = stride;
            Starts = new int[count];
            lengths = new int[count];
            weights = new float[count * stride];
        }

        public int[] Starts { get; }

        public int MinSource { get; private set; } = int.MaxValue;

        public int MaxSource { get; private set; } = int.MinValue;

        public ReadOnlySpan<float> GetWeights(int i) => weights.AsSpan(i * stride, lengths[i]);

        public Vector4 Convolve(int i, ReadOnlySpan<Vector4> line)
        {
            ReadOnlySpan<float> w = GetWeights(i);
            int start = Starts[i];
            Vector4 sum = Vector4.Zero;
            for (int k = 0; k < w.Length; k++)
            {
                sum += line[start + k] * w[k];
            }

            return sum;
        }

        /// <param name="sampler">Interpolation kernel.</param>
        /// <param name="sourceLength">Source dimension.</param>
        /// <param name="destLength">Destination rectangle dimension.</param>
        /// <param name="destOffset">Destination rectangle position on the canvas.</param>
        /// <param name="from">First canvas coordinate to compute.</param>
        /// <param name="to">Exclusive end canvas coordinate.</param>
        public static KernelMap Create(IResampler sampler, int sourceLength, int destLength, int destOffset, int from, int to)
        {
            float ratio = sourceLength / (float)destLength;
            float scale = MathF.Max(1, ratio);
            float radius = sampler.Radius * scale;
            int stride = (int)MathF.Ceiling(radius * 2) + 2;
            var map = new KernelMap(to - from, stride);
            for (int d = from; d < to; d++)
            {
                int i = d - from;
                float center = ((d - destOffset + 0.5f) * ratio) - 0.5f;
                int left = Math.Max(0, (int)MathF.Ceiling(center - radius));
                int right = Math.Min(sourceLength - 1, (int)MathF.Floor(center + radius));
                if (right < left)
                {
                    left = right = Math.Clamp((int)MathF.Round(center), 0, sourceLength - 1);
                }

                int len = Math.Min(right - left + 1, stride);
                Span<float> w = map.weights.AsSpan(i * stride, len);
                float sum = 0;
                for (int k = 0; k < len; k++)
                {
                    float v = sampler.GetValue((left + k - center) / scale);
                    w[k] = v;
                    sum += v;
                }

                if (MathF.Abs(sum) < 1e-8f)
                {
                    w.Clear();
                    w[Math.Clamp((int)MathF.Round(center) - left, 0, len - 1)] = 1;
                }
                else
                {
                    for (int k = 0; k < len; k++)
                    {
                        w[k] /= sum;
                    }
                }

                map.Starts[i] = left;
                map.lengths[i] = len;
                map.MinSource = Math.Min(map.MinSource, left);
                map.MaxSource = Math.Max(map.MaxSource, left + len - 1);
            }

            return map;
        }
    }
}

public static class ResizeExtensions
{
    /// <summary>Resizes to the given size. Pass 0 for one dimension to preserve the aspect ratio.</summary>
    public static IImageProcessingContext Resize(this IImageProcessingContext ctx, int width, int height) =>
        ctx.Resize(width, height, KnownResamplers.Bicubic);

    public static IImageProcessingContext Resize(this IImageProcessingContext ctx, Size size) => ctx.Resize(size.Width, size.Height);

    public static IImageProcessingContext Resize(this IImageProcessingContext ctx, int width, int height, IResampler sampler, bool compand = false) =>
        ctx.Resize(new ResizeOptions { Size = new Size(width, height), Mode = ResizeMode.Stretch, Sampler = sampler, Compand = compand });

    public static IImageProcessingContext Resize(this IImageProcessingContext ctx, ResizeOptions options) =>
        ctx.ApplyProcessor(new ResizeProcessor(options));

    /// <summary>Pads the image to the given size (never shrinks), centering the content.</summary>
    public static IImageProcessingContext Pad(this IImageProcessingContext ctx, int width, int height) => ctx.Pad(width, height, Color.Transparent);

    public static IImageProcessingContext Pad(this IImageProcessingContext ctx, int width, int height, Color color)
    {
        Size current = ctx.GetCurrentSize();
        return ctx.Resize(new ResizeOptions
        {
            Size = new Size(Math.Max(width, current.Width), Math.Max(height, current.Height)),
            Mode = ResizeMode.BoxPad,
            PadColor = color,
            Sampler = KnownResamplers.NearestNeighbor,
        });
    }
}
