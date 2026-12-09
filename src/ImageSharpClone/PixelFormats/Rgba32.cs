using System.Numerics;
using System.Runtime.InteropServices;

namespace ImageSharpClone.PixelFormats;

/// <summary>Packed pixel with four 8-bit unsigned channels, stored in memory as R, G, B, A.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Rgba32 : IPixel<Rgba32>
{
    public byte R;
    public byte G;
    public byte B;
    public byte A;

    public Rgba32(byte r, byte g, byte b, byte a = 255)
    {
        R = r;
        G = g;
        B = b;
        A = a;
    }

    public Rgba32(float r, float g, float b, float a = 1f)
        : this(PixelPack.ToByte(r), PixelPack.ToByte(g), PixelPack.ToByte(b), PixelPack.ToByte(a))
    {
    }

    /// <summary>Gets or sets the packed representation (little endian: 0xAABBGGRR).</summary>
    public uint PackedValue
    {
        readonly get => (uint)(R | (G << 8) | (B << 16) | (A << 24));
        set
        {
            R = (byte)value;
            G = (byte)(value >> 8);
            B = (byte)(value >> 16);
            A = (byte)(value >> 24);
        }
    }

    public static int BitsPerPixel => 32;

    public static bool HasAlpha => true;

    public static Rgba32 FromVector4(Vector4 v) => new(PixelPack.ToByte(v.X), PixelPack.ToByte(v.Y), PixelPack.ToByte(v.Z), PixelPack.ToByte(v.W));

    public static Rgba32 FromRgba32(Rgba32 source) => source;

    public readonly Vector4 ToVector4() => new(R / 255f, G / 255f, B / 255f, A / 255f);

    public readonly Rgba32 ToRgba32() => this;

    /// <summary>Parses a hex string such as <c>#FF8800</c>, <c>F80</c> or <c>FF8800CC</c> (RRGGBBAA).</summary>
    public static Rgba32 ParseHex(string hex)
    {
        if (!TryParseHex(hex, out Rgba32 result))
        {
            throw new ArgumentException($"'{hex}' is not a valid hex color.", nameof(hex));
        }

        return result;
    }

    public static bool TryParseHex(string? hex, out Rgba32 result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        string s = hex.Trim().TrimStart('#');
        switch (s.Length)
        {
            case 3:
            case 4:
                s = string.Concat(s.Select(c => new string(c, 2)));
                break;
            case 6:
            case 8:
                break;
            default:
                return false;
        }

        if (!uint.TryParse(s.AsSpan(), System.Globalization.NumberStyles.HexNumber, null, out uint v))
        {
            return false;
        }

        result = s.Length == 6
            ? new Rgba32((byte)(v >> 16), (byte)(v >> 8), (byte)v, 255)
            : new Rgba32((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    /// <summary>Returns the color as RRGGBBAA hex.</summary>
    public readonly string ToHex() => $"{R:X2}{G:X2}{B:X2}{A:X2}";

    public readonly bool Equals(Rgba32 other) => PackedValue == other.PackedValue;

    public override readonly bool Equals(object? obj) => obj is Rgba32 o && Equals(o);

    public override readonly int GetHashCode() => (int)PackedValue;

    public static bool operator ==(Rgba32 a, Rgba32 b) => a.Equals(b);

    public static bool operator !=(Rgba32 a, Rgba32 b) => !a.Equals(b);

    public override readonly string ToString() => $"Rgba32({R}, {G}, {B}, {A})";
}
