using ImageSharpClone.Memory;
using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone;

/// <summary>A single frame of pixels. Static images have one frame; animations have several.</summary>
public sealed class ImageFrame<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    internal ImageFrame(int width, int height)
        : this(new Buffer2D<TPixel>(width, height), new ImageFrameMetadata())
    {
    }

    internal ImageFrame(int width, int height, TPixel background)
        : this(width, height)
    {
        PixelBuffer.GetSpan().Fill(background);
    }

    internal ImageFrame(Buffer2D<TPixel> buffer, ImageFrameMetadata metadata)
    {
        PixelBuffer = buffer;
        Metadata = metadata;
    }

    public int Width => PixelBuffer.Width;

    public int Height => PixelBuffer.Height;

    public Size Size => PixelBuffer.Size;

    public Rectangle Bounds => new(0, 0, Width, Height);

    public ImageFrameMetadata Metadata { get; }

    /// <summary>Gets the underlying pixel buffer.</summary>
    public Buffer2D<TPixel> PixelBuffer { get; }

    public TPixel this[int x, int y]
    {
        get => PixelBuffer[x, y];
        set => PixelBuffer[x, y] = value;
    }

    /// <summary>Gets a span over a single row. The span is invalidated by size-changing operations.</summary>
    public Span<TPixel> DangerousGetPixelRowSpan(int y)
    {
        if ((uint)y >= (uint)Height)
        {
            throw new ArgumentOutOfRangeException(nameof(y));
        }

        return PixelBuffer.DangerousGetRowSpan(y);
    }

    /// <summary>Gives safe scoped access to rows of pixels.</summary>
    public void ProcessPixelRows(PixelAccessorAction<TPixel> action) => action(new PixelAccessor<TPixel>(PixelBuffer));

    public void CopyPixelDataTo(Span<TPixel> destination) => PixelBuffer.GetSpan().CopyTo(destination);

    public ImageFrame<TPixel> Clone()
    {
        var clone = new ImageFrame<TPixel>(new Buffer2D<TPixel>(Width, Height, clean: false), Metadata.DeepClone());
        PixelBuffer.GetSpan().CopyTo(clone.PixelBuffer.GetSpan());
        return clone;
    }

    public ImageFrame<TPixel2> CloneAs<TPixel2>()
        where TPixel2 : unmanaged, IPixel<TPixel2>
    {
        var clone = new ImageFrame<TPixel2>(new Buffer2D<TPixel2>(Width, Height, clean: false), Metadata.DeepClone());
        PixelOperations.Convert<TPixel, TPixel2>(PixelBuffer.GetSpan(), clone.PixelBuffer.GetSpan());
        return clone;
    }

    /// <summary>Takes ownership of the pixels of <paramref name="other"/>; used by size-changing processors.</summary>
    internal void SwapOrCopyPixelsBufferFrom(ImageFrame<TPixel> other) => Buffer2D<TPixel>.SwapContents(PixelBuffer, other.PixelBuffer);
}

/// <summary>Callback that receives a <see cref="PixelAccessor{TPixel}"/>.</summary>
public delegate void PixelAccessorAction<TPixel>(PixelAccessor<TPixel> accessor)
    where TPixel : unmanaged, IPixel<TPixel>;

/// <summary>Callback that receives two <see cref="PixelAccessor{TPixel}"/> instances.</summary>
public delegate void PixelAccessorAction<TPixel1, TPixel2>(PixelAccessor<TPixel1> a, PixelAccessor<TPixel2> b)
    where TPixel1 : unmanaged, IPixel<TPixel1>
    where TPixel2 : unmanaged, IPixel<TPixel2>;

/// <summary>A stack-only accessor over the rows of a frame.</summary>
public readonly ref struct PixelAccessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly Buffer2D<TPixel> buffer;

    internal PixelAccessor(Buffer2D<TPixel> buffer) => this.buffer = buffer;

    public int Width => buffer.Width;

    public int Height => buffer.Height;

    public Span<TPixel> GetRowSpan(int y)
    {
        if ((uint)y >= (uint)buffer.Height)
        {
            throw new ArgumentOutOfRangeException(nameof(y));
        }

        return buffer.DangerousGetRowSpan(y);
    }
}
