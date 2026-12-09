using System.Diagnostics.CodeAnalysis;
using ImageSharpClone.Metadata;

namespace ImageSharpClone.Formats.Tiff;

/// <summary>Tagged Image File Format.</summary>
public sealed class TiffFormat : ImageFormatBase
{
    private TiffFormat()
    {
    }

    public static TiffFormat Instance { get; } = new();

    public override string Name => "TIFF";

    public override string DefaultMimeType => "image/tiff";

    public override IEnumerable<string> MimeTypes => new[] { "image/tiff", "image/tiff-fx" };

    public override IEnumerable<string> FileExtensions => new[] { "tif", "tiff" };
}

public enum TiffCompression : ushort
{
    None = 1,
    Lzw = 5,
    Deflate = 8,
    PackBits = 32773,
}

public enum TiffPredictor : ushort
{
    None = 1,

    /// <summary>Horizontal differencing; improves LZW/Deflate ratios for photos.</summary>
    Horizontal = 2,
}

public enum TiffPhotometricInterpretation : ushort
{
    WhiteIsZero = 0,
    BlackIsZero = 1,
    Rgb = 2,
    PaletteColor = 3,
    TransparencyMask = 4,
    Separated = 5,
    YCbCr = 6,
}

public enum TiffBitsPerPixel
{
    /// <summary>8 bit grayscale.</summary>
    Bit8 = 8,

    /// <summary>16 bit grayscale.</summary>
    Bit16 = 16,

    /// <summary>8 bit RGB.</summary>
    Bit24 = 24,

    /// <summary>8 bit RGBA.</summary>
    Bit32 = 32,

    /// <summary>16 bit RGB.</summary>
    Bit48 = 48,

    /// <summary>16 bit RGBA.</summary>
    Bit64 = 64,
}

public enum TiffByteOrder
{
    LittleEndian,
    BigEndian,
}

public sealed class TiffMetadata : IFormatMetadata
{
    public TiffByteOrder ByteOrder { get; set; } = TiffByteOrder.LittleEndian;

    public TiffCompression? Compression { get; set; }

    public TiffBitsPerPixel? BitsPerPixel { get; set; }

    public TiffPhotometricInterpretation? PhotometricInterpretation { get; set; }

    public IFormatMetadata DeepClone() => (TiffMetadata)MemberwiseClone();
}

public static class TiffMetadataExtensions
{
    public static TiffMetadata GetTiffMetadata(this ImageMetadata metadata) => metadata.GetFormatMetadata<TiffMetadata>();
}

public sealed class TiffImageFormatDetector : IImageFormatDetector
{
    public int HeaderSize => 4;

    public bool TryDetectFormat(ReadOnlySpan<byte> h, [NotNullWhen(true)] out IImageFormat? format)
    {
        bool le = h.Length >= 4 && h[0] == 'I' && h[1] == 'I' && h[2] == 42 && h[3] == 0;
        bool be = h.Length >= 4 && h[0] == 'M' && h[1] == 'M' && h[2] == 0 && h[3] == 42;
        format = le || be ? TiffFormat.Instance : null;
        return format is not null;
    }
}

public sealed class TiffConfigurationModule : IImageFormatConfigurationModule
{
    public void Configure(ImageFormatManager manager)
    {
        manager.SetEncoder(TiffFormat.Instance, new TiffEncoder());
        manager.SetDecoder(TiffFormat.Instance, new TiffDecoder());
        manager.AddImageFormatDetector(new TiffImageFormatDetector());
    }
}

/// <summary>Well known TIFF tag ids.</summary>
internal static class TiffTags
{
    public const ushort NewSubfileType = 254;
    public const ushort ImageWidth = 256;
    public const ushort ImageLength = 257;
    public const ushort BitsPerSample = 258;
    public const ushort Compression = 259;
    public const ushort Photometric = 262;
    public const ushort StripOffsets = 273;
    public const ushort Orientation = 274;
    public const ushort SamplesPerPixel = 277;
    public const ushort RowsPerStrip = 278;
    public const ushort StripByteCounts = 279;
    public const ushort XResolution = 282;
    public const ushort YResolution = 283;
    public const ushort PlanarConfiguration = 284;
    public const ushort ResolutionUnit = 296;
    public const ushort Software = 305;
    public const ushort Predictor = 317;
    public const ushort ColorMap = 320;
    public const ushort TileWidth = 322;
    public const ushort TileLength = 323;
    public const ushort TileOffsets = 324;
    public const ushort TileByteCounts = 325;
    public const ushort InkSet = 332;
    public const ushort ExtraSamples = 338;
    public const ushort SampleFormat = 339;
}
