using System.Numerics;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone.Processing;

/// <summary>A frame reduced to a palette: one byte index per pixel.</summary>
public sealed class IndexedImageFrame
{
    public IndexedImageFrame(int width, int height, Rgba32[] palette, byte[] indices, int transparentIndex)
    {
        Width = width;
        Height = height;
        Palette = palette;
        Indices = indices;
        TransparentIndex = transparentIndex;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Gets the palette (at most 256 entries).</summary>
    public Rgba32[] Palette { get; }

    /// <summary>Gets the row-major palette indices.</summary>
    public byte[] Indices { get; }

    /// <summary>Gets the index of the fully transparent palette entry, or -1.</summary>
    public int TransparentIndex { get; }

    public ReadOnlySpan<byte> GetRow(int y) => Indices.AsSpan(y * Width, Width);
}

/// <summary>Options shared by all quantizers.</summary>
public sealed class QuantizerOptions
{
    private int maxColors = 256;

    /// <summary>Gets or sets the maximum number of palette entries (2..256).</summary>
    public int MaxColors
    {
        get => maxColors;
        set => maxColors = Math.Clamp(value, 2, 256);
    }

    /// <summary>Gets or sets the dithering algorithm. Null disables dithering.</summary>
    public IDither? Dither { get; set; } = KnownDitherings.FloydSteinberg;

    /// <summary>Gets or sets the dithering strength in [0, 1].</summary>
    public float DitherScale { get; set; } = 1f;

    /// <summary>Gets or sets the alpha (0..255) below which a pixel becomes fully transparent.</summary>
    public byte TransparencyThreshold { get; set; } = 128;
}

/// <summary>Reduces the colors of a frame to a palette.</summary>
public interface IQuantizer
{
    QuantizerOptions Options { get; }

    IndexedImageFrame Quantize<TPixel>(ImageFrame<TPixel> frame)
        where TPixel : unmanaged, IPixel<TPixel>;
}

/// <summary>Built-in quantizers.</summary>
public static class KnownQuantizers
{
    public static IQuantizer Octree => new OctreeQuantizer();

    public static IQuantizer WebSafe => new PaletteQuantizer(PaletteQuantizer.WebSafePalette);

    public static IQuantizer BlackWhite => new PaletteQuantizer(new[] { Color.Black, Color.White });
}

/// <summary>Base class: builds a palette, then maps pixels (optionally dithered) onto it.</summary>
public abstract class QuantizerBase : IQuantizer
{
    protected QuantizerBase(QuantizerOptions? options) => Options = options ?? new QuantizerOptions();

    public QuantizerOptions Options { get; }

    public IndexedImageFrame Quantize<TPixel>(ImageFrame<TPixel> frame)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int w = frame.Width;
        int h = frame.Height;
        var pixels = new Rgba32[w * h];
        PixelOperations.ToRgba32<TPixel>(frame.PixelBuffer.GetSpan(), pixels);

        byte threshold = Options.TransparencyThreshold;
        bool hasTransparency = false;
        foreach (Rgba32 p in pixels)
        {
            if (p.A < threshold)
            {
                hasTransparency = true;
                break;
            }
        }

        int maxOpaque = hasTransparency ? Options.MaxColors - 1 : Options.MaxColors;
        List<Rgba32> palette = BuildPalette(pixels, maxOpaque, threshold);
        if (palette.Count == 0)
        {
            palette.Add(new Rgba32(0, 0, 0, 255));
        }

        int transparentIndex = -1;
        if (hasTransparency)
        {
            transparentIndex = palette.Count;
            palette.Add(new Rgba32(0, 0, 0, 0));
        }

        Rgba32[] pal = palette.ToArray();
        byte[] indices = new byte[w * h];
        var map = new PaletteMap(pal, transparentIndex);
        IDither? dither = Options.Dither;
        if (dither is null || Options.DitherScale <= 0)
        {
            for (int i = 0; i < pixels.Length; i++)
            {
                indices[i] = pixels[i].A < threshold ? (byte)transparentIndex : map.GetClosest(pixels[i]);
            }
        }
        else
        {
            dither.Apply(pixels, w, h, indices, map, threshold, (byte)Math.Max(transparentIndex, 0), Options.DitherScale);
        }

