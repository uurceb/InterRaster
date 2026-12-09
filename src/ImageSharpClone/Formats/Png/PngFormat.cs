using System.Diagnostics.CodeAnalysis;
using ImageSharpClone.Metadata;

namespace ImageSharpClone.Formats.Png;

/// <summary>Portable Network Graphics.</summary>
public sealed class PngFormat : ImageFormatBase
{
    private PngFormat()
    {
    }

    public static PngFormat Instance { get; } = new();

    public override string Name => "PNG";

    public override string DefaultMimeType => "image/png";

    public override IEnumerable<string> MimeTypes => new[] { "image/png", "image/apng" };

    public override IEnumerable<string> FileExtensions => new[] { "png", "apng" };
}

public enum PngColorType : byte
{
    Grayscale = 0,
    Rgb = 2,
    Palette = 3,
    GrayscaleWithAlpha = 4,
    RgbWithAlpha = 6,
}

public enum PngBitDepth : byte
{
    Bit1 = 1,
    Bit2 = 2,
    Bit4 = 4,
    Bit8 = 8,
    Bit16 = 16,
}

public enum PngFilterMethod : byte
{
    None = 0,
    Sub = 1,
    Up = 2,
    Average = 3,
    Paeth = 4,

    /// <summary>Chooses the best filter per row (minimum sum of absolute differences).</summary>
    Adaptive = 5,
}

public enum PngInterlaceMode : byte
{
    None = 0,
    Adam7 = 1,
}

/// <summary>PNG specific image metadata.</summary>
public sealed class PngMetadata : IFormatMetadata
{
    public PngColorType? ColorType { get; set; }

    public PngBitDepth? BitDepth { get; set; }

    public PngInterlaceMode InterlaceMethod { get; set; }

    /// <summary>Gets or sets the gamma from the gAMA chunk (0 when absent).</summary>
    public float Gamma { get; set; }

    public IFormatMetadata DeepClone() => (PngMetadata)MemberwiseClone();
}

public static class PngMetadataExtensions
{
    public static PngMetadata GetPngMetadata(this ImageMetadata metadata) => metadata.GetFormatMetadata<PngMetadata>();
}

public sealed class PngImageFormatDetector : IImageFormatDetector
{
    private static ReadOnlySpan<byte> Signature => new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };

    public int HeaderSize => 8;

    public bool TryDetectFormat(ReadOnlySpan<byte> header, [NotNullWhen(true)] out IImageFormat? format)
    {
        format = header.Length >= 8 && header[..8].SequenceEqual(Signature) ? PngFormat.Instance : null;
        return format is not null;
    }
}

public sealed class PngConfigurationModule : IImageFormatConfigurationModule
{
    public void Configure(ImageFormatManager manager)
    {
        manager.SetEncoder(PngFormat.Instance, new PngEncoder());
        manager.SetDecoder(PngFormat.Instance, new PngDecoder());
        manager.AddImageFormatDetector(new PngImageFormatDetector());
    }
}
