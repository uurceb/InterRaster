using System.Numerics;

namespace ImageSharpClone.Processing;

/// <summary>
/// A 5x4 color transform matrix. Rows 1-4 multiply R, G, B, A; row 5 is a constant offset:
/// <c>out = (r, g, b, a, 1) * M</c>.
/// </summary>
public struct ColorMatrix : IEquatable<ColorMatrix>
{
    public float M11, M12, M13, M14;
    public float M21, M22, M23, M24;
    public float M31, M32, M33, M34;
    public float M41, M42, M43, M44;
    public float M51, M52, M53, M54;

    public static ColorMatrix Identity => new() { M11 = 1, M22 = 1, M33 = 1, M44 = 1 };

    public readonly bool IsIdentity => Equals(Identity);

    public readonly Vector4 Transform(Vector4 v) => new(
        (v.X * M11) + (v.Y * M21) + (v.Z * M31) + (v.W * M41) + M51,
        (v.X * M12) + (v.Y * M22) + (v.Z * M32) + (v.W * M42) + M52,
        (v.X * M13) + (v.Y * M23) + (v.Z * M33) + (v.W * M43) + M53,
        (v.X * M14) + (v.Y * M24) + (v.Z * M34) + (v.W * M44) + M54);

    /// <summary>Composes two matrices: applying the result equals applying <paramref name="a"/> then <paramref name="b"/>.</summary>
    public static ColorMatrix operator *(ColorMatrix a, ColorMatrix b)
    {
        float[,] ma = a.ToArray();
        float[,] mb = b.ToArray();
        float[,] r = new float[5, 4];
        for (int i = 0; i < 5; i++)
        {
            for (int j = 0; j < 4; j++)
            {
                float s = 0;
                for (int k = 0; k < 4; k++)
                {
                    s += ma[i, k] * mb[k, j];
                }

                if (i == 4)
                {
                    s += mb[4, j];
                }

                r[i, j] = s;
            }
        }

        return FromArray(r);
    }

    public readonly float[,] ToArray() => new float[,]
    {
        { M11, M12, M13, M14 },
        { M21, M22, M23, M24 },
        { M31, M32, M33, M34 },
        { M41, M42, M43, M44 },
        { M51, M52, M53, M54 },
    };

    public static ColorMatrix FromArray(float[,] m) => new()
    {
        M11 = m[0, 0], M12 = m[0, 1], M13 = m[0, 2], M14 = m[0, 3],
        M21 = m[1, 0], M22 = m[1, 1], M23 = m[1, 2], M24 = m[1, 3],
        M31 = m[2, 0], M32 = m[2, 1], M33 = m[2, 2], M34 = m[2, 3],
        M41 = m[3, 0], M42 = m[3, 1], M43 = m[3, 2], M44 = m[3, 3],
        M51 = m[4, 0], M52 = m[4, 1], M53 = m[4, 2], M54 = m[4, 3],
    };

    public readonly bool Equals(ColorMatrix o) => ToArray().Cast<float>().SequenceEqual(o.ToArray().Cast<float>());

    public override readonly bool Equals(object? obj) => obj is ColorMatrix m && Equals(m);

    public override readonly int GetHashCode() => HashCode.Combine(M11, M22, M33, M44, M51, M52, M53);
}

public enum GrayscaleMode
{
    /// <summary>ITU-R BT.709 (HDTV) luma weights.</summary>
    Bt709,

    /// <summary>ITU-R BT.601 (SDTV) luma weights.</summary>
    Bt601,
}

/// <summary>Factory for common filter matrices (W3C filter effects semantics).</summary>
public static class KnownFilterMatrices
{
    public static ColorMatrix CreateBrightnessFilter(float amount) => new() { M11 = amount, M22 = amount, M33 = amount, M44 = 1 };

    public static ColorMatrix CreateContrastFilter(float amount)
    {
        float offset = (-0.5f * amount) + 0.5f;
        return new ColorMatrix { M11 = amount, M22 = amount, M33 = amount, M44 = 1, M51 = offset, M52 = offset, M53 = offset };
    }

    public static ColorMatrix CreateInvertFilter(float amount)
    {
        float inv = 1 - (2 * amount);
        return new ColorMatrix { M11 = inv, M22 = inv, M33 = inv, M44 = 1, M51 = amount, M52 = amount, M53 = amount };
    }

