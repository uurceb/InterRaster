using System.Runtime.InteropServices;
using ImageSharpClone.Formats;
using ImageSharpClone.PixelFormats;
using ImageSharpClone.Processing;

namespace ImageSharpClone;

/// <content>Static factory methods: load, identify and detect.</content>
public abstract partial class Image
{
    // ---- Load (non-generic: decodes to Rgba32) ----------------------------------------------
    public static Image Load(string path) => Load<Rgba32>(DecoderOptions.Default, path);

    public static Image Load(DecoderOptions options, string path) => Load<Rgba32>(options, path);

    public static Image Load(Stream stream) => Load<Rgba32>(DecoderOptions.Default, stream);

    public static Image Load(DecoderOptions options, Stream stream) => Load<Rgba32>(options, stream);

    public static Image Load(ReadOnlySpan<byte> data) => Load<Rgba32>(DecoderOptions.Default, data);

    public static Task<Image> LoadAsync(Stream stream, CancellationToken cancellationToken = default) =>
        LoadAsync(DecoderOptions.Default, stream, cancellationToken);

    public static async Task<Image> LoadAsync(DecoderOptions options, Stream stream, CancellationToken cancellationToken = default) =>
        await LoadAsync<Rgba32>(options, stream, cancellationToken).ConfigureAwait(false);

    public static async Task<Image> LoadAsync(string path, CancellationToken cancellationToken = default) =>
        await LoadAsync<Rgba32>(path, cancellationToken).ConfigureAwait(false);

    // ---- Load<TPixel> --------------------------------------------------------------------------
    public static Image<TPixel> Load<TPixel>(string path)
        where TPixel : unmanaged, IPixel<TPixel> => Load<TPixel>(DecoderOptions.Default, path);

