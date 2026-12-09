using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using ImageSharpClone.Metadata;
using ImageSharpClone.PixelFormats;
using ImageSharpClone.Processing;

namespace ImageSharpClone.Formats.Gif;

/// <summary>Graphics Interchange Format (static and animated).</summary>
public sealed class GifFormat : ImageFormatBase
{
    private GifFormat()
    {
    }

    public static GifFormat Instance { get; } = new();

    public override string Name => "GIF";

    public override string DefaultMimeType => "image/gif";

    public override IEnumerable<string> MimeTypes => new[] { "image/gif" };

    public override IEnumerable<string> FileExtensions => new[] { "gif" };
}

public enum GifDisposalMethod : byte
{
    Unspecified = 0,
    NotDispose = 1,
    RestoreToBackground = 2,
    RestoreToPrevious = 3,
}

/// <summary>GIF image level metadata.</summary>
public sealed class GifMetadata : IFormatMetadata
{
    /// <summary>Gets or sets the number of animation loops. 0 = forever.</summary>
    public ushort RepeatCount { get; set; }

    public IFormatMetadata DeepClone() => (GifMetadata)MemberwiseClone();
}

/// <summary>GIF frame level metadata.</summary>
public sealed class GifFrameMetadata : IFormatMetadata
{
    /// <summary>Gets or sets the frame delay in hundredths (1/100) of a second.</summary>
    public int FrameDelay { get; set; }

    public GifDisposalMethod DisposalMethod { get; set; }

    public IFormatMetadata DeepClone() => (GifFrameMetadata)MemberwiseClone();
}

public static class GifMetadataExtensions
{
    public static GifMetadata GetGifMetadata(this ImageMetadata metadata) => metadata.GetFormatMetadata<GifMetadata>();

    public static GifFrameMetadata GetGifMetadata(this ImageFrameMetadata metadata) => metadata.GetFormatMetadata<GifFrameMetadata>();
}

public sealed class GifImageFormatDetector : IImageFormatDetector
{
    public int HeaderSize => 6;

    public bool TryDetectFormat(ReadOnlySpan<byte> header, [NotNullWhen(true)] out IImageFormat? format)
    {
        format = header.Length >= 6 && header[0] == 'G' && header[1] == 'I' && header[2] == 'F'
            && header[3] == '8' && (header[4] == '7' || header[4] == '9') && header[5] == 'a'
            ? GifFormat.Instance
            : null;
        return format is not null;
    }
}

public sealed class GifConfigurationModule : IImageFormatConfigurationModule
{
    public void Configure(ImageFormatManager manager)
    {
        manager.SetEncoder(GifFormat.Instance, new GifEncoder());
        manager.SetDecoder(GifFormat.Instance, new GifDecoder());
        manager.AddImageFormatDetector(new GifImageFormatDetector());
    }
}