    public static ColorMatrix CreateOpacityFilter(float amount) => new() { M11 = 1, M22 = 1, M33 = 1, M44 = amount };

    /// <summary>Adds a constant offset; 1 leaves the image unchanged, 0 is black, 2 is white.</summary>
    public static ColorMatrix CreateLightnessFilter(float amount)
    {
        float o = amount - 1;
        return new ColorMatrix { M11 = 1, M22 = 1, M33 = 1, M44 = 1, M51 = o, M52 = o, M53 = o };
    }

    public static ColorMatrix CreateSaturateFilter(float amount) => CreateSaturate(amount, 0.2126f, 0.7152f, 0.0722f);

    public static ColorMatrix CreateGrayscaleFilter(GrayscaleMode mode, float amount)
    {
        float s = 1 - Math.Clamp(amount, 0, 1);
        return mode == GrayscaleMode.Bt601 ? CreateSaturate(s, 0.299f, 0.587f, 0.114f) : CreateSaturate(s, 0.2126f, 0.7152f, 0.0722f);
    }

    public static ColorMatrix CreateSepiaFilter(float amount)
    {
        float a = 1 - Math.Clamp(amount, 0, 1);
        return new ColorMatrix
        {
            M11 = 0.393f + (0.607f * a), M21 = 0.769f - (0.769f * a), M31 = 0.189f - (0.189f * a),
            M12 = 0.349f - (0.349f * a), M22 = 0.686f + (0.314f * a), M32 = 0.168f - (0.168f * a),
            M13 = 0.272f - (0.272f * a), M23 = 0.534f - (0.534f * a), M33 = 0.131f + (0.869f * a),
            M44 = 1,
        };
    }

    public static ColorMatrix CreateHueFilter(float degrees)
    {
        float rad = degrees * MathF.PI / 180f;
        float c = MathF.Cos(rad);
        float s = MathF.Sin(rad);
        return new ColorMatrix
        {
            M11 = 0.213f + (c * 0.787f) - (s * 0.213f), M21 = 0.715f - (c * 0.715f) - (s * 0.715f), M31 = 0.072f - (c * 0.072f) + (s * 0.928f),
            M12 = 0.213f - (c * 0.213f) + (s * 0.143f), M22 = 0.715f + (c * 0.285f) + (s * 0.140f), M32 = 0.072f - (c * 0.072f) - (s * 0.283f),
            M13 = 0.213f - (c * 0.213f) - (s * 0.787f), M23 = 0.715f - (c * 0.715f) + (s * 0.715f), M33 = 0.072f + (c * 0.928f) + (s * 0.072f),
            M44 = 1,
        };
    }

    /// <summary>High contrast black and white.</summary>
    public static ColorMatrix BlackWhiteFilter => new()
    {
        M11 = 1.5f, M12 = 1.5f, M13 = 1.5f,
        M21 = 1.5f, M22 = 1.5f, M23 = 1.5f,
        M31 = 1.5f, M32 = 1.5f, M33 = 1.5f,
        M44 = 1,
        M51 = -1, M52 = -1, M53 = -1,
    };

    private static ColorMatrix CreateSaturate(float s, float wr, float wg, float wb) => new()
    {
        M11 = wr + ((1 - wr) * s), M21 = wg - (wg * s), M31 = wb - (wb * s),
        M12 = wr - (wr * s), M22 = wg + ((1 - wg) * s), M32 = wb - (wb * s),
        M13 = wr - (wr * s), M23 = wg - (wg * s), M33 = wb + ((1 - wb) * s),
        M44 = 1,
    };
}

/// <summary>Applies a <see cref="ColorMatrix"/> to every pixel.</summary>
public sealed class FilterProcessor : RowVectorProcessor
{
    public FilterProcessor(ColorMatrix matrix) => Matrix = matrix;

    public ColorMatrix Matrix { get; }

    protected override void ProcessRow(Span<Vector4> row, int x, int y)
    {
        ColorMatrix m = Matrix;
        for (int i = 0; i < row.Length; i++)
        {
            row[i] = Vector4.Clamp(m.Transform(row[i]), Vector4.Zero, Vector4.One);
        }
    }
}

/// <summary>Color filter extension methods.</summary>
public static class FilterExtensions
{
    public static IImageProcessingContext Filter(this IImageProcessingContext ctx, ColorMatrix matrix) =>
        ctx.ApplyProcessor(new FilterProcessor(matrix));

