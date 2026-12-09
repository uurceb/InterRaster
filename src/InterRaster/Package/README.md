# InterRaster

A **dependency-free** image processing library for **.NET 8** and **.NET 10**, written from scratch in pure C#
(no native code, no other packages). The API design follows the familiar `Image.Load` → `Mutate` → `Save` style.

```csharp
using InterRaster;
using InterRaster.Processing;

using Image image = Image.Load("photo.jpg");
image.Mutate(x => x
    .AutoOrient()
    .Resize(new ResizeOptions { Size = new Size(800, 600), Mode = ResizeMode.Max })
    .Sepia()
    .Vignette());
image.Save("result.png"); // encoder picked from the file extension
```

## Formats

| Format | Read | Write | Highlights |
|---|:-:|:-:|---|
| **PNG** | ✅ | ✅ | all color types, 1–16 bit, Adam7, tRNS, pHYs, tEXt, adaptive filtering, palettes |
| **JPEG** | ✅ | ✅ | baseline + progressive decode, 4:4:4 / 4:2:2 / 4:2:0, grayscale, CMYK/YCCK, EXIF orientation |
| **GIF** | ✅ | ✅ | animation (disposal, delay, looping), interlace, transparency |
| **TIFF** | ✅ | ✅ | none / LZW / Deflate / PackBits, predictor, strips + tiles, planar, palette, CMYK, 1–16 bit + float, multi-page |
| **BMP** | ✅ | ✅ | 1/2/4/8 bit palette, 16/24/32 bit, bitfields, RLE4/RLE8, OS/2 |
| **TGA** | ✅ | ✅ | color-mapped / true-color / grayscale, RLE |
| **QOI** | ✅ | ✅ | full specification |
| **PBM/PGM/PPM** | ✅ | ✅ | P1–P6, ASCII + binary, 16 bit |

Not included: WebP, AVIF, HEIC, ICC profile conversion, text/shape drawing.

## Processing (`Mutate` / `Clone`)

- **Transforms:** Resize (7 modes, 13 resamplers), Crop, Pad, Rotate, Flip, Skew, AutoOrient, Transform(Matrix3x2)
- **Color:** Grayscale, Sepia, Brightness, Contrast, Saturate, Hue, Invert, Opacity, Lightness, BlackWhite, Filter(ColorMatrix)
- **Convolution:** GaussianBlur, BoxBlur, MedianBlur, GaussianSharpen, DetectEdges (8 kernels), custom kernels
- **Effects:** Pixelate, OilPaint, Vignette, Glow, HistogramEqualization
- **Binarization / quantization:** BinaryThreshold, dithering (Floyd–Steinberg, Atkinson, Bayer…), Octree / palette quantizers
- **Composition:** DrawImage with blend modes, Fill, BackgroundColor

Most processors accept a target region, row-based work runs in parallel, and every operation applies to all
frames (resizing an animated GIF is one line).

## More examples

```csharp
using InterRaster;
using InterRaster.Formats;
using InterRaster.Formats.Jpeg;
using InterRaster.Formats.Tiff;
using InterRaster.PixelFormats;
using InterRaster.Processing;

// Thumbnail, aspect ratio preserved
using var img = Image.Load<Rgba32>("input.png");
img.Mutate(x => x.Resize(300, 0));
img.SaveAsJpeg("thumb.jpg", new JpegEncoder { Quality = 80 });

// Header only, without decoding pixels
ImageInfo info = Image.Identify("large.tif");
Console.WriteLine($"{info.Format?.Name} {info.Width}x{info.Height}, {info.FrameCount} page(s)");

// Direct pixel access
img.ProcessPixelRows(rows =>
{
    for (int y = 0; y < rows.Height; y++)
        foreach (ref Rgba32 p in rows.GetRowSpan(y))
            p.A = 255;
});

// Multi-page TIFF with LZW
img.SaveAsTiff("output.tif", new TiffEncoder { Compression = TiffCompression.Lzw });
```

## Links

- Source, samples (including a TIFF ⇄ PDF converter) and issues: https://github.com/uurceb/InterRaster
- License: MIT