/// <summary>Decodes GIF87a/GIF89a, compositing animation frames onto a full canvas.</summary>
public sealed class GifDecoder : IImageDecoder
{
    public ImageInfo Identify(DecoderOptions options, Stream stream)
    {
        byte[] d = StreamHelpers.ReadAll(stream);
        StreamHelpers.EnsureAvailable(d, 0, 13, "GIF");
        int w = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(6));
        int h = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(8));
        int frames = 0;
        var meta = new ImageMetadata();
        Parse(d, options.MaxFrames, meta, (_, _) => frames++, decodePixels: false);
        return new ImageInfo(w, h, 8, frames, meta);
    }

    public Image<TPixel> Decode<TPixel>(DecoderOptions options, Stream stream)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        byte[] d = StreamHelpers.ReadAll(stream);
        StreamHelpers.EnsureAvailable(d, 0, 13, "GIF");
        int w = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(6));
        int h = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(8));
        StreamHelpers.ValidateDimensions(w, h, "GIF");

        var meta = new ImageMetadata();
        var frames = new List<ImageFrame<TPixel>>();
        var canvas = new Rgba32[w * h];
        Rgba32[]? previous = null;

        Parse(d, options.MaxFrames, meta, (f, info) =>
        {
            // Save state for "restore to previous".
            if (info.Disposal == GifDisposalMethod.RestoreToPrevious)
            {
                previous = (Rgba32[])canvas.Clone();
            }

            for (int y = 0; y < f.Height; y++)
            {
                int cy = f.Top + y;
                if ((uint)cy >= (uint)h)
                {
                    continue;
                }

                for (int x = 0; x < f.Width; x++)
                {
                    int cx = f.Left + x;
                    if ((uint)cx >= (uint)w)
                    {
                        continue;
                    }

                    int idx = f.Indices[(y * f.Width) + x];
                    if (idx == info.TransparentIndex || idx >= f.Palette.Length)
                    {
                        continue;
                    }

                    canvas[(cy * w) + cx] = f.Palette[idx];
                }
            }

            var frame = new ImageFrame<TPixel>(w, h);
            PixelOperations.FromRgba32<TPixel>(canvas, frame.PixelBuffer.GetSpan());
            GifFrameMetadata fm = frame.Metadata.GetGifMetadata();
            fm.FrameDelay = info.Delay;
            fm.DisposalMethod = info.Disposal;
            frames.Add(frame);

            // Apply disposal for the next frame.
            switch (info.Disposal)
            {
                case GifDisposalMethod.RestoreToBackground:
                    for (int y = Math.Max(0, f.Top); y < Math.Min(h, f.Top + f.Height); y++)
                    {
                        canvas.AsSpan((y * w) + Math.Max(0, f.Left), Math.Max(0, Math.Min(w, f.Left + f.Width) - Math.Max(0, f.Left))).Clear();
                    }

                    break;
                case GifDisposalMethod.RestoreToPrevious when previous is not null:
                    previous.CopyTo(canvas, 0);
                    break;
            }
        }, decodePixels: true);

        if (frames.Count == 0)
        {
            throw new InvalidImageContentException("GIF contains no image data.");
        }

        return new Image<TPixel>(options.Configuration, meta, frames);
    }

    private sealed record FrameData(int Left, int Top, int Width, int Height, Rgba32[] Palette, byte[] Indices);

    private readonly record struct ControlInfo(int Delay, GifDisposalMethod Disposal, int TransparentIndex);

    private static void Parse(byte[] d, int maxFrames, ImageMetadata meta, Action<FrameData, ControlInfo> onFrame, bool decodePixels)
    {
        int pos = 6;
        byte packed = d[pos + 4];
        pos += 7;
        Rgba32[] globalPalette = Array.Empty<Rgba32>();
        if ((packed & 0x80) != 0)
        {
            int size = 2 << (packed & 7);
            globalPalette = ReadPalette(d, pos, size);
            pos += size * 3;
        }

        var control = new ControlInfo(0, GifDisposalMethod.Unspecified, -1);
        int frameCount = 0;
        while (pos < d.Length && frameCount < maxFrames)
        {
            byte block = d[pos++];
            if (block == 0x3B)
            {
                break; // trailer
            }

            if (block == 0x21)
            {
                if (pos >= d.Length)
                {
                    break;
                }

                byte label = d[pos++];
                if (label == 0xF9 && pos + 5 < d.Length && d[pos] >= 4)
                {
                    byte p = d[pos + 1];
                    int delay = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(pos + 2));
                    int ti = (p & 1) != 0 ? d[pos + 4] : -1;
                    control = new ControlInfo(delay, (GifDisposalMethod)((p >> 2) & 7), ti);
                }
                else if (label == 0xFF && pos + 14 < d.Length && d[pos] == 11)
                {
                    string app = System.Text.Encoding.ASCII.GetString(d, pos + 1, 11);
                    if ((app == "NETSCAPE2.0" || app == "ANIMEXTS1.0") && d[pos + 12] >= 3 && d[pos + 13] == 1)
                    {
                        meta.GetGifMetadata().RepeatCount = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(pos + 14));
                    }
                }
                else if (label == 0xFE)
                {
                    meta.Text["Comment"] = System.Text.Encoding.ASCII.GetString(ReadSubBlocks(d, ref pos));
                    continue;
                }

                SkipSubBlocks(d, ref pos);
                continue;
            }

            if (block != 0x2C)
            {
                break; // unknown block: stop gracefully
            }

            StreamHelpers.EnsureAvailable(d, pos, 9, "GIF");
            int left = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(pos));
            int top = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(pos + 2));
            int fw = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(pos + 4));
            int fh = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(pos + 6));
            byte fp = d[pos + 8];
            pos += 9;
            Rgba32[] palette = globalPalette;
            if ((fp & 0x80) != 0)
            {
                int size = 2 << (fp & 7);
                palette = ReadPalette(d, pos, size);
                pos += size * 3;
            }

            bool interlaced = (fp & 0x40) != 0;
            int minCodeSize = pos < d.Length ? d[pos++] : 8;
            byte[] lzw = ReadSubBlocks(d, ref pos);
            if (decodePixels && fw > 0 && fh > 0)
            {
                byte[] indices = LzwDecode(lzw, minCodeSize, fw * fh);
                if (interlaced)
                {
                    indices = Deinterlace(indices, fw, fh);
                }

                onFrame(new FrameData(left, top, fw, fh, palette, indices), control);
            }
            else
            {
                onFrame(new FrameData(left, top, fw, fh, palette, Array.Empty<byte>()), control);
            }

            frameCount++;
            control = new ControlInfo(0, GifDisposalMethod.Unspecified, -1);
        }
    }

    private static Rgba32[] ReadPalette(byte[] d, int pos, int count)
    {
        StreamHelpers.EnsureAvailable(d, pos, count * 3, "GIF");
        var p = new Rgba32[count];
        for (int i = 0; i < count; i++)
        {
            p[i] = new Rgba32(d[pos + (i * 3)], d[pos + (i * 3) + 1], d[pos + (i * 3) + 2], 255);
        }

        return p;
    }

    private static void SkipSubBlocks(byte[] d, ref int pos)
    {
        while (pos < d.Length)
        {
            int len = d[pos++];
            if (len == 0)
            {
                return;
            }

            pos += len;
        }
    }

    private static byte[] ReadSubBlocks(byte[] d, ref int pos)
    {
        using var ms = new MemoryStream();
        while (pos < d.Length)
        {
            int len = d[pos++];
            if (len == 0)
            {
                break;
            }

            len = Math.Min(len, d.Length - pos);
            ms.Write(d, pos, len);
            pos += len;
        }

        return ms.ToArray();
    }

    internal static byte[] LzwDecode(byte[] input, int minCodeSize, int pixelCount)
    {
        if (minCodeSize is < 1 or > 11)
        {
            throw new InvalidImageContentException($"Invalid GIF LZW code size {minCodeSize}.");
        }

        byte[] output = new byte[pixelCount];
        int clear = 1 << minCodeSize;
        int eoi = clear + 1;
        int codeSize = minCodeSize + 1;
        int next = clear + 2;
        short[] prefix = new short[4096];
        byte[] suffix = new byte[4096];
        byte[] stack = new byte[4097];
        for (int i = 0; i < clear; i++)
        {
            suffix[i] = (byte)i;
        }

        int outPos = 0;
        int oldCode = -1;
        byte first = 0;
        int bitBuf = 0, bitCount = 0, inPos = 0;

        while (outPos < pixelCount)
        {
            while (bitCount < codeSize)
            {
                if (inPos >= input.Length)
                {
                    return output; // truncated data
                }

                bitBuf |= input[inPos++] << bitCount;
                bitCount += 8;
            }

            int code = bitBuf & ((1 << codeSize) - 1);
            bitBuf >>= codeSize;
            bitCount -= codeSize;

            if (code == clear)
            {
                codeSize = minCodeSize + 1;
                next = clear + 2;
                oldCode = -1;
                continue;
            }

            if (code == eoi)
            {
                break;
            }

            if (oldCode == -1)
            {
                if (code >= clear)
                {
                    continue; // invalid, skip
                }

                output[outPos++] = suffix[code];
                first = (byte)code;
                oldCode = code;
                continue;
            }

            int inCode = code;
            int sp = 0;
            if (code >= next)
            {
                stack[sp++] = first;
                code = oldCode;
            }

            while (code >= clear && sp < 4096)
            {
                stack[sp++] = suffix[code];
                code = prefix[code];
            }

            first = suffix[code];
            stack[sp++] = first;
            while (sp > 0 && outPos < pixelCount)
            {
                output[outPos++] = stack[--sp];
            }

            if (next < 4096)
            {
                prefix[next] = (short)oldCode;
                suffix[next] = first;
                next++;
                if (next == (1 << codeSize) && codeSize < 12)
                {
                    codeSize++;
                }
            }

            oldCode = inCode;
        }

        return output;
    }

    private static byte[] Deinterlace(byte[] src, int w, int h)
    {
        byte[] dst = new byte[src.Length];
        int row = 0;
        foreach ((int start, int step) in new[] { (0, 8), (4, 8), (2, 4), (1, 2) })
        {
            for (int y = start; y < h; y += step)
            {
                Array.Copy(src, row * w, dst, y * w, w);
                row++;
            }
        }

        return dst;
    }
}