    public static IImageProcessingContext Filter(this IImageProcessingContext ctx, ColorMatrix matrix, Rectangle rectangle) =>
        ctx.ApplyProcessor(new FilterProcessor(matrix), rectangle);

    public static IImageProcessingContext Grayscale(this IImageProcessingContext ctx, GrayscaleMode mode = GrayscaleMode.Bt709, float amount = 1f) =>
        ctx.Filter(KnownFilterMatrices.CreateGrayscaleFilter(mode, amount));

    public static IImageProcessingContext Grayscale(this IImageProcessingContext ctx, Rectangle rectangle) =>
        ctx.Filter(KnownFilterMatrices.CreateGrayscaleFilter(GrayscaleMode.Bt709, 1), rectangle);

    public static IImageProcessingContext Grayscale(this IImageProcessingContext ctx, float amount) =>
        ctx.Grayscale(GrayscaleMode.Bt709, amount);

    public static IImageProcessingContext Sepia(this IImageProcessingContext ctx, float amount = 1f) =>
        ctx.Filter(KnownFilterMatrices.CreateSepiaFilter(amount));

    public static IImageProcessingContext Sepia(this IImageProcessingContext ctx, Rectangle rectangle) =>
        ctx.Filter(KnownFilterMatrices.CreateSepiaFilter(1), rectangle);

    /// <summary>Multiplies brightness: 0 = black, 1 = unchanged, &gt;1 brighter.</summary>
    public static IImageProcessingContext Brightness(this IImageProcessingContext ctx, float amount) =>
        ctx.Filter(KnownFilterMatrices.CreateBrightnessFilter(amount));

    public static IImageProcessingContext Brightness(this IImageProcessingContext ctx, float amount, Rectangle rectangle) =>
        ctx.Filter(KnownFilterMatrices.CreateBrightnessFilter(amount), rectangle);

    /// <summary>Adjusts contrast: 0 = gray, 1 = unchanged, &gt;1 more contrast.</summary>
    public static IImageProcessingContext Contrast(this IImageProcessingContext ctx, float amount) =>
        ctx.Filter(KnownFilterMatrices.CreateContrastFilter(amount));

    public static IImageProcessingContext Contrast(this IImageProcessingContext ctx, float amount, Rectangle rectangle) =>
        ctx.Filter(KnownFilterMatrices.CreateContrastFilter(amount), rectangle);

    /// <summary>Adjusts saturation: 0 = grayscale, 1 = unchanged, &gt;1 more saturated.</summary>
    public static IImageProcessingContext Saturate(this IImageProcessingContext ctx, float amount) =>
        ctx.Filter(KnownFilterMatrices.CreateSaturateFilter(amount));

    public static IImageProcessingContext Saturate(this IImageProcessingContext ctx, float amount, Rectangle rectangle) =>
        ctx.Filter(KnownFilterMatrices.CreateSaturateFilter(amount), rectangle);

    /// <summary>Rotates hues by the given angle in degrees.</summary>
    public static IImageProcessingContext Hue(this IImageProcessingContext ctx, float degrees) =>
        ctx.Filter(KnownFilterMatrices.CreateHueFilter(degrees));

    public static IImageProcessingContext Hue(this IImageProcessingContext ctx, float degrees, Rectangle rectangle) =>
        ctx.Filter(KnownFilterMatrices.CreateHueFilter(degrees), rectangle);

    public static IImageProcessingContext Invert(this IImageProcessingContext ctx) =>
        ctx.Filter(KnownFilterMatrices.CreateInvertFilter(1));

    public static IImageProcessingContext Invert(this IImageProcessingContext ctx, Rectangle rectangle) =>
        ctx.Filter(KnownFilterMatrices.CreateInvertFilter(1), rectangle);

    public static IImageProcessingContext Opacity(this IImageProcessingContext ctx, float amount) =>
        ctx.Filter(KnownFilterMatrices.CreateOpacityFilter(amount));

    public static IImageProcessingContext Lightness(this IImageProcessingContext ctx, float amount) =>
        ctx.Filter(KnownFilterMatrices.CreateLightnessFilter(amount));

    public static IImageProcessingContext BlackWhite(this IImageProcessingContext ctx) =>
        ctx.Filter(KnownFilterMatrices.BlackWhiteFilter);
}
