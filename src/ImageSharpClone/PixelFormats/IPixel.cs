using System.Numerics;
using System.Runtime.CompilerServices;

namespace ImageSharpClone.PixelFormats;

/// <summary>Non-generic pixel contract: every pixel can describe itself in a common representation.</summary>
public interface IPixel
{
    /// <summary>Expands the pixel to a <see cref="Vector4"/> (X=R, Y=G, Z=B, W=A) with components in [0, 1].</summary>
    Vector4 ToVector4();

    /// <summary>Converts the pixel to an 8-bit-per-channel <see cref="Rgba32"/>.</summary>
    Rgba32 ToRgba32();
}

/// <summary>
/// The generic pixel contract. Uses C# static abstract members so generic algorithms can create
/// pixels without boxing: <c>TPixel.FromVector4(v)</c>.
/// </summary>
public interface IPixel<TSelf> : IPixel, IEquatable<TSelf>
    where TSelf : unmanaged, IPixel<TSelf>
{
    /// <summary>Gets the number of bits used to store one pixel.</summary>
    static abstract int BitsPerPixel { get; }

    /// <summary>Gets a value indicating whether the format stores an alpha channel.</summary>
    static abstract bool HasAlpha { get; }

    /// <summary>Creates a pixel from a <see cref="Vector4"/> with components in [0, 1]. Values are clamped.</summary>
    static abstract TSelf FromVector4(Vector4 vector);

    /// <summary>Creates a pixel from an 8-bit-per-channel <see cref="Rgba32"/>.</summary>
    static abstract TSelf FromRgba32(Rgba32 source);
}

/// <summary>Shared helpers for packing and unpacking channel values.</summary>
internal static class PixelPack
{
    private const float MaxByte = 255f;
    private const float MaxUShort = 65535f;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte ToByte(float v)
    {
        if (!(v > 0f))
        {
            return 0; // also handles NaN
        }

        if (v >= 1f)
        {
            return 255;
        }

        return (byte)((v * MaxByte) + 0.5f);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort ToUShort(float v)
    {
        if (!(v > 0f))
        {
            return 0;
        }

        if (v >= 1f)
        {
            return 65535;
        }

        return (ushort)((v * MaxUShort) + 0.5f);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float FromByte(byte b) => b / MaxByte;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float FromUShort(ushort b) => b / MaxUShort;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort UpscaleByte(byte b) => (ushort)(b * 257);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte DownscaleUShort(ushort u) => (byte)((u * 255L + 32895) >> 16);

    /// <summary>ITU-R BT.709 luminance of an RGB triplet in [0, 1].</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Luminance(float r, float g, float b) => (0.2126f * r) + (0.7152f * g) + (0.0722f * b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte Luminance8(byte r, byte g, byte b) => (byte)(((r * 13933) + (g * 46871) + (b * 4732) + 32768) >> 16);
}
