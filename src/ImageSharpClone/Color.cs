using System.Collections.Concurrent;
using System.Numerics;
using System.Reflection;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone;

/// <summary>
/// A pixel-format agnostic color. Stored internally with floating point precision and converted
/// to any <see cref="IPixel{TSelf}"/> on demand via <see cref="ToPixel{TPixel}"/>.
/// </summary>
public readonly partial struct Color : IEquatable<Color>
{
    private readonly Vector4 data;

    private Color(Vector4 v) => data = Vector4.Clamp(v, Vector4.Zero, Vector4.One);

    public Color(Rgba32 pixel) => data = pixel.ToVector4();

    public static Color FromRgb(byte r, byte g, byte b) => new(new Rgba32(r, g, b, 255));

    public static Color FromRgba(byte r, byte g, byte b, byte a) => new(new Rgba32(r, g, b, a));

    public static Color FromVector4(Vector4 v) => new(v);

    public static Color FromPixel<TPixel>(TPixel pixel)
        where TPixel : unmanaged, IPixel<TPixel> => new(pixel.ToVector4());

    public static implicit operator Color(Rgba32 pixel) => new(pixel);

    public TPixel ToPixel<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel> => TPixel.FromVector4(data);

    public Vector4 ToVector4() => data;

    public Rgba32 ToRgba32() => Rgba32.FromVector4(data);

    /// <summary>Returns a copy of this color with the given alpha in [0, 1].</summary>
    public Color WithAlpha(float alpha) => new(data with { W = alpha });

    /// <summary>Returns the color as an RRGGBBAA hex string.</summary>
    public string ToHex() => ToRgba32().ToHex();

    /// <summary>Parses a hex string (<c>#RGB</c>, <c>#RGBA</c>, <c>#RRGGBB</c>, <c>#RRGGBBAA</c>).</summary>
    public static Color ParseHex(string hex) => new(Rgba32.ParseHex(hex));

    public static bool TryParseHex(string? hex, out Color color)
    {
        bool ok = Rgba32.TryParseHex(hex, out Rgba32 rgba);
        color = ok ? new Color(rgba) : default;
        return ok;
    }

    /// <summary>Parses a named color (e.g. <c>"CornflowerBlue"</c>) or a hex string.</summary>
    public static Color Parse(string input)
    {
        if (!TryParse(input, out Color c))
        {
            throw new ArgumentException($"Unknown color '{input}'.", nameof(input));
        }

        return c;
    }

    public static bool TryParse(string? input, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        if (NamedColors.Value.TryGetValue(input.Trim(), out color))
        {
            return true;
        }

        return TryParseHex(input, out color);
    }

    private static readonly Lazy<IReadOnlyDictionary<string, Color>> NamedColors = new(() =>
    {
        var dict = new ConcurrentDictionary<string, Color>(StringComparer.OrdinalIgnoreCase);
        foreach (FieldInfo f in typeof(Color).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (f.FieldType == typeof(Color))
            {
                dict[f.Name] = (Color)f.GetValue(null)!;
            }
        }

        return dict;
    });

    public bool Equals(Color other) => data == other.data;

    public override bool Equals(object? obj) => obj is Color c && Equals(c);

    public override int GetHashCode() => data.GetHashCode();

    public static bool operator ==(Color a, Color b) => a.Equals(b);

    public static bool operator !=(Color a, Color b) => !a.Equals(b);

    public override string ToString() => $"Color(#{ToHex()})";
}

/// <summary>Named web colors.</summary>
public readonly partial struct Color
{
    public static readonly Color Transparent = FromRgba(0, 0, 0, 0);
    public static readonly Color Black = FromRgb(0, 0, 0);
    public static readonly Color White = FromRgb(255, 255, 255);
    public static readonly Color Red = FromRgb(255, 0, 0);
    public static readonly Color Green = FromRgb(0, 128, 0);
    public static readonly Color Lime = FromRgb(0, 255, 0);
    public static readonly Color Blue = FromRgb(0, 0, 255);
    public static readonly Color Yellow = FromRgb(255, 255, 0);
    public static readonly Color Cyan = FromRgb(0, 255, 255);
    public static readonly Color Aqua = FromRgb(0, 255, 255);
    public static readonly Color Magenta = FromRgb(255, 0, 255);
    public static readonly Color Fuchsia = FromRgb(255, 0, 255);
    public static readonly Color Gray = FromRgb(128, 128, 128);
    public static readonly Color Grey = FromRgb(128, 128, 128);
    public static readonly Color DarkGray = FromRgb(169, 169, 169);
    public static readonly Color LightGray = FromRgb(211, 211, 211);
    public static readonly Color Silver = FromRgb(192, 192, 192);
    public static readonly Color Maroon = FromRgb(128, 0, 0);
    public static readonly Color Olive = FromRgb(128, 128, 0);
    public static readonly Color Navy = FromRgb(0, 0, 128);
    public static readonly Color Purple = FromRgb(128, 0, 128);
    public static readonly Color Teal = FromRgb(0, 128, 128);
    public static readonly Color Orange = FromRgb(255, 165, 0);
    public static readonly Color OrangeRed = FromRgb(255, 69, 0);
    public static readonly Color Gold = FromRgb(255, 215, 0);
    public static readonly Color Pink = FromRgb(255, 192, 203);
    public static readonly Color HotPink = FromRgb(255, 105, 180);
    public static readonly Color Brown = FromRgb(165, 42, 42);
    public static readonly Color Chocolate = FromRgb(210, 105, 30);
    public static readonly Color Coral = FromRgb(255, 127, 80);
    public static readonly Color Crimson = FromRgb(220, 20, 60);
    public static readonly Color CornflowerBlue = FromRgb(100, 149, 237);
    public static readonly Color DeepSkyBlue = FromRgb(0, 191, 255);
    public static readonly Color SkyBlue = FromRgb(135, 206, 235);
    public static readonly Color SteelBlue = FromRgb(70, 130, 180);
    public static readonly Color RoyalBlue = FromRgb(65, 105, 225);
    public static readonly Color ForestGreen = FromRgb(34, 139, 34);
    public static readonly Color SeaGreen = FromRgb(46, 139, 87);
    public static readonly Color LimeGreen = FromRgb(50, 205, 50);
    public static readonly Color Indigo = FromRgb(75, 0, 130);
    public static readonly Color Violet = FromRgb(238, 130, 238);
    public static readonly Color Turquoise = FromRgb(64, 224, 208);
    public static readonly Color Salmon = FromRgb(250, 128, 114);
    public static readonly Color Tomato = FromRgb(255, 99, 71);
    public static readonly Color Khaki = FromRgb(240, 230, 140);
    public static readonly Color Beige = FromRgb(245, 245, 220);
    public static readonly Color Ivory = FromRgb(255, 255, 240);
    public static readonly Color Lavender = FromRgb(230, 230, 250);
    public static readonly Color WhiteSmoke = FromRgb(245, 245, 245);
}