/// <summary>Encodes static or animated GIFs. Each frame gets its own optimised local palette.</summary>
public sealed class GifEncoder : IImageEncoder
{
    public IQuantizer? Quantizer { get; init; }

    /// <summary>Gets the loop count override. Null uses the image metadata (0 = forever).</summary>
    public ushort? RepeatCount { get; init; }

    public void Encode<TPixel>(Image<TPixel> image, Stream stream)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        IQuantizer quantizer = Quantizer ?? new OctreeQuantizer();
        int w = image.Width;
        int h = image.Height;

        stream.Write("GIF89a"u8);
        stream.WriteUInt16LittleEndian((ushort)w);
        stream.WriteUInt16LittleEndian((ushort)h);
        stream.WriteByte(0x70); // no global table, 8 bit color resolution
        stream.WriteByte(0);
        stream.WriteByte(0);

        if (image.Frames.Count > 1)
        {
            stream.WriteByte(0x21);
            stream.WriteByte(0xFF);
            stream.WriteByte(11);
            stream.Write("NETSCAPE2.0"u8);
            stream.WriteByte(3);
            stream.WriteByte(1);
            stream.WriteUInt16LittleEndian(RepeatCount ?? image.Metadata.GetGifMetadata().RepeatCount);
            stream.WriteByte(0);
        }

