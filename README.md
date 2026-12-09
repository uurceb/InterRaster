# InterRaster

[![CI](https://github.com/uurceb/InterRaster/actions/workflows/ci.yml/badge.svg)](https://github.com/uurceb/InterRaster/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/InterRaster.svg)](https://www.nuget.org/packages/InterRaster)

[SixLabors.ImageSharp](https://github.com/SixLabors/ImageSharp)'in API tasarımı incelenerek **sıfırdan** yazılmış,
**bağımlılıksız** (yalnızca BCL; **.NET 8** ve **.NET 10** hedefler) bir .NET görüntü işleme kütüphanesi.

```csharp
using InterRaster;
using InterRaster.Processing;

using Image image = Image.Load("foto.jpg");
image.Mutate(x => x
    .AutoOrient()
    .Resize(new ResizeOptions { Size = new Size(800, 600), Mode = ResizeMode.Max })
    .Sepia()
    .Vignette());
image.Save("sonuc.png");   // uzantıya göre encoder seçilir
```

---

## 🗺️ Mimari

```mermaid
flowchart LR
    subgraph IO["📂 Giriş / Çıkış"]
        F[(Dosya / Stream / byte[])]
    end

    subgraph Formats["🧩 Formats"]
        D{{Detector<br/>magic bytes}}
        DEC[IImageDecoder]
        ENC[IImageEncoder]
    end

    subgraph Core["🖼️ Çekirdek"]
        IMG["Image&lt;TPixel&gt;"]
        FR["ImageFrameCollection<br/>(animasyon karesi)"]
        BUF["Buffer2D&lt;TPixel&gt;"]
        META[ImageMetadata]
    end

    subgraph Proc["⚙️ Processing"]
        CTX["IImageProcessingContext<br/>Mutate / Clone"]
        P[IImageProcessor]
    end

    F --> D --> DEC --> IMG
    IMG --> FR --> BUF
    IMG --> META
    IMG -- "Mutate(x => ...)" --> CTX --> P --> IMG
    IMG --> ENC --> F
```

| ImageSharp kavramı | Bu projedeki karşılığı |
|---|---|
| `Image`, `Image<TPixel>` | ✅ aynı isimlerle |
| `IPixel<T>` + `Rgba32`, `L8`… | ✅ C# *static abstract* üyeler ile (`TPixel.FromVector4(v)`) |
| `image.Mutate(x => …)` / `Clone(x => …)` | ✅ akıcı (fluent) API |
| `Configuration` + `ImageFormatManager` | ✅ format modülleri ile genişletilebilir |
| `ProcessPixelRows`, `PixelAccessor<T>` | ✅ |
| `Image.Identify` / `DetectFormat` | ✅ yalnızca başlığı okur |
| `ImageFrameCollection` (çok kareli) | ✅ GIF animasyon, çok sayfalı TIFF |

---

## 🧩 Formatlar

| Format | Okuma | Yazma | Desteklenenler |
|---|:-:|:-:|---|
| 🟩 **PNG** | ✅ | ✅ | tüm renk tipleri, 1–16 bit, Adam7 interlace, tRNS, pHYs, tEXt, adaptif filtre, palet |
| 🟧 **JPEG** | ✅ | ✅ | baseline + **progressive**, 4:4:4 / 4:2:2 / 4:2:0, gri, CMYK/YCCK, restart marker, EXIF orientation, kalite tahmini |
| 🟪 **GIF** | ✅ | ✅ | **animasyon** (disposal, gecikme, döngü), LZW, interlace, şeffaflık |
| 🟦 **TIFF** | ✅ | ✅ | sıkıştırmasız / **LZW** / Deflate / PackBits, predictor, strip + **tile**, planar, palet, CMYK, 1–16 bit + float, **çok sayfa** |
| ⬜ **BMP** | ✅ | ✅ | 1/2/4/8 bit palet, 16/24/32 bit, bitfields, RLE4/RLE8, OS/2 |
| 🟥 **TGA** | ✅ | ✅ | renk haritalı / true-color / gri, RLE |
| 🟨 **QOI** | ✅ | ✅ | tam spesifikasyon |
| ⬛ **PBM/PGM/PPM** | ✅ | ✅ | P1–P6, ASCII + binary, 16 bit |

> ❌ Yok: WebP, AVIF, HEIC, ICC renk profili dönüşümü, metin/şekil çizimi (ImageSharp.Drawing ayrı bir paket).

---

## ⚙️ İşlemciler (`Mutate` / `Clone`)

```mermaid
mindmap
  root((Processing))
    Dönüşüm
      Resize · 7 mod · 13 kernel
      Crop · Pad
      Rotate · Flip · Skew
      AutoOrient · Transform(Matrix3x2)
    Renk filtreleri
      Grayscale · Sepia
      Brightness · Contrast
      Saturate · Hue · Invert
      Opacity · Lightness · BlackWhite
      Filter(ColorMatrix)
    Konvolüsyon
      GaussianBlur · BoxBlur · MedianBlur
      GaussianSharpen
      DetectEdges · 8 kernel
      Convolve(özel kernel)
    Efektler
      Pixelate · OilPaint
      Vignette · Glow
      HistogramEqualization
    İkili / Kuantizasyon
      BinaryThreshold · BinaryDither
      Quantize · Octree / Palet
      Floyd–Steinberg · Atkinson · Bayer
    Kompozisyon
      DrawImage · blend modları
      Fill · BackgroundColor
```

🎯 Çoğu işlemci bir **bölge** alabilir: `x.GaussianBlur(5, new Rectangle(0, 0, 100, 100))`
🧵 Satır bazlı işlemler `Parallel.For` ile çalışır (`Configuration.MaxDegreeOfParallelism`).
🎞️ Tüm işlemler **her kareye** uygulanır (animasyonlu GIF'i yeniden boyutlandırmak tek satır).

### 🖼️ Galeri (örnek uygulamanın çıktısı)

![Efekt galerisi](samples/gallery.png)

### Resize modları

| Mod | 🖼️ 200×100 → 100×100 | Davranış |
|---|---|---|
| `Crop` *(varsayılan)* | 100×100 | doldurur, taşanı kırpar |
| `Pad` | 100×100 | sığdırır, kenarları `PadColor` ile doldurur |
| `BoxPad` | 100×100 | Pad gibi ama **büyütmez** |
| `Max` | 100×50 | kutunun içine sığdırır |
| `Min` | — | asla büyütmez |
| `Stretch` | 100×100 | oranı yok sayar |
| `Manual` | — | `TargetRectangle` ile |

---

## 🚀 Örnekler

```csharp
// 📏 Küçük resim (thumbnail) – oran korunur
using var img = Image.Load<Rgba32>("girdi.png");
img.Mutate(x => x.Resize(300, 0));
img.SaveAsJpeg("thumb.jpg", new JpegEncoder { Quality = 80 });

// 🎞️ Animasyonlu GIF oluşturma
using var anim = new Image<Rgba32>(100, 100, Color.Red.ToPixel<Rgba32>());
var frame = anim.Frames.CreateFrame(Color.Blue.ToPixel<Rgba32>());
frame.Metadata.GetGifMetadata().FrameDelay = 50; // 1/100 sn
anim.SaveAsGif("anim.gif");

// 🔍 Sadece başlık bilgisi (pikselleri çözmeden)
ImageInfo info = Image.Identify("buyuk.tif");
Console.WriteLine($"{info.Format?.Name} {info.Width}x{info.Height}, {info.FrameCount} sayfa");

// 🧮 Piksellere doğrudan erişim
img.ProcessPixelRows(acc =>
{
    for (int y = 0; y < acc.Height; y++)
        foreach (ref Rgba32 p in acc.GetRowSpan(y))
            p.A = 255;
});

// 🎨 Özel renk matrisi
img.Mutate(x => x.Filter(KnownFilterMatrices.CreateHueFilter(90) * KnownFilterMatrices.CreateContrastFilter(1.2f)));

// 🗂️ Çok sayfalı TIFF, LZW
img.SaveAsTiff("cikti.tif", new TiffEncoder { Compression = TiffCompression.Lzw });
```

Daha fazlası: [`samples/InterRaster.Sample/Program.cs`](samples/InterRaster.Sample/Program.cs)
— tüm formatlara kaydeder ve 30 efektlik bir galeri üretir:

```bash
dotnet run -c Release -f net10.0 --project samples/InterRaster.Sample -- [girdi-resmi] [cikti-klasoru]
```

---

## 📄 TIFF ⇄ PDF örneği (`samples/TiffPdfConverter`)

Harici PDF kütüphanesi **yok** — PDF yazıcı, okuyucu ve CCITT fax decoder sıfırdan yazıldı.

```mermaid
flowchart LR
    T["🖼️ TIFF<br/>(çok sayfalı)"] -- "her frame = 1 sayfa" --> W["✍️ PdfImageWriter"]
    W --> P["📄 PDF"]
    P --> R["🔍 PdfDocument<br/>(parser)"] --> X["🧲 PdfImageExtractor<br/>sayfa başına en büyük görsel"]
    X --> T2["🖼️ TIFF<br/>LZW / Deflate / PackBits"]
```

```bash
cd samples/TiffPdfConverter
dotnet run -f net10.0 -- tiff2pdf scan.tif scan.pdf             # kayıpsız (Flate)
dotnet run -f net10.0 -- tiff2pdf photo.tif photo.pdf --jpeg 85 # JPEG ile küçük dosya
dotnet run -f net10.0 -- pdf2tiff scan.pdf scan.tif --compression lzw
dotnet run -f net10.0                                    # demo: TIFF → PDF → TIFF, birebir kontrol
```

| ✍️ TIFF → PDF | 🔍 PDF → TIFF |
|---|---|
| 📏 sayfa boyutu = piksel ÷ DPI | 📏 DPI = piksel ÷ çizim boyutu (`cm` matrisi) |
| 🎨 RGB / Gray otomatik | 🎨 RGB, Gray, CMYK, ICCBased, Indexed, `/Decode` |
| ⚫⚪ siyah-beyaz → 1 bit | 🗜️ Flate (+PNG/TIFF predictor), LZW, ASCIIHex, ASCII85, RunLength |
| 🗜️ Flate veya JPEG (DCT) | 📠 CCITT G3 (1D/2D) + G4, 📷 JPEG |
| 👻 alfa → `/SMask` | 👻 `/SMask` → alfa, `/ImageMask`, `/Rotate` |
| | 📦 PDF 1.5 object stream + xref stream |

⚠️ Sınırlar: metin/vektör sayfalar **render edilmez** (atlanır + uyarı) · JPX (JPEG 2000), JBIG2, şifreli PDF yok ·
farklı boyutlu sayfalar → sayfa başına ayrı TIFF.

---

## 📦 NuGet

```bash
dotnet add package InterRaster          # net8.0 + net10.0, bağımlılık yok
```

```bash
dotnet pack src/InterRaster -c Release -o artifacts       # 📦 .nupkg + 🐞 .snupkg (Source Link)
dotnet nuget push artifacts/InterRaster.*.nupkg -k <API_KEY> -s https://api.nuget.org/v3/index.json
```

### 🤖 GitHub Actions

```mermaid
flowchart LR
    PR["🔀 push main / PR"] --> CI["🧪 ci.yml<br/>Ubuntu · Windows · macOS<br/>net8.0 + net10.0 build + test"] --> ART["📦 önizleme paketi<br/>(artifact)"]
    TAG["🏷️ git tag v0.2.0"] --> REL["🚀 release.yml<br/>build · test · pack"] --> NUGET["📦 NuGet.org"]
    REL --> GHR["📝 GitHub Release<br/>+ .nupkg/.snupkg"]
```

```bash
git tag v0.2.0 && git push origin v0.2.0     # 🚀 sürüm = tag (v1.0.0-beta.1 → ön sürüm)
```

🔑 Tek seferlik: repo **Settings → Secrets and variables → Actions → New secret** → `NUGET_API_KEY`
(nuget.org → API Keys, kapsam: *Push*, paket: `InterRaster`).

| 🏷️ PackageId | ⚖️ Lisans | 🖼️ İkon | 📝 Paket README |
|---|---|---|---|
| `InterRaster` | MIT ([LICENSE](LICENSE)) | [icon.png](src/InterRaster/Package/icon.png) | İngilizce ([Package/README.md](src/InterRaster/Package/README.md)) |

---

## 📁 Proje yapısı

```
src/InterRaster/
├── Image.cs, Image.Load.cs, ImageFrame*.cs   🖼️ çekirdek tipler
├── Color.cs, Configuration.cs                 🎨 ⚙️
├── PixelFormats/                              Rgba32, Bgra32, Argb32, Rgb24, Bgr24,
│                                              L8, L16, La16, Rgba64, Rgb48, RgbaVector
├── Memory/Buffer2D.cs                         satır-öncelikli piksel tamponu
├── Metadata/                                  çözünürlük, EXIF yönü, format metaverisi
├── Formats/{Png,Jpeg,Gif,Tiff,Bmp,Tga,Qoi,Pbm}/
└── Processing/{Transforms,Filters,Convolution,Effects,Quantization,Drawing}/
tests/InterRaster.Tests/                   145 xUnit testi + referans görseller
samples/InterRaster.Sample/                demo konsol uygulaması
samples/TiffPdfConverter/                      TIFF ⇄ PDF (PDF yazıcı/okuyucu, CCITT)
tools/make_fixtures.py                         Pillow ile test görselleri üretir
```

---

## ✅ Doğrulama

```mermaid
flowchart LR
    PIL["🐍 Pillow / ImageMagick<br/>(referans)"] -- "fixture dosyaları<br/>+ ham RGBA" --> DEC["Bizim decoder"]
    DEC -- "piksel piksel karşılaştır" --> OK1["✅ kayıpsız: fark = 0<br/>✅ JPEG: ort. fark ≤ 3"]
    ENC["Bizim encoder"] -- "çıktı" --> PIL2["🐍 Pillow okur"]
    ENC -- "round-trip" --> DEC2["Bizim decoder"] --> OK2["✅ kayıpsız: birebir<br/>✅ JPEG: PSNR ≥ 32 dB"]
```

```bash
dotnet test        # 145 test × 2 (net8.0 + net10.0)
# -f net8.0 / -f net10.0 ile tek hedef seçilebilir
```

Test görsellerini yeniden üretmek için: `python3 tools/make_fixtures.py tests/InterRaster.Tests/Fixtures`

---

## ⚖️ Not

📜 Lisans: **MIT** — bkz. [LICENSE](LICENSE).


Bu proje ImageSharp'ın **kaynak kodunu kopyalamaz**; yalnızca halka açık API tasarımını örnek alır.
Codec'ler ilgili format spesifikasyonlarından (PNG, JFIF/ITU T.81, GIF89a, TIFF 6.0, QOI…) bağımsız olarak yazılmıştır.
