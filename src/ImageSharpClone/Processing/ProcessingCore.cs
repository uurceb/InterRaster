using System.Numerics;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone.Processing;

/// <summary>An operation that can be applied to an image.</summary>
public interface IImageProcessor
{
    /// <summary>Applies the operation to every frame of <paramref name="image"/>, limited to <paramref name="bounds"/> where meaningful.</summary>
    void Execute<TPixel>(Image<TPixel> image, Rectangle bounds)
        where TPixel : unmanaged, IPixel<TPixel>;
}

/// <summary>The fluent context passed to <c>Mutate</c> / <c>Clone</c> callbacks.</summary>
public interface IImageProcessingContext
{
    Configuration Configuration { get; }

    /// <summary>Gets a bag for sharing state between processors in one pipeline.</summary>
    IDictionary<object, object> Properties { get; }

    /// <summary>Gets the size of the image as it is at this point in the pipeline.</summary>
    Size GetCurrentSize();

    IImageProcessingContext ApplyProcessor(IImageProcessor processor);

    IImageProcessingContext ApplyProcessor(IImageProcessor processor, Rectangle rectangle);
}

internal sealed class ImageProcessingContext<TPixel> : IImageProcessingContext
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly Image<TPixel> image;

    public ImageProcessingContext(Image<TPixel> image) => this.image = image;

    public Configuration Configuration => image.Configuration;

    public IDictionary<object, object> Properties { get; } = new Dictionary<object, object>();

    public Size GetCurrentSize() => image.Size;

    public IImageProcessingContext ApplyProcessor(IImageProcessor processor) => ApplyProcessor(processor, image.Bounds);

    public IImageProcessingContext ApplyProcessor(IImageProcessor processor, Rectangle rectangle)
    {
        Rectangle bounds = Rectangle.Intersect(rectangle, image.Bounds);
        if (!bounds.IsEmpty)
        {
            processor.Execute(image, bounds);
        }

        return this;
    }
}

/// <summary>Entry points of the processing API: <c>image.Mutate(x =&gt; x.Resize(...))</c>.</summary>
public static class ProcessingExtensions
{
    /// <summary>Applies the operations in place.</summary>
    public static void Mutate(this Image image, Action<IImageProcessingContext> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        image.Accept(new MutateVisitor(operation));
    }

    public static void Mutate<TPixel>(this Image<TPixel> image, Action<IImageProcessingContext> operation)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        ArgumentNullException.ThrowIfNull(operation);
        operation(new ImageProcessingContext<TPixel>(image));
    }

    public static void Mutate(this Image image, params IImageProcessor[] processors) =>
        image.Mutate(ctx =>
        {
            foreach (IImageProcessor p in processors)
            {
                ctx.ApplyProcessor(p);
            }
        });

    /// <summary>Applies the operations to a deep copy and returns it; the source is untouched.</summary>
    public static Image<TPixel> Clone<TPixel>(this Image<TPixel> image, Action<IImageProcessingContext> operation)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Image<TPixel> clone = image.Clone();
        clone.Mutate(operation);
        return clone;
    }

    public static Image Clone(this Image image, Action<IImageProcessingContext> operation)
    {
        var visitor = new CloneVisitor(operation);
        image.Accept(visitor);
        return visitor.Result!;
    }

    private sealed class MutateVisitor(Action<IImageProcessingContext> operation) : IImageVisitor
    {
        public void Visit<TPixel>(Image<TPixel> image)
            where TPixel : unmanaged, IPixel<TPixel> => operation(new ImageProcessingContext<TPixel>(image));
    }

    private sealed class CloneVisitor(Action<IImageProcessingContext> operation) : IImageVisitor
    {
        public Image? Result { get; private set; }

        public void Visit<TPixel>(Image<TPixel> image)
            where TPixel : unmanaged, IPixel<TPixel> => Result = image.Clone(operation);
    }
}

/// <summary>Base class for processors that work frame by frame without changing the size.</summary>
public abstract class FrameProcessor : IImageProcessor
{
    public void Execute<TPixel>(Image<TPixel> image, Rectangle bounds)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        foreach (ImageFrame<TPixel> frame in image.Frames)
        {
            ProcessFrame(frame, bounds, image.Configuration);
        }
    }

    protected abstract void ProcessFrame<TPixel>(ImageFrame<TPixel> frame, Rectangle bounds, Configuration configuration)
        where TPixel : unmanaged, IPixel<TPixel>;
}

/// <summary>Base class for per-pixel processors operating on rows of <see cref="Vector4"/> (RGBA in [0, 1]).</summary>
public abstract class RowVectorProcessor : FrameProcessor
{
    protected sealed override void ProcessFrame<TPixel>(ImageFrame<TPixel> frame, Rectangle bounds, Configuration configuration)
    {
        ParallelHelper.IterateRows(bounds, configuration, y =>
        {
            Span<TPixel> row = frame.PixelBuffer.DangerousGetRowSpan(y).Slice(bounds.X, bounds.Width);
            Vector4[] buffer = new Vector4[bounds.Width];
            PixelOperations.ToVector4<TPixel>(row, buffer);
            ProcessRow(buffer, bounds.X, y);
            PixelOperations.FromVector4<TPixel>(buffer, row);
        });
    }

    /// <summary>Transforms one row segment in place. <paramref name="x"/> is the image x of <c>row[0]</c>.</summary>
    protected abstract void ProcessRow(Span<Vector4> row, int x, int y);
}

/// <summary>Helpers for parallel row iteration.</summary>
public static class ParallelHelper
{
    public static void IterateRows(Rectangle bounds, Configuration configuration, Action<int> body)
    {
        long work = (long)bounds.Width * bounds.Height;
        if (configuration.MaxDegreeOfParallelism == 1 || work < 16_384 || bounds.Height < 2)
        {
            for (int y = bounds.Top; y < bounds.Bottom; y++)
            {
                body(y);
            }

            return;
        }

        Parallel.For(bounds.Top, bounds.Bottom, configuration.GetParallelOptions(), body);
    }
}

/// <summary>Vector math helpers.</summary>
internal static class Numerics
{
    public static Vector4 Premultiply(Vector4 v) => new(v.X * v.W, v.Y * v.W, v.Z * v.W, v.W);

    public static Vector4 UnPremultiply(Vector4 v) => v.W <= 0 ? Vector4.Zero : new(v.X / v.W, v.Y / v.W, v.Z / v.W, v.W);

    public static Vector4 Clamp01(Vector4 v) => Vector4.Clamp(v, Vector4.Zero, Vector4.One);

    /// <summary>Porter-Duff "source over" of non-premultiplied colors.</summary>
    public static Vector4 Over(Vector4 dst, Vector4 src)
    {
        float a = src.W + (dst.W * (1 - src.W));
        if (a <= 0)
        {
            return Vector4.Zero;
        }

        Vector3 c = ((new Vector3(src.X, src.Y, src.Z) * src.W) + (new Vector3(dst.X, dst.Y, dst.Z) * dst.W * (1 - src.W))) / a;
        return new Vector4(c, a);
    }

    // sRGB companding
    public static float Expand(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

    public static float Compress(float c) => c <= 0.0031308f ? c * 12.92f : (1.055f * MathF.Pow(c, 1 / 2.4f)) - 0.055f;

    public static Vector4 Expand(Vector4 v) => new(Expand(v.X), Expand(v.Y), Expand(v.Z), v.W);

    public static Vector4 Compress(Vector4 v) => new(Compress(MathF.Max(0, v.X)), Compress(MathF.Max(0, v.Y)), Compress(MathF.Max(0, v.Z)), v.W);
}