        return new IndexedImageFrame(w, h, pal, indices, transparentIndex);
    }

    /// <summary>Builds a palette of at most <paramref name="maxColors"/> opaque colors.</summary>
    protected abstract List<Rgba32> BuildPalette(Rgba32[] pixels, int maxColors, byte transparencyThreshold);
}

/// <summary>Finds the nearest palette entry for a color, with caching.</summary>
public sealed class PaletteMap
{
    private readonly Rgba32[] palette;
    private readonly int transparentIndex;
    private readonly Dictionary<uint, byte> cache = new();

    public PaletteMap(Rgba32[] palette, int transparentIndex)
    {
        this.palette = palette;
        this.transparentIndex = transparentIndex;
    }

    public Rgba32[] Palette => palette;

    public byte GetClosest(Rgba32 c)
    {
        c.A = 255;
        uint key = c.PackedValue;
        if (cache.TryGetValue(key, out byte idx))
        {
            return idx;
        }

        int best = 0;
        int bestDist = int.MaxValue;
        for (int i = 0; i < palette.Length; i++)
        {
            if (i == transparentIndex)
            {
                continue;
            }

            Rgba32 p = palette[i];
            int dr = p.R - c.R;
            int dg = p.G - c.G;
            int db = p.B - c.B;
            int d = (dr * dr) + (dg * dg) + (db * db);
            if (d < bestDist)
            {
                bestDist = d;
                best = i;
                if (d == 0)
                {
                    break;
                }
            }
        }

        if (cache.Count < 1 << 18)
        {
            cache[key] = (byte)best;
        }

        return (byte)best;
    }
}

/// <summary>Classic octree color quantizer (Gervautz &amp; Purgathofer).</summary>
public sealed class OctreeQuantizer : QuantizerBase
{
    private const int MaxDepth = 8;

    public OctreeQuantizer(QuantizerOptions? options = null)
        : base(options)
    {
    }

    protected override List<Rgba32> BuildPalette(Rgba32[] pixels, int maxColors, byte transparencyThreshold)
    {
        var tree = new Octree();
        foreach (Rgba32 p in pixels)
        {
            if (p.A < transparencyThreshold)
            {
                continue;
            }

            tree.Add(p);
            while (tree.LeafCount > maxColors)
            {
                tree.Reduce();
            }
        }

        var result = new List<Rgba32>(maxColors);
        tree.CollectLeaves(tree.Root, result);
        return result;
    }

    private sealed class Node
    {
        public bool IsLeaf;
        public long R;
        public long G;
        public long B;
        public long Count;
        public Node?[] Children = new Node?[8];
    }

    private sealed class Octree
    {
        private readonly List<Node>[] reducible = Enumerable.Range(0, MaxDepth).Select(_ => new List<Node>()).ToArray();

        public Octree() => Root = new Node();

        public Node Root { get; }

        public int LeafCount { get; private set; }

        public void Add(Rgba32 c)
        {
            Node node = Root;
            for (int level = 0; ; level++)
            {
                if (node.IsLeaf)
                {
                    node.R += c.R;
                    node.G += c.G;
                    node.B += c.B;
                    node.Count++;
                    return;
                }

                int shift = 7 - level;
                int idx = (((c.R >> shift) & 1) << 2) | (((c.G >> shift) & 1) << 1) | ((c.B >> shift) & 1);
                Node? child = node.Children[idx];
                if (child is null)
                {
                    child = new Node();
                    if (level + 1 == MaxDepth)
                    {
                        child.IsLeaf = true;
                        LeafCount++;
                    }
                    else
                    {
                        reducible[level + 1].Add(child);
                    }

                    node.Children[idx] = child;
                }

                node = child;
            }
        }

