// ImageSharpClone sample: generates a test picture, encodes it in every format and
// renders a gallery of processing operations.
//
//   dotnet run --project samples/ImageSharpClone.Sample [input-image] [output-dir]
using System.Diagnostics;
using ImageSharpClone;
using ImageSharpClone.Formats.Gif;
using ImageSharpClone.Formats.Jpeg;
using ImageSharpClone.PixelFormats;
using ImageSharpClone.Processing;

string output = args.Length > 1 ? args[1] : Path.Combine(AppContext.BaseDirectory, "output");
Directory.CreateDirectory(output);

using Image<Rgba32> source = args.Length > 0 && args[0].Length > 0 ? Image.Load<Rgba32>(args[0]) : CreateDemoImage(480, 320);
Console.WriteLine($"Source: {source}");

// 1) Every encoder
foreach (string ext in new[] { "png", "jpg", "gif", "bmp", "tif", "tga", "qoi", "ppm" })
{
    string path = Path.Combine(output, $"source.{ext}");
    source.Save(path);
    var info = Image.Identify(path);
    Console.WriteLine($"  {ext,-4} {new FileInfo(path).Length,9:N0} bytes  -> identified as {info.Format?.Name} {info.Width}x{info.Height}");
}

// 2) Processing gallery
var operations = new (string Name, Action<IImageProcessingContext> Op)[]
{
    ("resize-crop-200x200", x => x.Resize(new ResizeOptions { Size = new Size(200, 200), Mode = ResizeMode.Crop })),
    ("resize-pad-300x300", x => x.Resize(new ResizeOptions { Size = new Size(300, 300), Mode = ResizeMode.Pad, PadColor = Color.WhiteSmoke })),
    ("resize-lanczos-half", x => x.Resize(source.Width / 2, 0, KnownResamplers.Lanczos3)),
    ("grayscale", x => x.Grayscale()),
    ("sepia", x => x.Sepia()),
    ("hue-120", x => x.Hue(120)),
    ("saturate-2", x => x.Saturate(2)),
    ("contrast-1.6", x => x.Contrast(1.6f)),
    ("brightness-0.6", x => x.Brightness(0.6f)),
    ("invert", x => x.Invert()),
    ("gaussian-blur-4", x => x.GaussianBlur(4)),
    ("box-blur-6", x => x.BoxBlur(6)),
    ("sharpen", x => x.GaussianSharpen(2)),
    ("edges-sobel", x => x.DetectEdges()),
    ("edges-laplacian", x => x.DetectEdges(EdgeDetectorKernel.Laplacian5x5)),
    ("pixelate-12", x => x.Pixelate(12)),
    ("oil-paint", x => x.OilPaint(12, 9)),
    ("vignette", x => x.Vignette()),
    ("glow", x => x.Glow()),
    ("threshold", x => x.BinaryThreshold(0.5f)),
    ("dither-bw", x => x.BinaryDither()),
    ("quantize-16", x => x.Quantize(new OctreeQuantizer(new QuantizerOptions { MaxColors = 16 }))),
    ("rotate-30", x => x.Rotate(30)),
    ("rotate-90", x => x.Rotate(RotateMode.Rotate90)),
    ("flip-h", x => x.Flip(FlipMode.Horizontal)),
    ("skew", x => x.Skew(20, 0)),
    ("crop-center", x => x.Crop(new Rectangle(source.Width / 4, source.Height / 4, source.Width / 2, source.Height / 2))),
    ("region-blur", x => x.GaussianBlur(6, new Rectangle(0, 0, source.Width / 2, source.Height))),
    ("histogram-eq", x => x.HistogramEqualization()),
    ("chain", x => x.Resize(240, 0).Sepia().Vignette().Rotate(-8).BackgroundColor(Color.White)),
};

var sw = Stopwatch.StartNew();
foreach ((string name, Action<IImageProcessingContext> op) in operations)
{
    sw.Restart();
    using Image<Rgba32> result = source.Clone(op);
    result.SaveAsPng(Path.Combine(output, $"fx-{name}.png"));
    Console.WriteLine($"  {name,-22} {result.Width,4}x{result.Height,-4} {sw.ElapsedMilliseconds,5} ms");
}

// 3) Compositing + animation
using (Image<Rgba32> canvas = source.Clone(x => x.Brightness(0.5f)))
using (Image<Rgba32> logo = source.Clone(x => x.Resize(120, 0).Grayscale()))
{
    canvas.Mutate(x => x.DrawImage(logo, new Point(20, 20), 0.8f));
    canvas.SaveAsJpeg(Path.Combine(output, "composite.jpg"), new JpegEncoder { Quality = 85 });
}

using (Image<Rgba32> anim = source.Clone(x => x.Resize(160, 0)))
{
    for (int i = 1; i < 12; i++)
    {
        int deg = i * 30;
        using Image<Rgba32> frame = anim.Frames.CloneFrame(0);
        frame.Mutate(x => x.Hue(deg));
        anim.Frames.AddFrame(frame.Frames.RootFrame).Metadata.GetGifMetadata().FrameDelay = 8;
    }

    anim.Frames.RootFrame.Metadata.GetGifMetadata().FrameDelay = 8;
    anim.SaveAsGif(Path.Combine(output, "hue-cycle.gif"));
    Console.WriteLine($"  animated gif: {anim.Frames.Count} frames");
}

Console.WriteLine($"Done -> {output}");

static Image<Rgba32> CreateDemoImage(int w, int h)
{
    var image = new Image<Rgba32>(w, h);
    image.ProcessPixelRows(accessor =>
    {
        for (int y = 0; y < accessor.Height; y++)
        {
            Span<Rgba32> row = accessor.GetRowSpan(y);
            for (int x = 0; x < row.Length; x++)
            {
                float fx = x / (float)w, fy = y / (float)h;

                // Sky gradient, a sun and rolling hills.
                var sky = new Rgba32((byte)(40 + (80 * fy)), (byte)(110 + (90 * fy)), (byte)(220 - (40 * fy)));
                float sun = MathF.Sqrt(MathF.Pow(fx - 0.72f, 2) + MathF.Pow((fy - 0.3f) * h / w, 2));
                float hill = 0.65f + (0.08f * MathF.Sin(fx * 9)) + (0.05f * MathF.Sin((fx * 23) + 1));
                Rgba32 c = sky;
                if (sun < 0.09f)
                {
                    c = new Rgba32(255, (byte)(200 + (55 * (1 - (sun / 0.09f)))), 60);
                }

                if (fy > hill)
                {
                    float shade = 1 - ((fy - hill) * 1.5f);
                    c = new Rgba32((byte)(40 * shade), (byte)((120 + (60 * MathF.Sin(x * 0.2f) * MathF.Sin(y * 0.2f))) * shade), (byte)(50 * shade));
                }

                row[x] = c;
            }
        }
    });
    return image;
}
