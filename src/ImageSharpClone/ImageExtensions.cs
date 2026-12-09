using ImageSharpClone.Formats;
using ImageSharpClone.Formats.Bmp;
using ImageSharpClone.Formats.Gif;
using ImageSharpClone.Formats.Jpeg;
using ImageSharpClone.Formats.Pbm;
using ImageSharpClone.Formats.Png;
using ImageSharpClone.Formats.Qoi;
using ImageSharpClone.Formats.Tga;
using ImageSharpClone.Formats.Tiff;

namespace ImageSharpClone;

/// <summary>Saving helpers for <see cref="Image"/>.</summary>
public static class ImageExtensions
{
    /// <summary>Saves the image, choosing the encoder from the file extension.</summary>
    public static void Save(this Image image, string path)
    {
        IImageEncoder encoder = GetEncoderForPath(image.Configuration, path);
        image.Save(path, encoder);
    }

    public static void Save(this Image image, string path, IImageEncoder encoder)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using FileStream fs = File.Create(path);
        image.Save(fs, encoder);
    }

    /// <summary>Saves the image to a stream in the given format.</summary>
    public static void Save(this Image image, Stream stream, IImageFormat format) =>
        image.Save(stream, image.Configuration.ImageFormatsManager.GetEncoder(format));

    public static Task SaveAsync(this Image image, string path, CancellationToken cancellationToken = default) =>
        image.SaveAsync(path, GetEncoderForPath(image.Configuration, path), cancellationToken);

    public static async Task SaveAsync(this Image image, string path, IImageEncoder encoder, CancellationToken cancellationToken = default)
    {
        await using FileStream fs = File.Create(path);
        await image.SaveAsync(fs, encoder, cancellationToken).ConfigureAwait(false);
    }

    public static async Task SaveAsync(this Image image, Stream stream, IImageEncoder encoder, CancellationToken cancellationToken = default)
    {
        // Encode to memory synchronously (CPU bound), then write asynchronously.
        using var ms = new MemoryStream();
        image.Save(ms, encoder);
        ms.Position = 0;
        await ms.CopyToAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Returns a <c>data:</c> URI with the encoded image, e.g. for HTML embedding.</summary>
    public static string ToBase64String(this Image image, IImageFormat format)
    {
        using var ms = new MemoryStream();
        image.Save(ms, format);
        return $"data:{format.DefaultMimeType};base64,{Convert.ToBase64String(ms.GetBuffer(), 0, (int)ms.Length)}";
    }

    public static void SaveAsPng(this Image image, string path, PngEncoder? encoder = null) => image.Save(path, encoder ?? new PngEncoder());

    public static void SaveAsPng(this Image image, Stream stream, PngEncoder? encoder = null) => image.Save(stream, encoder ?? new PngEncoder());

    public static void SaveAsJpeg(this Image image, string path, JpegEncoder? encoder = null) => image.Save(path, encoder ?? new JpegEncoder());

    public static void SaveAsJpeg(this Image image, Stream stream, JpegEncoder? encoder = null) => image.Save(stream, encoder ?? new JpegEncoder());

    public static void SaveAsBmp(this Image image, string path, BmpEncoder? encoder = null) => image.Save(path, encoder ?? new BmpEncoder());

    public static void SaveAsBmp(this Image image, Stream stream, BmpEncoder? encoder = null) => image.Save(stream, encoder ?? new BmpEncoder());

    public static void SaveAsGif(this Image image, string path, GifEncoder? encoder = null) => image.Save(path, encoder ?? new GifEncoder());

    public static void SaveAsGif(this Image image, Stream stream, GifEncoder? encoder = null) => image.Save(stream, encoder ?? new GifEncoder());

    public static void SaveAsTga(this Image image, string path, TgaEncoder? encoder = null) => image.Save(path, encoder ?? new TgaEncoder());

    public static void SaveAsTga(this Image image, Stream stream, TgaEncoder? encoder = null) => image.Save(stream, encoder ?? new TgaEncoder());

    public static void SaveAsQoi(this Image image, string path, QoiEncoder? encoder = null) => image.Save(path, encoder ?? new QoiEncoder());

    public static void SaveAsQoi(this Image image, Stream stream, QoiEncoder? encoder = null) => image.Save(stream, encoder ?? new QoiEncoder());

    public static void SaveAsPbm(this Image image, string path, PbmEncoder? encoder = null) => image.Save(path, encoder ?? new PbmEncoder());

    public static void SaveAsPbm(this Image image, Stream stream, PbmEncoder? encoder = null) => image.Save(stream, encoder ?? new PbmEncoder());

    public static void SaveAsTiff(this Image image, string path, TiffEncoder? encoder = null) => image.Save(path, encoder ?? new TiffEncoder());

    public static void SaveAsTiff(this Image image, Stream stream, TiffEncoder? encoder = null) => image.Save(stream, encoder ?? new TiffEncoder());

    private static IImageEncoder GetEncoderForPath(Configuration configuration, string path)
    {
        string ext = Path.GetExtension(path);
        if (string.IsNullOrEmpty(ext) || !configuration.ImageFormatsManager.TryFindFormatByFileExtension(ext, out IImageFormat? format))
        {
            throw new NotSupportedImageFormatException($"No encoder found for file extension '{ext}'.");
        }

        return configuration.ImageFormatsManager.GetEncoder(format);
    }
}
