using System.Numerics;
using System.Runtime.InteropServices;

namespace ImageSharpClone.PixelFormats;

/// <summary>Four 8-bit channels stored as B, G, R, A (Windows / BMP native layout).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Bgra32 : IPixel<Bgra32>
{
    public byte B;
    public byte G;
    public byte R;
    public byte A;

    public Bgra32(byte r, byte g, byte b, byte a = 255)
    {
        R = r;
        G = g;
        B = b;
        A = a;
    }

    public static int BitsPerPixel => 32;

    public static bool HasAlpha => true;

    public static Bgra32 FromVector4(Vector4 v) => new(PixelPack.ToByte(v.X), PixelPack.ToByte(v.Y), PixelPack.ToByte(v.Z), PixelPack.ToByte(v.W));

    public static Bgra32 FromRgba32(Rgba32 s) => new(s.R, s.G, s.B, s.A);

    public readonly Vector4 ToVector4() => new(R / 255f, G / 255f, B / 255f, A / 255f);

    public readonly Rgba32 ToRgba32() => new(R, G, B, A);

    public readonly bool Equals(Bgra32 o) => R == o.R && G == o.G && B == o.B && A == o.A;

    public override readonly bool Equals(object? obj) => obj is Bgra32 o && Equals(o);

    public override readonly int GetHashCode() => HashCode.Combine(R, G, B, A);

    public override readonly string ToString() => $"Bgra32({R}, {G}, {B}, {A})";
}

/// <summary>Four 8-bit channels stored as A, R, G, B.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Argb32 : IPixel<Argb32>
{
    public byte A;
    public byte R;
    public byte G;
    public byte B;

    public Argb32(byte r, byte g, byte b, byte a = 255)
    {
        R = r;
        G = g;
        B = b;
        A = a;
    }

    public static int BitsPerPixel => 32;

    public static bool HasAlpha => true;

    public static Argb32 FromVector4(Vector4 v) => new(PixelPack.ToByte(v.X), PixelPack.ToByte(v.Y), PixelPack.ToByte(v.Z), PixelPack.ToByte(v.W));

    public static Argb32 FromRgba32(Rgba32 s) => new(s.R, s.G, s.B, s.A);

    public readonly Vector4 ToVector4() => new(R / 255f, G / 255f, B / 255f, A / 255f);

    public readonly Rgba32 ToRgba32() => new(R, G, B, A);

    public readonly bool Equals(Argb32 o) => R == o.R && G == o.G && B == o.B && A == o.A;

    public override readonly bool Equals(object? obj) => obj is Argb32 o && Equals(o);

    public override readonly int GetHashCode() => HashCode.Combine(R, G, B, A);

    public override readonly string ToString() => $"Argb32({R}, {G}, {B}, {A})";
}

/// <summary>Three 8-bit channels stored as R, G, B. Always opaque.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Rgb24 : IPixel<Rgb24>
{
    public byte R;
    public byte G;
    public byte B;

    public Rgb24(byte r, byte g, byte b)
    {
        R = r;
        G = g;
        B = b;
    }

    public static int BitsPerPixel => 24;

    public static bool HasAlpha => false;

    public static Rgb24 FromVector4(Vector4 v) => new(PixelPack.ToByte(v.X), PixelPack.ToByte(v.Y), PixelPack.ToByte(v.Z));

    public static Rgb24 FromRgba32(Rgba32 s) => new(s.R, s.G, s.B);

    public readonly Vector4 ToVector4() => new(R / 255f, G / 255f, B / 255f, 1f);

    public readonly Rgba32 ToRgba32() => new(R, G, B, 255);

    public readonly bool Equals(Rgb24 o) => R == o.R && G == o.G && B == o.B;

    public override readonly bool Equals(object? obj) => obj is Rgb24 o && Equals(o);

    public override readonly int GetHashCode() => HashCode.Combine(R, G, B);

    public override readonly string ToString() => $"Rgb24({R}, {G}, {B})";
}

/// <summary>Three 8-bit channels stored as B, G, R. Always opaque.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Bgr24 : IPixel<Bgr24>
{
    public byte B;
    public byte G;
    public byte R;

    public Bgr24(byte r, byte g, byte b)
    {
        R = r;
        G = g;
        B = b;
    }

    public static int BitsPerPixel => 24;

    public static bool HasAlpha => false;

    public static Bgr24 FromVector4(Vector4 v) => new(PixelPack.ToByte(v.X), PixelPack.ToByte(v.Y), PixelPack.ToByte(v.Z));

    public static Bgr24 FromRgba32(Rgba32 s) => new(s.R, s.G, s.B);

    public readonly Vector4 ToVector4() => new(R / 255f, G / 255f, B / 255f, 1f);

    public readonly Rgba32 ToRgba32() => new(R, G, B, 255);

    public readonly bool Equals(Bgr24 o) => R == o.R && G == o.G && B == o.B;

    public override readonly bool Equals(object? obj) => obj is Bgr24 o && Equals(o);

    public override readonly int GetHashCode() => HashCode.Combine(R, G, B);

    public override readonly string ToString() => $"Bgr24({R}, {G}, {B})";
}

