using ImageSharpClone.Formats;

namespace ImageSharpClone.Metadata;

/// <summary>Units for <see cref="ImageMetadata.HorizontalResolution"/>.</summary>
public enum PixelResolutionUnit : byte
{
    /// <summary>No unit; values describe the pixel aspect ratio only.</summary>
    AspectRatio = 0,
    PixelsPerInch = 1,
    PixelsPerCentimeter = 2,
    PixelsPerMeter = 3,
}

/// <summary>EXIF orientation values (tag 0x0112).</summary>
public enum ExifOrientationMode : ushort
{
    Unknown = 0,
    TopLeft = 1,
    TopRight = 2,
    BottomRight = 3,
    BottomLeft = 4,
    LeftTop = 5,
    RightTop = 6,
    RightBottom = 7,
    LeftBottom = 8,
}

/// <summary>Format specific metadata objects implement this so images can be deep cloned.</summary>
public interface IFormatMetadata
{
    IFormatMetadata DeepClone();
}

/// <summary>Image level metadata.</summary>
public sealed class ImageMetadata
{
    public const double DefaultResolution = 96;

    private readonly Dictionary<Type, IFormatMetadata> formatMetadata = new();

    public ImageMetadata()
    {
    }

    private ImageMetadata(ImageMetadata other)
    {
        HorizontalResolution = other.HorizontalResolution;
        VerticalResolution = other.VerticalResolution;
        ResolutionUnits = other.ResolutionUnits;
        Orientation = other.Orientation;
        DecodedImageFormat = other.DecodedImageFormat;
        foreach (KeyValuePair<Type, IFormatMetadata> kv in other.formatMetadata)
        {
            formatMetadata[kv.Key] = kv.Value.DeepClone();
        }

        foreach (KeyValuePair<string, string> kv in other.Text)
        {
            Text[kv.Key] = kv.Value;
        }
    }

    /// <summary>Gets or sets the horizontal resolution (see <see cref="ResolutionUnits"/>).</summary>
    public double HorizontalResolution { get; set; } = DefaultResolution;

    public double VerticalResolution { get; set; } = DefaultResolution;

    public PixelResolutionUnit ResolutionUnits { get; set; } = PixelResolutionUnit.PixelsPerInch;

    /// <summary>Gets or sets the EXIF orientation read by decoders. Consumed by <c>AutoOrient()</c>.</summary>
    public ExifOrientationMode Orientation { get; set; } = ExifOrientationMode.Unknown;

    /// <summary>Gets or sets the format the image was decoded from, if any.</summary>
    public IImageFormat? DecodedImageFormat { get; set; }

    /// <summary>Gets free-form textual key/value metadata (e.g. PNG tEXt chunks).</summary>
    public Dictionary<string, string> Text { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets (creating on demand) the format specific metadata of type <typeparamref name="T"/>.</summary>
    public T GetFormatMetadata<T>()
        where T : class, IFormatMetadata, new()
    {
        if (!formatMetadata.TryGetValue(typeof(T), out IFormatMetadata? value))
        {
            value = new T();
            formatMetadata[typeof(T)] = value;
        }

        return (T)value;
    }

    public ImageMetadata DeepClone() => new(this);

    /// <summary>Converts the resolution to pixels per inch, regardless of units.</summary>
    public (double X, double Y) GetResolutionInPpi() => ResolutionUnits switch
    {
        PixelResolutionUnit.PixelsPerCentimeter => (HorizontalResolution * 2.54, VerticalResolution * 2.54),
        PixelResolutionUnit.PixelsPerMeter => (HorizontalResolution * 0.0254, VerticalResolution * 0.0254),
        PixelResolutionUnit.PixelsPerInch => (HorizontalResolution, VerticalResolution),
        _ => (DefaultResolution, DefaultResolution),
    };
}

/// <summary>Frame level metadata (e.g. animation timing).</summary>
public sealed class ImageFrameMetadata
{
    private readonly Dictionary<Type, IFormatMetadata> formatMetadata = new();

    public ImageFrameMetadata()
    {
    }

    private ImageFrameMetadata(ImageFrameMetadata other)
    {
        foreach (KeyValuePair<Type, IFormatMetadata> kv in other.formatMetadata)
        {
            formatMetadata[kv.Key] = kv.Value.DeepClone();
        }
    }

    public T GetFormatMetadata<T>()
        where T : class, IFormatMetadata, new()
    {
        if (!formatMetadata.TryGetValue(typeof(T), out IFormatMetadata? value))
        {
            value = new T();
            formatMetadata[typeof(T)] = value;
        }

        return (T)value;
    }

    public ImageFrameMetadata DeepClone() => new(this);
}
