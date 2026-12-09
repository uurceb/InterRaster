using ImageSharpClone.Formats;
using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone;

/// <summary>
/// Visitor used to recover the concrete pixel type of a non-generic <see cref="Image"/>.
/// </summary>
public interface IImageVisitor
{
    void Visit<TPixel>(Image<TPixel> image)
        where TPixel : unmanaged, IPixel<TPixel>;
}

/// <summary>Pixel-type agnostic base class of all images.</summary>
public abstract partial class Image : IDisposable
{
    private bool disposed;

    protected Image(Configuration configuration, ImageMetadata metadata)
    {
        Configuration = configuration ?? Configuration.Default;
        Metadata = metadata ?? new ImageMetadata();
    }

    public Configuration Configuration { get; }

    public ImageMetadata Metadata { get; }

    public abstract int Width { get; }

    public abstract int Height { get; }

    public Size Size => new(Width, Height);

    public Rectangle Bounds => new(0, 0, Width, Height);

    public abstract int FrameCount { get; }

    /// <summary>Gets the bits per pixel of the in-memory pixel format.</summary>
    public abstract int BitsPerPixel { get; }

    /// <summary>Gets the CLR type of the in-memory pixel format.</summary>
    public abstract Type PixelType { get; }

    /// <summary>Encodes the image to a stream with a specific encoder.</summary>
    public void Save(Stream stream, IImageEncoder encoder)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(encoder);
        EnsureNotDisposed();
        Accept(new EncodeVisitor(encoder, stream));
    }

    /// <summary>Returns a deep copy converted to another pixel format.</summary>
    public abstract Image<TPixel2> CloneAs<TPixel2>()
        where TPixel2 : unmanaged, IPixel<TPixel2>;

    /// <summary>Dispatches to <see cref="IImageVisitor.Visit{TPixel}"/> with the concrete pixel type.</summary>
    public abstract void Accept(IImageVisitor visitor);

    public void Dispose()
    {
        disposed = true;
        GC.SuppressFinalize(this);
    }

    protected void EnsureNotDisposed()
    {
        if (disposed)
        {
            throw new ObjectDisposedException(GetType().Name);
        }
    }

    private sealed class EncodeVisitor(IImageEncoder encoder, Stream stream) : IImageVisitor
    {
        public void Visit<TPixel>(Image<TPixel> image)
            where TPixel : unmanaged, IPixel<TPixel> => encoder.Encode(image, stream);
    }
}

/// <summary>An image with a statically known pixel format.</summary>
public sealed class Image<TPixel> : Image
    where TPixel : unmanaged, IPixel<TPixel>
{
    public Image(int width, int height)
        : this(Configuration.Default, width, height)
    {
    }

    public Image(int width, int height, TPixel background)
        : this(Configuration.Default, width, height, background)
    {
    }

    public Image(Configuration configuration, int width, int height)
        : this(configuration, width, height, default)
    {
    }

    public Image(Configuration configuration, int width, int height, TPixel background)
        : base(configuration, new ImageMetadata())
    {
        Frames = new ImageFrameCollection<TPixel>(this, new[] { new ImageFrame<TPixel>(width, height, background) });
    }

    internal Image(Configuration configuration, ImageMetadata metadata, IEnumerable<ImageFrame<TPixel>> frames)
        : base(configuration, metadata)
    {
        Frames = new ImageFrameCollection<TPixel>(this, frames);
    }

    public ImageFrameCollection<TPixel> Frames { get; }

    public override int Width => Frames.RootFrame.Width;

    public override int Height => Frames.RootFrame.Height;

    public override int FrameCount => Frames.Count;

    public override int BitsPerPixel => TPixel.BitsPerPixel;

    public override Type PixelType => typeof(TPixel);

    /// <summary>Gets or sets a pixel of the root frame.</summary>
    public TPixel this[int x, int y]
    {
        get => Frames.RootFrame[x, y];
        set => Frames.RootFrame[x, y] = value;
    }

    /// <summary>Provides scoped row access to the root frame.</summary>
    public void ProcessPixelRows(PixelAccessorAction<TPixel> action)
    {
        EnsureNotDisposed();
        Frames.RootFrame.ProcessPixelRows(action);
    }

    /// <summary>Provides scoped row access to this image and another one at the same time.</summary>
    public void ProcessPixelRows<TPixel2>(Image<TPixel2> other, PixelAccessorAction<TPixel, TPixel2> action)
        where TPixel2 : unmanaged, IPixel<TPixel2>
    {
        EnsureNotDisposed();
        action(new PixelAccessor<TPixel>(Frames.RootFrame.PixelBuffer), new PixelAccessor<TPixel2>(other.Frames.RootFrame.PixelBuffer));
    }

    /// <summary>Gets a span over one row of the root frame.</summary>
    public Span<TPixel> DangerousGetPixelRowSpan(int y) => Frames.RootFrame.DangerousGetPixelRowSpan(y);

    public void CopyPixelDataTo(Span<TPixel> destination) => Frames.RootFrame.CopyPixelDataTo(destination);

    public void CopyPixelDataTo(Span<byte> destination) =>
        Frames.RootFrame.CopyPixelDataTo(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, TPixel>(destination));

    public Image<TPixel> Clone()
    {
        EnsureNotDisposed();
        return new Image<TPixel>(Configuration, Metadata.DeepClone(), Frames.Select(f => f.Clone()).ToList());
    }

    public override Image<TPixel2> CloneAs<TPixel2>()
    {
        EnsureNotDisposed();
        return new Image<TPixel2>(Configuration, Metadata.DeepClone(), Frames.Select(f => f.CloneAs<TPixel2>()).ToList());
    }

    public override void Accept(IImageVisitor visitor)
    {
        EnsureNotDisposed();
        visitor.Visit(this);
    }

    public override string ToString() => $"Image<{typeof(TPixel).Name}>: {Width}x{Height}, {FrameCount} frame(s)";
}