/// <summary>Single 8-bit luminance channel (BT.709).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct L8 : IPixel<L8>
{
    public byte PackedValue;

    public L8(byte luminance) => PackedValue = luminance;

    public static int BitsPerPixel => 8;

    public static bool HasAlpha => false;

    public static L8 FromVector4(Vector4 v) => new(PixelPack.ToByte(PixelPack.Luminance(v.X, v.Y, v.Z)));

    public static L8 FromRgba32(Rgba32 s) => new(PixelPack.Luminance8(s.R, s.G, s.B));

    public readonly Vector4 ToVector4()
    {
        float l = PackedValue / 255f;
        return new Vector4(l, l, l, 1f);
    }

    public readonly Rgba32 ToRgba32() => new(PackedValue, PackedValue, PackedValue, 255);

    public readonly bool Equals(L8 o) => PackedValue == o.PackedValue;

    public override readonly bool Equals(object? obj) => obj is L8 o && Equals(o);

    public override readonly int GetHashCode() => PackedValue;

    public override readonly string ToString() => $"L8({PackedValue})";
}

/// <summary>Single 16-bit luminance channel.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct L16 : IPixel<L16>
{
    public ushort PackedValue;

    public L16(ushort luminance) => PackedValue = luminance;

    public static int BitsPerPixel => 16;

    public static bool HasAlpha => false;

    public static L16 FromVector4(Vector4 v) => new(PixelPack.ToUShort(PixelPack.Luminance(v.X, v.Y, v.Z)));

    public static L16 FromRgba32(Rgba32 s) => new(PixelPack.UpscaleByte(PixelPack.Luminance8(s.R, s.G, s.B)));

    public readonly Vector4 ToVector4()
    {
        float l = PackedValue / 65535f;
        return new Vector4(l, l, l, 1f);
    }

    public readonly Rgba32 ToRgba32()
    {
        byte l = PixelPack.DownscaleUShort(PackedValue);
        return new Rgba32(l, l, l, 255);
    }

    public readonly bool Equals(L16 o) => PackedValue == o.PackedValue;

    public override readonly bool Equals(object? obj) => obj is L16 o && Equals(o);

    public override readonly int GetHashCode() => PackedValue;

    public override readonly string ToString() => $"L16({PackedValue})";
}

/// <summary>8-bit luminance plus 8-bit alpha.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct La16 : IPixel<La16>
{
    public byte L;
    public byte A;

    public La16(byte l, byte a)
    {
        L = l;
        A = a;
    }

    public static int BitsPerPixel => 16;

    public static bool HasAlpha => true;

    public static La16 FromVector4(Vector4 v) => new(PixelPack.ToByte(PixelPack.Luminance(v.X, v.Y, v.Z)), PixelPack.ToByte(v.W));

    public static La16 FromRgba32(Rgba32 s) => new(PixelPack.Luminance8(s.R, s.G, s.B), s.A);

    public readonly Vector4 ToVector4()
    {
        float l = L / 255f;
        return new Vector4(l, l, l, A / 255f);
    }

    public readonly Rgba32 ToRgba32() => new(L, L, L, A);

    public readonly bool Equals(La16 o) => L == o.L && A == o.A;

    public override readonly bool Equals(object? obj) => obj is La16 o && Equals(o);

    public override readonly int GetHashCode() => HashCode.Combine(L, A);

    public override readonly string ToString() => $"La16({L}, {A})";
}

/// <summary>Four 16-bit channels stored as R, G, B, A.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Rgba64 : IPixel<Rgba64>
{
    public ushort R;
    public ushort G;
    public ushort B;
    public ushort A;

    public Rgba64(ushort r, ushort g, ushort b, ushort a = ushort.MaxValue)
    {
        R = r;
        G = g;
        B = b;
        A = a;
    }

    public static int BitsPerPixel => 64;

    public static bool HasAlpha => true;

    public static Rgba64 FromVector4(Vector4 v) => new(PixelPack.ToUShort(v.X), PixelPack.ToUShort(v.Y), PixelPack.ToUShort(v.Z), PixelPack.ToUShort(v.W));

    public static Rgba64 FromRgba32(Rgba32 s) => new(PixelPack.UpscaleByte(s.R), PixelPack.UpscaleByte(s.G), PixelPack.UpscaleByte(s.B), PixelPack.UpscaleByte(s.A));

    public readonly Vector4 ToVector4() => new(R / 65535f, G / 65535f, B / 65535f, A / 65535f);

    public readonly Rgba32 ToRgba32() => new(PixelPack.DownscaleUShort(R), PixelPack.DownscaleUShort(G), PixelPack.DownscaleUShort(B), PixelPack.DownscaleUShort(A));

    public readonly bool Equals(Rgba64 o) => R == o.R && G == o.G && B == o.B && A == o.A;

    public override readonly bool Equals(object? obj) => obj is Rgba64 o && Equals(o);

    public override readonly int GetHashCode() => HashCode.Combine(R, G, B, A);

    public override readonly string ToString() => $"Rgba64({R}, {G}, {B}, {A})";
}

