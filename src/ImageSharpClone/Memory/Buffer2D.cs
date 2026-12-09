using System.Runtime.CompilerServices;

namespace ImageSharpClone.Memory;

/// <summary>A contiguous, row-major two dimensional buffer of unmanaged values.</summary>
public sealed class Buffer2D<T>
    where T : unmanaged
{
    private T[] data;

    public Buffer2D(int width, int height, bool clean = true)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Width must be positive.");
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), "Height must be positive.");
        }

        long length = (long)width * height;
        if (length > Array.MaxLength)
        {
            throw new InvalidImageContentException($"Requested buffer {width}x{height} is too large.");
        }

        Width = width;
        Height = height;
        data = clean ? new T[length] : GC.AllocateUninitializedArray<T>((int)length);
    }

    public int Width { get; private set; }

    public int Height { get; private set; }

    public Size Size => new(Width, Height);

    public ref T this[int x, int y]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if ((uint)x >= (uint)Width || (uint)y >= (uint)Height)
            {
                ThrowOutOfRange(x, y);
            }

            return ref data[(y * Width) + x];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> DangerousGetRowSpan(int y) => data.AsSpan(y * Width, Width);

    public Span<T> GetSpan() => data.AsSpan();

    public Memory<T> GetMemory() => data.AsMemory();

    public Memory<T> GetRowMemory(int y) => data.AsMemory(y * Width, Width);

    /// <summary>Swaps internal storage with another buffer. Used by size-changing processors.</summary>
    internal static void SwapContents(Buffer2D<T> a, Buffer2D<T> b)
    {
        (a.data, b.data) = (b.data, a.data);
        (a.Width, b.Width) = (b.Width, a.Width);
        (a.Height, b.Height) = (b.Height, a.Height);
    }

    private void ThrowOutOfRange(int x, int y) =>
        throw new ArgumentOutOfRangeException($"Coordinates ({x}, {y}) are outside the {Width}x{Height} buffer.");
}
