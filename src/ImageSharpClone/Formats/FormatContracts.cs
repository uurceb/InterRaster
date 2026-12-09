using System.Diagnostics.CodeAnalysis;
using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;

namespace ImageSharpClone.Formats;

/// <summary>Describes an image file format.</summary>
public interface IImageFormat
{
    string Name { get; }

    string DefaultMimeType { get; }

    IEnumerable<string> MimeTypes { get; }

    IEnumerable<string> FileExtensions { get; }
}

/// <summary>Recognises a format from the first bytes of a stream ("magic numbers").</summary>
public interface IImageFormatDetector
{
    /// <summary>Gets the number of header bytes needed to recognise the format.</summary>
    int HeaderSize { get; }

    bool TryDetectFormat(ReadOnlySpan<byte> header, [NotNullWhen(true)] out IImageFormat? format);
}

/// <summary>Decodes a stream into an image.</summary>
public interface IImageDecoder
{
    Image<TPixel> Decode<TPixel>(DecoderOptions options, Stream stream)
        where TPixel : unmanaged, IPixel<TPixel>;

    /// <summary>Reads only the header information (size, bit depth, metadata) without decoding pixels.</summary>
    ImageInfo Identify(DecoderOptions options, Stream stream);
}

/// <summary>Encodes an image into a stream.</summary>
public interface IImageEncoder
{
    void Encode<TPixel>(Image<TPixel> image, Stream stream)
        where TPixel : unmanaged, IPixel<TPixel>;
}

/// <summary>Options shared by all decoders.</summary>
public sealed class DecoderOptions
{
    public static DecoderOptions Default { get; } = new();

    public Configuration Configuration { get; init; } = Configuration.Default;

    /// <summary>Gets the maximum number of frames to decode (animated formats). Default: all.</summary>
    public int MaxFrames { get; init; } = int.MaxValue;

    /// <summary>Gets an optional target size; the decoded image is resized to fit within it (aspect preserved).</summary>
    public Size? TargetSize { get; init; }

    /// <summary>Gets a value indicating whether to ignore metadata.</summary>
    public bool SkipMetadata { get; init; }
}

/// <summary>Header information of an encoded image.</summary>
public sealed record ImageInfo(int Width, int Height, int BitsPerPixel, int FrameCount, ImageMetadata Metadata)
{
    public Size Size => new(Width, Height);

    public IImageFormat? Format => Metadata.DecodedImageFormat;
}

/// <summary>Base class for simple format descriptors.</summary>
public abstract class ImageFormatBase : IImageFormat
{
    public abstract string Name { get; }

    public abstract string DefaultMimeType { get; }

    public abstract IEnumerable<string> MimeTypes { get; }

    public abstract IEnumerable<string> FileExtensions { get; }

    public override string ToString() => Name;
}

/// <summary>Plugs a format into a <see cref="Configuration"/>.</summary>
public interface IImageFormatConfigurationModule
{
    void Configure(ImageFormatManager manager);
}

/// <summary>Registry of formats, their detectors, encoders and decoders.</summary>
public sealed class ImageFormatManager
{
    private readonly List<IImageFormat> formats = new();
    private readonly List<IImageFormatDetector> detectors = new();
    private readonly Dictionary<IImageFormat, IImageEncoder> encoders = new();
    private readonly Dictionary<IImageFormat, IImageDecoder> decoders = new();

    public IEnumerable<IImageFormat> ImageFormats => formats;

    public IEnumerable<IImageFormatDetector> FormatDetectors => detectors;

    public int MaxHeaderSize { get; private set; }

    public void AddImageFormat(IImageFormat format)
    {
        if (!formats.Contains(format))
        {
            formats.Add(format);
        }
    }

    public void AddImageFormatDetector(IImageFormatDetector detector)
    {
        detectors.Add(detector);
        MaxHeaderSize = Math.Max(MaxHeaderSize, detector.HeaderSize);
    }

    public void SetEncoder(IImageFormat format, IImageEncoder encoder)
    {
        AddImageFormat(format);
        encoders[format] = encoder;
    }

    public void SetDecoder(IImageFormat format, IImageDecoder decoder)
    {
        AddImageFormat(format);
        decoders[format] = decoder;
    }

    public IImageEncoder GetEncoder(IImageFormat format) =>
        encoders.TryGetValue(format, out IImageEncoder? e) ? e : throw new NotSupportedImageFormatException($"No encoder registered for {format.Name}.");

    public IImageDecoder GetDecoder(IImageFormat format) =>
        decoders.TryGetValue(format, out IImageDecoder? d) ? d : throw new NotSupportedImageFormatException($"No decoder registered for {format.Name}.");

    public bool TryFindFormatByFileExtension(string extension, [NotNullWhen(true)] out IImageFormat? format)
    {
        string ext = extension.TrimStart('.');
        format = formats.FirstOrDefault(f => f.FileExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase));
        return format is not null;
    }

    public bool TryFindFormatByMimeType(string mimeType, [NotNullWhen(true)] out IImageFormat? format)
    {
        format = formats.FirstOrDefault(f => f.MimeTypes.Contains(mimeType, StringComparer.OrdinalIgnoreCase));
        return format is not null;
    }

    /// <summary>Detects the format of a header block.</summary>
    public IImageFormat? DetectFormat(ReadOnlySpan<byte> header)
    {
        // Detectors must cope with headers shorter than their HeaderSize (tiny files).
        foreach (IImageFormatDetector d in detectors)
        {
            if (d.TryDetectFormat(header, out IImageFormat? f))
            {
                return f;
            }
        }

        return null;
    }
}