        public void Reduce()
        {
            int level = MaxDepth - 1;
            while (level > 0 && reducible[level].Count == 0)
            {
                level--;
            }

            Node node;
            if (level == 0 && reducible[0].Count == 0)
            {
                node = Root;
            }
            else
            {
                List<Node> list = reducible[level];
                node = list[^1];
                list.RemoveAt(list.Count - 1);
            }

            int removed = 0;
            for (int i = 0; i < 8; i++)
            {
                Node? child = node.Children[i];
                if (child is null)
                {
                    continue;
                }

                Merge(child, node);
                removed++;
                node.Children[i] = null;
            }

            node.IsLeaf = true;
            LeafCount -= removed - 1;
        }

        public void CollectLeaves(Node node, List<Rgba32> result)
        {
            if (node.IsLeaf)
            {
                if (node.Count > 0)
                {
                    result.Add(new Rgba32((byte)(node.R / node.Count), (byte)(node.G / node.Count), (byte)(node.B / node.Count), 255));
                }

                return;
            }

            foreach (Node? c in node.Children)
            {
                if (c is not null)
                {
                    CollectLeaves(c, result);
                }
            }
        }

        // A child is always a leaf here: deeper levels are reduced first.
        private static void Merge(Node child, Node into)
        {
            if (!child.IsLeaf)
            {
                foreach (Node? c in child.Children)
                {
                    if (c is not null)
                    {
                        Merge(c, into);
                    }
                }

                return;
            }

            into.R += child.R;
            into.G += child.G;
            into.B += child.B;
            into.Count += child.Count;
        }
    }
}

/// <summary>Maps colors onto a fixed, user supplied palette.</summary>
public sealed class PaletteQuantizer : QuantizerBase
{
    private readonly Rgba32[] palette;

    public PaletteQuantizer(IEnumerable<Color> palette, QuantizerOptions? options = null)
        : base(options) => this.palette = palette.Select(c => c.ToRgba32() with { A = 255 }).Take(256).ToArray();

    /// <summary>Gets the 216 color web-safe palette.</summary>
    public static Color[] WebSafePalette { get; } = BuildWebSafe();

    protected override List<Rgba32> BuildPalette(Rgba32[] pixels, int maxColors, byte transparencyThreshold) =>
        palette.Take(maxColors).ToList();

    private static Color[] BuildWebSafe()
    {
        var list = new List<Color>(216);
        for (int r = 0; r < 6; r++)
        {
            for (int g = 0; g < 6; g++)
            {
                for (int b = 0; b < 6; b++)
                {
                    list.Add(Color.FromRgb((byte)(r * 51), (byte)(g * 51), (byte)(b * 51)));
                }
            }
        }

        return list.ToArray();
    }
}

/// <summary>A dithering algorithm used while mapping pixels to a palette.</summary>
public interface IDither
{
    void Apply(Rgba32[] pixels, int width, int height, byte[] indices, PaletteMap map, byte transparencyThreshold, byte transparentIndex, float scale);
}

/// <summary>Built-in dithering algorithms.</summary>
public static class KnownDitherings
{
    public static IDither FloydSteinberg { get; } = new ErrorDither(new float[,] { { 0, 0, 7 }, { 3, 5, 1 } }, 1, 16);

    public static IDither Atkinson { get; } = new ErrorDither(new float[,] { { 0, 0, 1, 1 }, { 1, 1, 1, 0 }, { 0, 1, 0, 0 } }, 1, 8);

    public static IDither JarvisJudiceNinke { get; } = new ErrorDither(new float[,] { { 0, 0, 0, 7, 5 }, { 3, 5, 7, 5, 3 }, { 1, 3, 5, 3, 1 } }, 2, 48);

    public static IDither Stucki { get; } = new ErrorDither(new float[,] { { 0, 0, 0, 8, 4 }, { 2, 4, 8, 4, 2 }, { 1, 2, 4, 2, 1 } }, 2, 42);

    public static IDither Sierra3 { get; } = new ErrorDither(new float[,] { { 0, 0, 0, 5, 3 }, { 2, 4, 5, 4, 2 }, { 0, 2, 3, 2, 0 } }, 2, 32);

    public static IDither Bayer4x4 { get; } = new OrderedDither(4);

    public static IDither Bayer8x8 { get; } = new OrderedDither(8);
}

