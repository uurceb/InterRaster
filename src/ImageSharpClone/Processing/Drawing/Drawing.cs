using System.Numerics;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone.Processing;

/// <summary>Porter-Duff blend modes for <see cref="DrawImageProcessor"/>.</summary>
public enum PixelColorBlendingMode
{
    Normal,
    Multiply,
    Add,
    Subtract,
    Screen,
    Darken,
    Lighten,
    Overlay,
    HardLight,
}

/// <summary>Composites another image on top of this one.</summary>
public sealed class DrawImageProcessor : FrameProcessor
{
    private readonly Image foreground;

    public DrawImageProcessor(Image foreground, Point location, float opacity, PixelColorBlendingMode mode = PixelColorBlendingMode.Normal)
    {
        this.foreground = foreground;
        Location = location;
        Opacity = Math.Clamp(opacity, 0, 1);
        BlendMode = mode;
    }

    public Point Location { get; }

    public float Opacity { get; }

    public PixelColorBlendingMode BlendMode { get; }

    protected override void ProcessFrame<TPixel>(ImageFrame<TPixel> frame, Rectangle bounds, Configuration configuration)
    {
        using Image<RgbaVector> fg = foreground.CloneAs<RgbaVector>();
        Rectangle target = Rectangle.Intersect(new Rectangle(Location, fg.Size), bounds);
        if (target.IsEmpty)
        {
            return;
        }

        ParallelHelper.IterateRows(target, configuration, y =>
        {
            Span<TPixel> dst = frame.PixelBuffer.DangerousGetRowSpan(y).Slice(target.X, target.Width);
            Span<RgbaVector> src = fg.DangerousGetPixelRowSpan(y - Location.Y).Slice(target.X - Location.X, target.Width);
            var row = new Vector4[target.Width];
            PixelOperations.ToVector4<TPixel>(dst, row);
            for (int i = 0; i < row.Length; i++)
            {
                Vector4 s = src[i].ToVector4();
                s.W *= Opacity;
                row[i] = Blend(row[i], s, BlendMode);
            }

            PixelOperations.FromVector4<TPixel>(row, dst);
        });
    }

    internal static Vector4 Blend(Vector4 dst, Vector4 src, PixelColorBlendingMode mode)
    {
        if (mode == PixelColorBlendingMode.Normal)
        {
            return Numerics.Over(dst, src);
        }

        Vector3 b = new(dst.X, dst.Y, dst.Z);
        Vector3 s = new(src.X, src.Y, src.Z);
        Vector3 mixed = mode switch
        {
            PixelColorBlendingMode.Multiply => b * s,
            PixelColorBlendingMode.Add => Vector3.Min(Vector3.One, b + s),
            PixelColorBlendingMode.Subtract => Vector3.Max(Vector3.Zero, b - s),
            PixelColorBlendingMode.Screen => Vector3.One - ((Vector3.One - b) * (Vector3.One - s)),
            PixelColorBlendingMode.Darken => Vector3.Min(b, s),
            PixelColorBlendingMode.Lighten => Vector3.Max(b, s),
            PixelColorBlendingMode.Overlay => HardLight(s, b),
            PixelColorBlendingMode.HardLight => HardLight(b, s),
            _ => s,
        };

        // The blended color replaces the source where the backdrop is opaque (W3C compositing).
        Vector3 c = (s * (1 - dst.W)) + (mixed * dst.W);
        return Numerics.Over(dst, new Vector4(c, src.W));
    }

    private static Vector3 HardLight(Vector3 b, Vector3 s) => new(HL(b.X, s.X), HL(b.Y, s.Y), HL(b.Z, s.Z));

    private static float HL(float b, float s) => s <= 0.5f ? b * 2 * s : 1 - ((1 - b) * (1 - ((2 * s) - 1)));
}

/// <summary>Fills an area with a color (alpha blended).</summary>
public sealed class FillProcessor : RowVectorProcessor
{
    public FillProcessor(Color color) => Color = color;

    public Color Color { get; }

    protected override void ProcessRow(Span<Vector4> row, int x, int y)
    {
        Vector4 c = Color.ToVector4();
        for (int i = 0; i < row.Length; i++)
        {
            row[i] = Numerics.Over(row[i], c);
        }
    }
}

/// <summary>Places the image on top of a solid background color.</summary>
public sealed class BackgroundColorProcessor : RowVectorProcessor
{
    public BackgroundColorProcessor(Color color) => Color = color;

    public Color Color { get; }

    protected override void ProcessRow(Span<Vector4> row, int x, int y)
    {
        Vector4 c = Color.ToVector4();
        for (int i = 0; i < row.Length; i++)
        {
            row[i] = Numerics.Over(c, row[i]);
        }
    }
}

public static class DrawingExtensions
{
    public static IImageProcessingContext DrawImage(this IImageProcessingContext ctx, Image foreground, float opacity) =>
        ctx.DrawImage(foreground, Point.Empty, opacity);

    public static IImageProcessingContext DrawImage(this IImageProcessingContext ctx, Image foreground, Point location, float opacity) =>
        ctx.ApplyProcessor(new DrawImageProcessor(foreground, location, opacity));

    public static IImageProcessingContext DrawImage(this IImageProcessingContext ctx, Image foreground, Point location, PixelColorBlendingMode mode, float opacity) =>
        ctx.ApplyProcessor(new DrawImageProcessor(foreground, location, opacity, mode));

    public static IImageProcessingContext Fill(this IImageProcessingContext ctx, Color color) =>
        ctx.ApplyProcessor(new FillProcessor(color));

    public static IImageProcessingContext Fill(this IImageProcessingContext ctx, Color color, Rectangle rectangle) =>
        ctx.ApplyProcessor(new FillProcessor(color), rectangle);

    public static IImageProcessingContext BackgroundColor(this IImageProcessingContext ctx, Color color) =>
        ctx.ApplyProcessor(new BackgroundColorProcessor(color));

    public static IImageProcessingContext BackgroundColor(this IImageProcessingContext ctx, Color color, Rectangle rectangle) =>
        ctx.ApplyProcessor(new BackgroundColorProcessor(color), rectangle);
}