/// <summary>Three 16-bit channels stored as R, G, B.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Rgb48 : IPixel<Rgb48>
{
    public ushort R;
    public ushort G;
    public ushort B;

    public Rgb48(ushort r, ushort g, ushort b)
    {
        R = r;
        G = g;
        B = b;
    }

    public static int BitsPerPixel => 48;

    public static bool HasAlpha => false;

    public static Rgb48 FromVector4(Vector4 v) => new(PixelPack.ToUShort(v.X), PixelPack.ToUShort(v.Y), PixelPack.ToUShort(v.Z));

    public static Rgb48 FromRgba32(Rgba32 s) => new(PixelPack.UpscaleByte(s.R), PixelPack.UpscaleByte(s.G), PixelPack.UpscaleByte(s.B));

    public readonly Vector4 ToVector4() => new(R / 65535f, G / 65535f, B / 65535f, 1f);

    public readonly Rgba32 ToRgba32() => new(PixelPack.DownscaleUShort(R), PixelPack.DownscaleUShort(G), PixelPack.DownscaleUShort(B), 255);

    public readonly bool Equals(Rgb48 o) => R == o.R && G == o.G && B == o.B;

    public override readonly bool Equals(object? obj) => obj is Rgb48 o && Equals(o);

    public override readonly int GetHashCode() => HashCode.Combine(R, G, B);

    public override readonly string ToString() => $"Rgb48({R}, {G}, {B})";
}

/// <summary>Four 32-bit floating point channels in [0, 1]. Lossless intermediate format.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct RgbaVector : IPixel<RgbaVector>
{
    public float R;
    public float G;
    public float B;
    public float A;

    public RgbaVector(float r, float g, float b, float a = 1f)
    {
        R = r;
        G = g;
        B = b;
        A = a;
    }

    public static int BitsPerPixel => 128;

    public static bool HasAlpha => true;

    public static RgbaVector FromVector4(Vector4 v)
    {
        v = Vector4.Clamp(v, Vector4.Zero, Vector4.One);
        return new RgbaVector(v.X, v.Y, v.Z, v.W);
    }

    public static RgbaVector FromRgba32(Rgba32 s) => new(s.R / 255f, s.G / 255f, s.B / 255f, s.A / 255f);

    public readonly Vector4 ToVector4() => new(R, G, B, A);

    public readonly Rgba32 ToRgba32() => new(PixelPack.ToByte(R), PixelPack.ToByte(G), PixelPack.ToByte(B), PixelPack.ToByte(A));

    public readonly bool Equals(RgbaVector o) => R == o.R && G == o.G && B == o.B && A == o.A;

    public override readonly bool Equals(object? obj) => obj is RgbaVector o && Equals(o);

    public override readonly int GetHashCode() => HashCode.Combine(R, G, B, A);

    public override readonly string ToString() => $"RgbaVector({R}, {G}, {B}, {A})";
}

/// <summary>Bulk conversion helpers between pixel formats.</summary>
public static class PixelOperations
{
    public static void ToVector4<TPixel>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        for (int i = 0; i < source.Length; i++)
        {
            destination[i] = source[i].ToVector4();
        }
    }

    public static void FromVector4<TPixel>(ReadOnlySpan<Vector4> source, Span<TPixel> destination)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        for (int i = 0; i < source.Length; i++)
        {
            destination[i] = TPixel.FromVector4(source[i]);
        }
    }

    public static void ToRgba32<TPixel>(ReadOnlySpan<TPixel> source, Span<Rgba32> destination)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (typeof(TPixel) == typeof(Rgba32))
        {
            MemoryMarshal.Cast<TPixel, Rgba32>(source).CopyTo(destination);
            return;
        }

        for (int i = 0; i < source.Length; i++)
        {
            destination[i] = source[i].ToRgba32();
        }
    }

    public static void FromRgba32<TPixel>(ReadOnlySpan<Rgba32> source, Span<TPixel> destination)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (typeof(TPixel) == typeof(Rgba32))
        {
            source.CopyTo(MemoryMarshal.Cast<TPixel, Rgba32>(destination));
            return;
        }

        for (int i = 0; i < source.Length; i++)
        {
            destination[i] = TPixel.FromRgba32(source[i]);
        }
    }

    /// <summary>Converts between two arbitrary pixel formats, choosing the cheapest lossless path.</summary>
    public static void Convert<TFrom, TTo>(ReadOnlySpan<TFrom> source, Span<TTo> destination)
        where TFrom : unmanaged, IPixel<TFrom>
        where TTo : unmanaged, IPixel<TTo>
    {
        if (typeof(TFrom) == typeof(TTo))
        {
            MemoryMarshal.Cast<TFrom, TTo>(source).CopyTo(destination);
            return;
        }

        bool precise = TFrom.BitsPerPixel > 32 || TTo.BitsPerPixel > 32;
        for (int i = 0; i < source.Length; i++)
        {
            destination[i] = precise ? TTo.FromVector4(source[i].ToVector4()) : TTo.FromRgba32(source[i].ToRgba32());
        }
    }
}