/// <summary>Error diffusion dithering driven by a diffusion matrix.</summary>
public sealed class ErrorDither : IDither
{
    private readonly float[,] matrix;
    private readonly int offset;

    /// <param name="matrix">Diffusion weights; row 0 is the current row.</param>
    /// <param name="offset">Column of the current pixel inside the matrix.</param>
    /// <param name="divisor">Divides every weight.</param>
    public ErrorDither(float[,] matrix, int offset, float divisor)
    {
        this.matrix = (float[,])matrix.Clone();
        for (int y = 0; y < matrix.GetLength(0); y++)
        {
            for (int x = 0; x < matrix.GetLength(1); x++)
            {
                this.matrix[y, x] /= divisor;
            }
        }

        this.offset = offset;
    }

    public void Apply(Rgba32[] pixels, int width, int height, byte[] indices, PaletteMap map, byte threshold, byte transparentIndex, float scale)
    {
        var work = new Vector3[pixels.Length];
        for (int i = 0; i < pixels.Length; i++)
        {
            work[i] = new Vector3(pixels[i].R, pixels[i].G, pixels[i].B);
        }

        int rows = matrix.GetLength(0);
        int cols = matrix.GetLength(1);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * width) + x;
                if (pixels[i].A < threshold)
                {
                    indices[i] = transparentIndex;
                    continue;
                }

                Vector3 v = Vector3.Clamp(work[i], Vector3.Zero, new Vector3(255));
                var c = new Rgba32((byte)(v.X + 0.5f), (byte)(v.Y + 0.5f), (byte)(v.Z + 0.5f), 255);
                byte idx = map.GetClosest(c);
                indices[i] = idx;
                Rgba32 chosen = map.Palette[idx];
                Vector3 error = (v - new Vector3(chosen.R, chosen.G, chosen.B)) * scale;

                for (int my = 0; my < rows; my++)
                {
                    int ty = y + my;
                    if (ty >= height)
                    {
                        break;
                    }

                    for (int mx = 0; mx < cols; mx++)
                    {
                        float wgt = matrix[my, mx];
                        if (wgt == 0)
                        {
                            continue;
                        }

                        int tx = x + mx - offset;
                        if ((uint)tx < (uint)width)
                        {
                            work[(ty * width) + tx] += error * wgt;
                        }
                    }
                }
            }
        }
    }
}

/// <summary>Ordered (Bayer matrix) dithering.</summary>
public sealed class OrderedDither : IDither
{
    private readonly float[,] thresholds;
    private readonly int size;

    public OrderedDither(int size)
    {
        if (size is not (2 or 4 or 8 or 16))
        {
            throw new ArgumentOutOfRangeException(nameof(size), "Size must be 2, 4, 8 or 16.");
        }

        this.size = size;
        int[,] m = { { 0, 2 }, { 3, 1 } };
        for (int n = 2; n < size; n *= 2)
        {
            int[,] next = new int[n * 2, n * 2];
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    int v = m[y, x] * 4;
                    next[y, x] = v;
                    next[y, x + n] = v + 2;
                    next[y + n, x] = v + 3;
                    next[y + n, x + n] = v + 1;
                }
            }

            m = next;
        }

        thresholds = new float[size, size];
        float count = size * size;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                thresholds[y, x] = ((m[y, x] + 0.5f) / count) - 0.5f;
            }
        }
    }

    public void Apply(Rgba32[] pixels, int width, int height, byte[] indices, PaletteMap map, byte threshold, byte transparentIndex, float scale)
    {
        // Spread is the approximate distance between palette colors.
        float spread = 255f / MathF.Max(1, MathF.Cbrt(map.Palette.Length) - 1) * scale;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * width) + x;
                Rgba32 p = pixels[i];
                if (p.A < threshold)
                {
                    indices[i] = transparentIndex;
                    continue;
                }

                float t = thresholds[y % size, x % size] * spread;
                var c = new Rgba32(Clamp(p.R + t), Clamp(p.G + t), Clamp(p.B + t), 255);
                indices[i] = map.GetClosest(c);
            }
        }
    }

    private static byte Clamp(float v) => (byte)Math.Clamp((int)(v + 0.5f), 0, 255);
}