    public static Image<TPixel> Load<TPixel>(DecoderOptions options, string path)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using FileStream fs = File.OpenRead(path);
        return Load<TPixel>(options, fs);
    }

    public static Image<TPixel> Load<TPixel>(Stream stream)
        where TPixel : unmanaged, IPixel<TPixel> => Load<TPixel>(DecoderOptions.Default, stream);

    public static Image<TPixel> Load<TPixel>(ReadOnlySpan<byte> data)
        where TPixel : unmanaged, IPixel<TPixel> => Load<TPixel>(DecoderOptions.Default, data);

    public static Image<TPixel> Load<TPixel>(DecoderOptions options, ReadOnlySpan<byte> data)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using var ms = new MemoryStream(data.ToArray(), writable: false);
        return Load<TPixel>(options, ms);
    }

    public static Image<TPixel> Load<TPixel>(DecoderOptions options, Stream stream)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(stream);
        return WithSeekableStream(stream, s =>
        {
            IImageFormat format = DetectFormatCore(options.Configuration, s);
            IImageDecoder decoder = options.Configuration.ImageFormatsManager.GetDecoder(format);
            Image<TPixel> image;
            try
            {
                image = decoder.Decode<TPixel>(options, s);
            }
            catch (Exception ex) when (ex is EndOfStreamException or IndexOutOfRangeException or ArgumentOutOfRangeException or InvalidDataException)
            {
                throw new InvalidImageContentException($"Cannot decode {format.Name} image: {ex.Message}", ex);
            }

            image.Metadata.DecodedImageFormat = format;
            if (options.TargetSize is { } target && (image.Width > target.Width || image.Height > target.Height))
            {
                image.Mutate(x => x.Resize(new ResizeOptions { Size = target, Mode = ResizeMode.Max }));
            }

            return image;
        });
    }

    public static Task<Image<TPixel>> LoadAsync<TPixel>(string path, CancellationToken cancellationToken = default)
        where TPixel : unmanaged, IPixel<TPixel> => LoadAsyncCore<TPixel>(DecoderOptions.Default, File.OpenRead(path), true, cancellationToken);

    public static Task<Image<TPixel>> LoadAsync<TPixel>(DecoderOptions options, Stream stream, CancellationToken cancellationToken = default)
        where TPixel : unmanaged, IPixel<TPixel> => LoadAsyncCore<TPixel>(options, stream, false, cancellationToken);

    private static async Task<Image<TPixel>> LoadAsyncCore<TPixel>(DecoderOptions options, Stream stream, bool dispose, CancellationToken ct)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        try
        {
            // Decoding is CPU bound; only the I/O is asynchronous.
            var ms = new MemoryStream();
            await stream.CopyToAsync(ms, ct).ConfigureAwait(false);
            ms.Position = 0;
            return Load<TPixel>(options, ms);
        }
        finally
        {
            if (dispose)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    // ---- Identify / DetectFormat ---------------------------------------------------------------
    public static ImageInfo Identify(string path)
    {
        using FileStream fs = File.OpenRead(path);
        return Identify(fs);
    }

    public static ImageInfo Identify(ReadOnlySpan<byte> data)
    {
        using var ms = new MemoryStream(data.ToArray(), writable: false);
        return Identify(ms);
    }

    public static ImageInfo Identify(Stream stream) => Identify(DecoderOptions.Default, stream);

    public static ImageInfo Identify(DecoderOptions options, Stream stream) => WithSeekableStream(stream, s =>
    {
        IImageFormat format = DetectFormatCore(options.Configuration, s);
        ImageInfo info = options.Configuration.ImageFormatsManager.GetDecoder(format).Identify(options, s);
        info.Metadata.DecodedImageFormat = format;
        return info;
    });

    public static IImageFormat DetectFormat(string path)
    {
        using FileStream fs = File.OpenRead(path);
        return DetectFormat(fs);
    }

    public static IImageFormat DetectFormat(ReadOnlySpan<byte> data) =>
        Configuration.Default.ImageFormatsManager.DetectFormat(data) ?? throw new UnknownImageFormatException("Unknown image format.");

    public static IImageFormat DetectFormat(Stream stream) =>
        WithSeekableStream(stream, s => DetectFormatCore(Configuration.Default, s));

    // ---- Raw pixel data ------------------------------------------------------------------------
    public static Image<TPixel> LoadPixelData<TPixel>(ReadOnlySpan<TPixel> data, int width, int height)
        where TPixel : unmanaged, IPixel<TPixel> => LoadPixelData(Configuration.Default, data, width, height);

    public static Image<TPixel> LoadPixelData<TPixel>(Configuration configuration, ReadOnlySpan<TPixel> data, int width, int height)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int count = width * height;
        if (data.Length < count)
        {
            throw new ArgumentException($"Expected at least {count} pixels but got {data.Length}.", nameof(data));
        }

        var image = new Image<TPixel>(configuration, width, height);
        data[..count].CopyTo(image.Frames.RootFrame.PixelBuffer.GetSpan());
        return image;
    }

    public static Image<TPixel> LoadPixelData<TPixel>(ReadOnlySpan<byte> data, int width, int height)
        where TPixel : unmanaged, IPixel<TPixel> => LoadPixelData(MemoryMarshal.Cast<byte, TPixel>(data), width, height);

    // ---- helpers -------------------------------------------------------------------------------
    private static IImageFormat DetectFormatCore(Configuration configuration, Stream s)
    {
        long start = s.Position;
        int headerSize = Math.Max(configuration.ImageFormatsManager.MaxHeaderSize, 1);
        byte[] header = new byte[headerSize];
        int read = 0;
        while (read < headerSize)
        {
            int n = s.Read(header, read, headerSize - read);
            if (n == 0)
            {
                break;
            }

            read += n;
        }

        s.Position = start;
        if (read == 0)
        {
            throw new UnknownImageFormatException("The stream is empty.");
        }

        return configuration.ImageFormatsManager.DetectFormat(header.AsSpan(0, read))
            ?? throw new UnknownImageFormatException("Image cannot be loaded. Unknown or unsupported format. Supported: "
                + string.Join(", ", configuration.ImageFormats.Select(f => f.Name)));
    }

    private static T WithSeekableStream<T>(Stream stream, Func<Stream, T> action)
    {
        if (!stream.CanRead)
        {
            throw new NotSupportedException("Cannot read from the stream.");
        }

        if (stream.CanSeek)
        {
            return action(stream);
        }

        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        ms.Position = 0;
        return action(ms);
    }
}