        foreach (ImageFrame<TPixel> frame in image.Frames)
        {
            IndexedImageFrame indexed = quantizer.Quantize(frame);
            GifFrameMetadata fm = frame.Metadata.GetGifMetadata();

            int paletteBits = 1;
            while ((1 << paletteBits) < indexed.Palette.Length)
            {
                paletteBits++;
            }

            // Graphic control extension
            bool transparent = indexed.TransparentIndex >= 0;
            GifDisposalMethod disposal = fm.DisposalMethod != GifDisposalMethod.Unspecified
                ? fm.DisposalMethod
                : transparent && image.Frames.Count > 1 ? GifDisposalMethod.RestoreToBackground : GifDisposalMethod.NotDispose;
            stream.WriteByte(0x21);
            stream.WriteByte(0xF9);
            stream.WriteByte(4);
            stream.WriteByte((byte)(((int)disposal << 2) | (transparent ? 1 : 0)));
            stream.WriteUInt16LittleEndian((ushort)Math.Clamp(fm.FrameDelay, 0, ushort.MaxValue));
            stream.WriteByte((byte)Math.Max(indexed.TransparentIndex, 0));
            stream.WriteByte(0);

            // Image descriptor with local color table
            stream.WriteByte(0x2C);
            stream.WriteUInt16LittleEndian(0);
            stream.WriteUInt16LittleEndian(0);
            stream.WriteUInt16LittleEndian((ushort)w);
            stream.WriteUInt16LittleEndian((ushort)h);
            stream.WriteByte((byte)(0x80 | (paletteBits - 1)));
            byte[] table = new byte[(1 << paletteBits) * 3];
            for (int i = 0; i < indexed.Palette.Length; i++)
            {
                table[i * 3] = indexed.Palette[i].R;
                table[(i * 3) + 1] = indexed.Palette[i].G;
                table[(i * 3) + 2] = indexed.Palette[i].B;
            }

            stream.Write(table);

            int minCodeSize = Math.Max(2, paletteBits);
            stream.WriteByte((byte)minCodeSize);
            byte[] lzw = LzwEncode(indexed.Indices, minCodeSize);
            for (int off = 0; off < lzw.Length; off += 255)
            {
                int len = Math.Min(255, lzw.Length - off);
                stream.WriteByte((byte)len);
                stream.Write(lzw, off, len);
            }

            stream.WriteByte(0);
        }

        stream.WriteByte(0x3B);
    }

    internal static byte[] LzwEncode(byte[] indices, int minCodeSize)
    {
        using var output = new MemoryStream();
        int clear = 1 << minCodeSize;
        int eoi = clear + 1;
        int codeSize = minCodeSize + 1;
        int next = clear + 2;
        var dict = new Dictionary<int, int>(4096);
        int bitBuf = 0, bitCount = 0;

        void Emit(int code)
        {
            bitBuf |= code << bitCount;
            bitCount += codeSize;
            while (bitCount >= 8)
            {
                output.WriteByte((byte)bitBuf);
                bitBuf >>= 8;
                bitCount -= 8;
            }
        }

        Emit(clear);
        if (indices.Length == 0)
        {
            Emit(eoi);
        }
        else
        {
            int prefix = indices[0];
            for (int i = 1; i < indices.Length; i++)
            {
                int k = indices[i];
                int key = (prefix << 8) | k;
                if (dict.TryGetValue(key, out int existing))
                {
                    prefix = existing;
                    continue;
                }

                Emit(prefix);
                if (next == (1 << codeSize) && codeSize < 12)
                {
                    // Decoder widens after it has seen the code that filled the table.
                    codeSize++;
                }

                if (next < 4096)
                {
                    dict[key] = next++;
                }
                else
                {
                    Emit(clear);
                    dict.Clear();
                    codeSize = minCodeSize + 1;
                    next = clear + 2;
                }

                prefix = k;
            }

            Emit(prefix);
            if (next == (1 << codeSize) && codeSize < 12)
            {
                codeSize++;
            }

            Emit(eoi);
        }

        if (bitCount > 0)
        {
            output.WriteByte((byte)bitBuf);
        }

        return output.ToArray();
    }
}
