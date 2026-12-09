using System.Collections;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone;

/// <summary>The ordered frames of an <see cref="Image{TPixel}"/>. All frames share the image size.</summary>
public sealed class ImageFrameCollection<TPixel> : IEnumerable<ImageFrame<TPixel>>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly List<ImageFrame<TPixel>> frames;
    private readonly Image<TPixel> parent;

    internal ImageFrameCollection(Image<TPixel> parent, IEnumerable<ImageFrame<TPixel>> frames)
    {
        this.parent = parent;
        this.frames = new List<ImageFrame<TPixel>>(frames);
        if (this.frames.Count == 0)
        {
            throw new ArgumentException("An image must have at least one frame.", nameof(frames));
        }

        ImageFrame<TPixel> root = this.frames[0];
        foreach (ImageFrame<TPixel> f in this.frames)
        {
            if (f.Width != root.Width || f.Height != root.Height)
            {
                throw new ArgumentException("All frames must have the same dimensions.", nameof(frames));
            }
        }
    }

    public int Count => frames.Count;

    public ImageFrame<TPixel> RootFrame => frames[0];

    public ImageFrame<TPixel> this[int index] => frames[index];

    /// <summary>Adds a copy of <paramref name="source"/> as a new last frame.</summary>
    public ImageFrame<TPixel> AddFrame(ImageFrame<TPixel> source)
    {
        ValidateSize(source.Width, source.Height);
        ImageFrame<TPixel> clone = source.Clone();
        frames.Add(clone);
        return clone;
    }

    /// <summary>Adds a frame built from raw pixel data (row-major, Width*Height long).</summary>
    public ImageFrame<TPixel> AddFrame(ReadOnlySpan<TPixel> pixels)
    {
        if (pixels.Length < parent.Width * parent.Height)
        {
            throw new ArgumentException("Not enough pixel data for a frame.", nameof(pixels));
        }

        var frame = new ImageFrame<TPixel>(parent.Width, parent.Height);
        pixels[..(parent.Width * parent.Height)].CopyTo(frame.PixelBuffer.GetSpan());
        frames.Add(frame);
        return frame;
    }

    /// <summary>Creates a new blank frame (optionally filled) and appends it.</summary>
    public ImageFrame<TPixel> CreateFrame(TPixel background = default)
    {
        var frame = new ImageFrame<TPixel>(parent.Width, parent.Height, background);
        frames.Add(frame);
        return frame;
    }

    public ImageFrame<TPixel> InsertFrame(int index, ImageFrame<TPixel> source)
    {
        ValidateSize(source.Width, source.Height);
        ImageFrame<TPixel> clone = source.Clone();
        frames.Insert(index, clone);
        return clone;
    }

    public void RemoveFrame(int index)
    {
        if (frames.Count == 1)
        {
            throw new InvalidOperationException("Cannot remove the last frame of an image.");
        }

        frames.RemoveAt(index);
    }

    public void MoveFrame(int sourceIndex, int destinationIndex)
    {
        ImageFrame<TPixel> f = frames[sourceIndex];
        frames.RemoveAt(sourceIndex);
        frames.Insert(destinationIndex, f);
    }

    public bool Contains(ImageFrame<TPixel> frame) => frames.Contains(frame);

    public int IndexOf(ImageFrame<TPixel> frame) => frames.IndexOf(frame);

    /// <summary>Creates a new single-frame image from a copy of the frame at <paramref name="index"/>.</summary>
    public Image<TPixel> CloneFrame(int index) =>
        new(parent.Configuration, parent.Metadata.DeepClone(), new[] { frames[index].Clone() });

    /// <summary>Removes the frame at <paramref name="index"/> and returns it as a new image.</summary>
    public Image<TPixel> ExportFrame(int index)
    {
        ImageFrame<TPixel> f = frames[index];
        RemoveFrame(index);
        return new Image<TPixel>(parent.Configuration, parent.Metadata.DeepClone(), new[] { f });
    }

    public IEnumerator<ImageFrame<TPixel>> GetEnumerator() => frames.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private void ValidateSize(int w, int h)
    {
        if (w != parent.Width || h != parent.Height)
        {
            throw new ArgumentException($"Frame must be {parent.Width}x{parent.Height}.");
        }
    }
}
