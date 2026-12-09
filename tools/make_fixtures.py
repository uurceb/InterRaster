"""Generates decoder test fixtures with Pillow (a reference implementation).

For every fixture `name.ext` a raw RGBA reference `name.ext.rgba` is written
(4 bytes/pixel, row-major) together with `name.ext.size` ("W H").
Run: python3 tools/make_fixtures.py tests/ImageSharpClone.Tests/Fixtures
"""
import math
import os
import sys

from PIL import Image

out = sys.argv[1]
os.makedirs(out, exist_ok=True)

W, H = 61, 47  # odd sizes exercise padding / partial MCUs


def base_rgba():
    im = Image.new("RGBA", (W, H))
    px = im.load()
    for y in range(H):
        for x in range(W):
            r = int(255 * x / (W - 1))
            g = int(255 * y / (H - 1))
            b = int(128 + 127 * math.sin(x / 5.0) * math.cos(y / 7.0))
            a = 255 if (x // 8 + y // 8) % 3 else int(255 * x / W)
            px[x, y] = (r, g, b, a)
    return im


def save(im, name, **kw):
    path = os.path.join(out, name)
    im.save(path, **kw)
    ref = Image.open(path)
    if getattr(ref, "n_frames", 1) > 1:
        ref.seek(0)
    ref = ref.convert("RGBA")
    with open(path + ".rgba", "wb") as f:
        f.write(ref.tobytes())
    with open(path + ".size", "w") as f:
        f.write(f"{ref.width} {ref.height}")


rgba = base_rgba()
rgb = rgba.convert("RGB")
gray = rgb.convert("L")
pal = rgb.quantize(colors=200)

# PNG
save(rgba, "rgba.png")
save(rgb, "rgb_interlaced.png", interlace=1)
save(pal, "palette.png")
save(gray, "gray.png")
save(gray.convert("1"), "bilevel.png")
save(rgba.convert("LA"), "gray_alpha.png")
g16 = Image.frombytes("I;16", (W, H), bytes((i * 37) % 256 for i in range(W * H * 2)))
save(g16, "gray16.png")
# Pillow clamps I;16 -> 8 bit instead of scaling, so write the reference (v >> 8) by hand.
vals = list(g16.tobytes("raw", "I;16"))
with open(os.path.join(out, "gray16.png.rgba"), "wb") as f:
    for i in range(0, len(vals), 2):
        g = vals[i + 1]
        f.write(bytes((g, g, g, 255)))

# JPEG
save(rgb, "baseline420.jpg", quality=90, subsampling=2)
save(rgb, "baseline444.jpg", quality=95, subsampling=0)
save(rgb, "progressive.jpg", quality=90, progressive=True)
save(rgb, "restart.jpg", quality=90, restart_marker_rows=1)
save(gray, "gray.jpg", quality=90)
save(rgb.convert("CMYK"), "cmyk.jpg", quality=95)

# GIF
save(pal, "static.gif")
frames = [rgb.rotate(i * 30).quantize(colors=64) for i in range(4)]
path = os.path.join(out, "animated.gif")
frames[0].save(path, save_all=True, append_images=frames[1:], duration=80, loop=0)
first = Image.open(path).convert("RGBA")
open(path + ".rgba", "wb").write(first.tobytes())
open(path + ".size", "w").write(f"{W} {H}")

# BMP
save(rgb, "rgb24.bmp")
save(pal, "pal8.bmp")
save(gray.convert("1"), "mono.bmp")
save(rgba, "rgba32.bmp")

# TIFF
save(rgb, "none.tif")
save(rgb, "lzw.tif", compression="tiff_lzw")
save(rgba, "deflate_rgba.tif", compression="tiff_adobe_deflate")
save(rgb, "packbits.tif", compression="packbits")
save(gray, "gray.tif", compression="tiff_lzw")
save(pal, "palette.tif")
save(gray.convert("1"), "bilevel.tif")
# tiled.tif / planar.tif are made with ImageMagick:
#   convert none.tif -define tiff:tile-geometry=16x16 -compress lzw tiled.tif
#   convert none.tif -interlace plane -compress zip planar.tif

# TGA / PPM / QOI
save(rgba, "rgba.tga")
save(rgb, "rle.tga", compression="tga_rle")
save(rgb, "rgb.ppm")
save(gray, "gray.pgm")
try:
    save(rgba, "rgba.qoi")
except Exception as e:  # older Pillow lacks a QOI encoder
    print("qoi skipped:", e)

print("fixtures written to", out)
