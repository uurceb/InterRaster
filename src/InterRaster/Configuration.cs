using InterRaster.Formats;
using InterRaster.Formats.Bmp;
using InterRaster.Formats.Gif;
using InterRaster.Formats.Jpeg;
using InterRaster.Formats.Pbm;
using InterRaster.Formats.Png;
using InterRaster.Formats.Qoi;
using InterRaster.Formats.Tga;
using InterRaster.Formats.Tiff;

namespace InterRaster;

/// <summary>Global settings: registered formats and parallelism.</summary>
public sealed class Configuration
{
    private static readonly Lazy<Configuration> DefaultLazy = new(CreateDefaultInstance);
    private int maxDegreeOfParallelism = Environment.ProcessorCount;

    public Configuration(params IImageFormatConfigurationModule[] modules)
    {
        foreach (IImageFormatConfigurationModule m in modules)
        {
            Configure(m);
        }
    }

    /// <summary>Gets the shared default configuration with every built-in format registered.</summary>
    public static Configuration Default => DefaultLazy.Value;

    public ImageFormatManager ImageFormatsManager { get; } = new();

    public IEnumerable<IImageFormat> ImageFormats => ImageFormatsManager.ImageFormats;

    /// <summary>Gets or sets the maximum number of threads used by processors. -1 means unlimited.</summary>
    public int MaxDegreeOfParallelism
    {
        get => maxDegreeOfParallelism;
        set
        {
            if (value == 0 || value < -1)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            maxDegreeOfParallelism = value;
        }
    }

    public void Configure(IImageFormatConfigurationModule module) => module.Configure(ImageFormatsManager);

    /// <summary>Creates a shallow copy that can be customised without affecting <see cref="Default"/>.</summary>
    public Configuration Clone()
    {
        Configuration c = CreateDefaultInstance();
        c.MaxDegreeOfParallelism = MaxDegreeOfParallelism;
        return c;
    }

    internal ParallelOptions GetParallelOptions() => new() { MaxDegreeOfParallelism = maxDegreeOfParallelism };

    internal static Configuration CreateDefaultInstance() => new(
        new PngConfigurationModule(),
        new JpegConfigurationModule(),
        new GifConfigurationModule(),
        new BmpConfigurationModule(),
        new TiffConfigurationModule(),
        new QoiConfigurationModule(),
        new PbmConfigurationModule(),
        new TgaConfigurationModule()); // last: TGA has no magic number, detection is heuristic
}
