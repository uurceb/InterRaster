using System.Numerics;
using ImageSharpClone.Memory;
using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone.Processing;

public enum FlipMode
{
    None,
    Horizontal,
    Vertical,
}

public enum RotateMode
{
    None = 0,
    Rotate90 = 90,
    Rotate180 = 180,
    Rotate270 = 270,
}

/// <summary>Crops every frame to a rectangle.</summary>
public sealed class CropProcessor : IImageProcessor
{
    public CropProcessor(Rectangle rectangle) => Rectangle = rectangle;

    public Rectangle Rectangle { get; }

    public void Execute<TPixel>(Image<TPixel> image, Rectangle bounds)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (!image.Bounds.Contains(Rectangle) || Rectangle.IsEmpty)
        {
            throw new ArgumentOutOfRangeException(nameof(Rectangle), $"Crop rectangle {Rectangle} must be inside the image bounds {image.Bounds}.");
        }

        if (Rectangle == image.Bounds)
        {
            return;
        }

        foreach (ImageFrame<TPixel> frame in image.Frames)
        {
            var target = new ImageFrame<TPixel>(Rectangle.Width, Rectangle.Height);
            for (int y = 0; y < Rectangle.Height; y++)
            {
                frame.PixelBuffer.DangerousGetRowSpan(Rectangle.Y + y).Slice(Rectangle.X, Rectangle.Width)
                    .CopyTo(target.PixelBuffer.DangerousGetRowSpan(y));
            }

            frame.SwapOrCopyPixelsBufferFrom(target);
        }
    }
}

/// <summary>Mirrors pixels horizontally or vertically (within the bounds).</summary>
public sealed class FlipProcessor : FrameProcessor
{
    public FlipProcessor(FlipMode mode) => Mode = mode;

    public FlipMode Mode { get; }

    protected override void ProcessFrame<TPixel>(ImageFrame<TPixel> frame, Rectangle bounds, Configuration configuration)
    {
        Buffer2D<TPixel> buf = frame.PixelBuffer;
        if (Mode == FlipMode.Horizontal)
        {
            for (int y = bounds.Top; y < bounds.Bottom; y++)
            {
                buf.DangerousGetRowSpan(y).Slice(bounds.X, bounds.Width).Reverse();
            }
        }
        else if (Mode == FlipMode.Vertical)
        {
            var tmp = new TPixel[bounds.Width];
            for (int i = 0; i < bounds.Height / 2; i++)
            {
                Span<TPixel> a = buf.DangerousGetRowSpan(bounds.Top + i).Slice(bounds.X, bounds.Width);
                Span<TPixel> b = buf.DangerousGetRowSpan(bounds.Bottom - 1 - i).Slice(bounds.X, bounds.Width);
                a.CopyTo(tmp);
                b.CopyTo(a);
                tmp.CopyTo(b);
            }
        }
    }
}

/// <summary>Lossless rotation by multiples of 90 degrees (clockwise).</summary>
public sealed class Rotate90Processor : IImageProcessor
{
    public Rotate90Processor(RotateMode mode) => Mode = mode;

    public RotateMode Mode { get; }

    public void Execute<TPixel>(Image<TPixel> image, Rectangle bounds)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (Mode == RotateMode.None)
        {
            return;
        }

        if (Mode == RotateMode.Rotate180)
        {
            foreach (ImageFrame<TPixel> frame in image.Frames)
            {
                frame.PixelBuffer.GetSpan().Reverse();
            }

            return;
        }

        foreach (ImageFrame<TPixel> frame in image.Frames)
        {
            int w = frame.Width, h = frame.Height;
            var target = new ImageFrame<TPixel>(h, w);
            Buffer2D<TPixel> src = frame.PixelBuffer;
            Buffer2D<TPixel> dst = target.PixelBuffer;
            bool cw = Mode == RotateMode.Rotate90;
            for (int y = 0; y < h; y++)
            {
                Span<TPixel> row = src.DangerousGetRowSpan(y);
                for (int x = 0; x < w; x++)
                {
                    if (cw)
                    {
                        dst[h - 1 - y, x] = row[x];
                    }
                    else
                    {
                        dst[y, w - 1 - x] = row[x];
                    }
                }
            }

            frame.SwapOrCopyPixelsBufferFrom(target);
        }
    }
}

/// <summary>Applies an affine transform (source → destination) with resampling. Uncovered pixels are transparent.</summary>
public sealed class AffineTransformProcessor : IImageProcessor
{
    public AffineTransformProcessor(Matrix3x2 matrix, Size targetSize, IResampler sampler)
    {
        Matrix = matrix;
        TargetSize = targetSize;
        Sampler = sampler;
    }

