namespace ImageSharpClone.Processing;

/// <summary>An interpolation kernel used for resampling.</summary>
public interface IResampler
{
    /// <summary>Gets the kernel radius in source pixels (at scale 1).</summary>
    float Radius { get; }

    float GetValue(float x);
}

/// <summary>Built-in resampling kernels.</summary>
public static class KnownResamplers
{
    public static IResampler NearestNeighbor { get; } = new NearestNeighborResampler();

    public static IResampler Box { get; } = new BoxResampler();

    /// <summary>Linear interpolation (a.k.a. bilinear / triangle).</summary>
    public static IResampler Triangle { get; } = new TriangleResampler();

    /// <summary>Catmull-Rom cubic (B=0, C=0.5). The default.</summary>
    public static IResampler Bicubic { get; } = new CubicResampler(0, 0.5f);

    public static IResampler CatmullRom { get; } = new CubicResampler(0, 0.5f);

    public static IResampler MitchellNetravali { get; } = new CubicResampler(1 / 3f, 1 / 3f);

    public static IResampler Hermite { get; } = new CubicResampler(0, 0);

    public static IResampler Spline { get; } = new CubicResampler(1, 0);

    public static IResampler Robidoux { get; } = new CubicResampler(0.37821576f, 0.31089213f);

    public static IResampler Lanczos2 { get; } = new LanczosResampler(2);

    public static IResampler Lanczos3 { get; } = new LanczosResampler(3);

    public static IResampler Lanczos5 { get; } = new LanczosResampler(5);

    public static IResampler Lanczos8 { get; } = new LanczosResampler(8);

    public static IResampler Welch { get; } = new WelchResampler();

    private static float Sinc(float x)
    {
        if (MathF.Abs(x) < 1e-6f)
        {
            return 1;
        }

        x *= MathF.PI;
        return MathF.Sin(x) / x;
    }

    private sealed class NearestNeighborResampler : IResampler
    {
        public float Radius => 1;

        public float GetValue(float x) => x;
    }

    private sealed class BoxResampler : IResampler
    {
        public float Radius => 0.5f;

        public float GetValue(float x) => x > -0.5f && x <= 0.5f ? 1 : 0;
    }

    private sealed class TriangleResampler : IResampler
    {
        public float Radius => 1;

        public float GetValue(float x)
        {
            x = MathF.Abs(x);
            return x < 1 ? 1 - x : 0;
        }
    }

    private sealed class CubicResampler(float b, float c) : IResampler
    {
        public float Radius => 2;

        public float GetValue(float x)
        {
            x = MathF.Abs(x);
            float x2 = x * x;
            float x3 = x2 * x;
            if (x < 1)
            {
                return (((12 - (9 * b) - (6 * c)) * x3) + ((-18 + (12 * b) + (6 * c)) * x2) + (6 - (2 * b))) / 6;
            }

            if (x < 2)
            {
                return (((-b - (6 * c)) * x3) + (((6 * b) + (30 * c)) * x2) + (((-12 * b) - (48 * c)) * x) + ((8 * b) + (24 * c))) / 6;
            }

            return 0;
        }
    }

    private sealed class LanczosResampler(float radius) : IResampler
    {
        public float Radius => radius;

        public float GetValue(float x)
        {
            x = MathF.Abs(x);
            return x < radius ? Sinc(x) * Sinc(x / radius) : 0;
        }
    }

    private sealed class WelchResampler : IResampler
    {
        public float Radius => 3;

        public float GetValue(float x)
        {
            x = MathF.Abs(x);
            return x < 3 ? Sinc(x) * (1 - (x * x / 9)) : 0;
        }
    }

    internal static bool IsNearest(IResampler r) => r is NearestNeighborResampler;
}