    public Matrix3x2 Matrix { get; }

    public Size TargetSize { get; }

    public IResampler Sampler { get; }

    /// <summary>Builds the transform for a rotation around the image center, sized to the rotated bounding box.</summary>
    public static AffineTransformProcessor CreateRotation(Size source, float degrees, IResampler sampler)
    {
        float rad = degrees * MathF.PI / 180f;
        Matrix3x2 m = Matrix3x2.CreateRotation(rad, new Vector2(source.Width / 2f, source.Height / 2f));
        return FitToBounds(source, m, sampler);
    }

    public static AffineTransformProcessor CreateSkew(Size source, float degreesX, float degreesY, IResampler sampler)
    {
        Matrix3x2 m = Matrix3x2.CreateSkew(degreesX * MathF.PI / 180f, degreesY * MathF.PI / 180f);
        return FitToBounds(source, m, sampler);
    }

    /// <summary>Translates the transform so that the transformed image starts at (0, 0) and sizes the canvas to fit.</summary>
    public static AffineTransformProcessor FitToBounds(Size source, Matrix3x2 m, IResampler sampler)
    {
        Vector2[] corners =
        {
            Vector2.Transform(Vector2.Zero, m),
            Vector2.Transform(new Vector2(source.Width, 0), m),
            Vector2.Transform(new Vector2(0, source.Height), m),
            Vector2.Transform(new Vector2(source.Width, source.Height), m),
        };
        float minX = corners.Min(c => c.X), minY = corners.Min(c => c.Y);
        float maxX = corners.Max(c => c.X), maxY = corners.Max(c => c.Y);

        // Snap tiny float errors so e.g. 90 degree rotations keep exact sizes.
        int w = Math.Max(1, (int)MathF.Ceiling(maxX - minX - 1e-3f));
        int h = Math.Max(1, (int)MathF.Ceiling(maxY - minY - 1e-3f));
        m *= Matrix3x2.CreateTranslation(-minX, -minY);
        return new AffineTransformProcessor(m, new Size(w, h), sampler);
    }

    public void Execute<TPixel>(Image<TPixel> image, Rectangle bounds)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (!Matrix3x2.Invert(Matrix, out Matrix3x2 inverse))
        {
            throw new ArgumentException("The transform matrix is not invertible.");
        }

        bool nearest = KnownResamplers.IsNearest(Sampler);
        float radius = nearest ? 0 : Sampler.Radius;

        foreach (ImageFrame<TPixel> frame in image.Frames)
        {
            int sw = frame.Width, sh = frame.Height;
            var source = new Vector4[sw * sh];
            PixelOperations.ToVector4<TPixel>(frame.PixelBuffer.GetSpan(), source);
            for (int i = 0; i < source.Length; i++)
            {
                source[i] = Numerics.Premultiply(source[i]);
            }

            var target = new ImageFrame<TPixel>(TargetSize.Width, TargetSize.Height);
            ParallelHelper.IterateRows(new Rectangle(Point.Empty, TargetSize), image.Configuration, y =>
            {
                var row = new Vector4[TargetSize.Width];
                for (int x = 0; x < row.Length; x++)
                {
                    Vector2 p = Vector2.Transform(new Vector2(x + 0.5f, y + 0.5f), inverse) - new Vector2(0.5f);
                    if (nearest)
                    {
                        int sx = (int)MathF.Round(p.X), sy = (int)MathF.Round(p.Y);
                        row[x] = (uint)sx < (uint)sw && (uint)sy < (uint)sh ? source[(sy * sw) + sx] : Vector4.Zero;
                    }
                    else
                    {
                        row[x] = Sample(source, sw, sh, p, radius);
                    }

                    row[x] = Numerics.UnPremultiply(Numerics.Clamp01(row[x]));
                }

                PixelOperations.FromVector4<TPixel>(row, target.PixelBuffer.DangerousGetRowSpan(y));
            });

            frame.SwapOrCopyPixelsBufferFrom(target);
        }
    }

    private Vector4 Sample(Vector4[] source, int sw, int sh, Vector2 p, float radius)
    {
        int x0 = (int)MathF.Ceiling(p.X - radius), x1 = (int)MathF.Floor(p.X + radius);
        int y0 = (int)MathF.Ceiling(p.Y - radius), y1 = (int)MathF.Floor(p.Y + radius);
        if (x1 < 0 || y1 < 0 || x0 >= sw || y0 >= sh)
        {
            return Vector4.Zero;
        }

        Vector4 sum = Vector4.Zero;
        float total = 0;
        for (int y = y0; y <= y1; y++)
        {
            float wy = Sampler.GetValue(y - p.Y);
            if (wy == 0)
            {
                continue;
            }

            for (int x = x0; x <= x1; x++)
            {
                float w = wy * Sampler.GetValue(x - p.X);
                total += w;
                if ((uint)x < (uint)sw && (uint)y < (uint)sh)
                {
                    sum += source[(y * sw) + x] * w;
                }
            }
        }

        return total == 0 ? Vector4.Zero : sum / total;
    }
}

/// <summary>Rotates and flips according to the EXIF orientation, then resets it.</summary>
public sealed class AutoOrientProcessor : IImageProcessor
{
    public void Execute<TPixel>(Image<TPixel> image, Rectangle bounds)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        ExifOrientationMode o = image.Metadata.Orientation;
        RotateMode rotate = o switch
        {
            ExifOrientationMode.BottomRight => RotateMode.Rotate180,
            ExifOrientationMode.LeftTop or ExifOrientationMode.RightTop => RotateMode.Rotate90,
            ExifOrientationMode.RightBottom or ExifOrientationMode.LeftBottom => RotateMode.Rotate270,
            _ => RotateMode.None,
        };
        FlipMode flip = o switch
        {
            ExifOrientationMode.TopRight or ExifOrientationMode.LeftTop or ExifOrientationMode.RightBottom => FlipMode.Horizontal,
            ExifOrientationMode.BottomLeft => FlipMode.Vertical,
            _ => FlipMode.None,
        };

        new Rotate90Processor(rotate).Execute(image, image.Bounds);
        new FlipProcessor(flip).Execute(image, image.Bounds);
        if (o != ExifOrientationMode.Unknown)
        {
            image.Metadata.Orientation = ExifOrientationMode.TopLeft;
        }
    }
}

public static class TransformExtensions
{
    public static IImageProcessingContext Crop(this IImageProcessingContext ctx, int width, int height) =>
        ctx.Crop(new Rectangle(0, 0, width, height));

    public static IImageProcessingContext Crop(this IImageProcessingContext ctx, Rectangle rectangle) =>
        ctx.ApplyProcessor(new CropProcessor(rectangle));

    public static IImageProcessingContext Flip(this IImageProcessingContext ctx, FlipMode mode) =>
        ctx.ApplyProcessor(new FlipProcessor(mode));

    public static IImageProcessingContext Rotate(this IImageProcessingContext ctx, RotateMode mode) =>
        ctx.ApplyProcessor(new Rotate90Processor(mode));

    /// <summary>Rotates clockwise by any angle. Multiples of 90 are lossless; others enlarge the canvas.</summary>
    public static IImageProcessingContext Rotate(this IImageProcessingContext ctx, float degrees) =>
        ctx.Rotate(degrees, KnownResamplers.Bicubic);

    public static IImageProcessingContext Rotate(this IImageProcessingContext ctx, float degrees, IResampler sampler)
    {
        float d = ((degrees % 360) + 360) % 360;
        if (MathF.Abs(d % 90) < 1e-4f || MathF.Abs((d % 90) - 90) < 1e-4f)
        {
            int q = (int)MathF.Round(d / 90) % 4;
            return ctx.Rotate((RotateMode)(q * 90));
        }

        return ctx.ApplyProcessor(AffineTransformProcessor.CreateRotation(ctx.GetCurrentSize(), d, sampler));
    }

    public static IImageProcessingContext RotateFlip(this IImageProcessingContext ctx, RotateMode rotateMode, FlipMode flipMode) =>
        ctx.Rotate(rotateMode).Flip(flipMode);

    public static IImageProcessingContext Skew(this IImageProcessingContext ctx, float degreesX, float degreesY) =>
        ctx.Skew(degreesX, degreesY, KnownResamplers.Bicubic);

    public static IImageProcessingContext Skew(this IImageProcessingContext ctx, float degreesX, float degreesY, IResampler sampler) =>
        ctx.ApplyProcessor(AffineTransformProcessor.CreateSkew(ctx.GetCurrentSize(), degreesX, degreesY, sampler));

    /// <summary>Applies an arbitrary affine matrix; the output is sized to fit the transformed image.</summary>
    public static IImageProcessingContext Transform(this IImageProcessingContext ctx, Matrix3x2 matrix, IResampler? sampler = null) =>
        ctx.ApplyProcessor(AffineTransformProcessor.FitToBounds(ctx.GetCurrentSize(), matrix, sampler ?? KnownResamplers.Bicubic));

    public static IImageProcessingContext AutoOrient(this IImageProcessingContext ctx) =>
        ctx.ApplyProcessor(new AutoOrientProcessor());
}
