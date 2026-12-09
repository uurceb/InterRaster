using System.IO.Compression;

namespace TiffPdfConverter.Pdf;

/// <summary>Stream filters (decompression). Image codec filters are reported, not decoded.</summary>
public static class PdfFilters
{
    private static readonly HashSet<string> ImageCodecs = new() { "DCTDecode", "DCT", "JPXDecode", "CCITTFaxDecode", "CCF", "JBIG2Decode" };

    /// <summary>
    /// Applies the stream's filter chain. Stops at the first image codec filter (e.g. DCTDecode) and
    /// returns its name in <paramref name="imageCodec"/> with the still-encoded bytes.
    /// </summary>
    public static byte[] Decode(PdfDocument doc, PdfStream stream, out string? imageCodec) =>
        Decode(doc, stream, out imageCodec, out _);

    /// <inheritdoc cref="Decode(PdfDocument, PdfStream, out string?)"/>
    public static byte[] Decode(PdfDocument doc, PdfStream stream, out string? imageCodec, out PdfDict? codecParms)
    {
        imageCodec = null;
        codecParms = null;
        PdfObject? f = doc.Resolve(stream.Dict["Filter"] ?? stream.Dict["F"]);
        PdfObject? p = doc.Resolve(stream.Dict["DecodeParms"] ?? stream.Dict["DP"]);

        var filters = new List<string>();
        var parms = new List<PdfDict?>();
        if (f is PdfName single)
        {
            filters.Add(single.Value);
            parms.Add(p as PdfDict);
        }
        else if (f is PdfArray arr)
        {
            for (int i = 0; i < arr.Count; i++)
            {
                filters.Add(doc.Resolve(arr[i]) is PdfName n ? n.Value : string.Empty);
                parms.Add(p is PdfArray pa && i < pa.Count ? doc.Resolve(pa[i]) as PdfDict : null);
            }
        }

        byte[] buf = stream.Raw;
        for (int i = 0; i < filters.Count; i++)
        {
            string name = filters[i];
            if (ImageCodecs.Contains(name))
            {
                imageCodec = name;
                codecParms = parms[i];
                return buf;
            }

            buf = name switch
            {
                "FlateDecode" or "Fl" => Predict(doc, Inflate(buf), parms[i]),
                "LZWDecode" or "LZW" => Predict(doc, Lzw(buf, (int)(parms[i] is { } d ? doc.GetNumber(d, "EarlyChange") ?? 1 : 1)), parms[i]),
                "ASCIIHexDecode" or "AHx" => AsciiHex(buf),
                "ASCII85Decode" or "A85" => Ascii85(buf),
                "RunLengthDecode" or "RL" => RunLength(buf),
                "Crypt" => buf,
                _ => throw new NotSupportedException($"PDF filter /{name} is not supported."),
            };
        }

        return buf;
    }

    public static byte[] Inflate(byte[] input)
    {
        using var output = new MemoryStream();
        try
        {
            // zlib wrapper (normal case)
            using var z = new ZLibStream(new MemoryStream(input), CompressionMode.Decompress);
            z.CopyTo(output);
        }
        catch (InvalidDataException)
        {
            // Some writers emit raw deflate or truncated streams: keep what decodes.
            if (output.Length == 0 && input.Length > 2)
            {
                try
                {
                    using var raw = new DeflateStream(new MemoryStream(input, 2, input.Length - 2), CompressionMode.Decompress);
                    raw.CopyTo(output);
                }
                catch (InvalidDataException)
                {
                }
            }
        }

        return output.ToArray();
    }

    /// <summary>Undoes TIFF (2) or PNG (10-15) predictors described by /DecodeParms.</summary>
    private static byte[] Predict(PdfDocument doc, byte[] data, PdfDict? parms)
    {
        int predictor = parms is null ? 1 : (int)(doc.GetNumber(parms, "Predictor") ?? 1);
        if (predictor <= 1)
        {
            return data;
        }

        int colors = (int)(doc.GetNumber(parms!, "Colors") ?? 1);
        int bpc = (int)(doc.GetNumber(parms!, "BitsPerComponent") ?? 8);
        int columns = (int)(doc.GetNumber(parms!, "Columns") ?? 1);
        int bpp = Math.Max(1, colors * bpc / 8);
        int rowLen = ((colors * bpc * columns) + 7) / 8;

        if (predictor == 2)
        {
            if (bpc == 8)
            {
                for (int row = 0; row + rowLen <= data.Length; row += rowLen)
                {
                    for (int i = bpp; i < rowLen; i++)
                    {
                        data[row + i] += data[row + i - bpp];
                    }
                }
            }

            return data;
        }

        // PNG predictors: every row starts with its own filter type byte.
        int rows = data.Length / (rowLen + 1);
        byte[] outBuf = new byte[rows * rowLen];
        byte[] prev = new byte[rowLen];
        for (int r = 0; r < rows; r++)
        {
            int src = r * (rowLen + 1);
            int type = data[src];
            Span<byte> cur = outBuf.AsSpan(r * rowLen, rowLen);
            data.AsSpan(src + 1, rowLen).CopyTo(cur);
            for (int i = 0; i < rowLen; i++)
            {
                int a = i >= bpp ? cur[i - bpp] : 0;
                int b = prev[i];
                int c = i >= bpp ? prev[i - bpp] : 0;
                cur[i] += type switch
                {
                    1 => (byte)a,
                    2 => (byte)b,
                    3 => (byte)((a + b) >> 1),
                    4 => Paeth(a, b, c),
                    _ => 0,
                };
            }

            cur.CopyTo(prev);
        }

        return outBuf;
    }

    private static byte Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
    }

    private static byte[] Lzw(byte[] input, int earlyChange)
    {
        var output = new List<byte>(input.Length * 3);
        var table = new List<byte[]>(4096);
        void Reset()
        {
            table.Clear();
            for (int i = 0; i < 256; i++)
            {
                table.Add(new[] { (byte)i });
            }

            table.Add(Array.Empty<byte>()); // 256 clear
            table.Add(Array.Empty<byte>()); // 257 EOD
        }

        Reset();
        int codeLen = 9, bitPos = 0;
        byte[]? prev = null;
        while (bitPos + codeLen <= input.Length * 8)
        {
            int code = 0;
            for (int k = 0; k < codeLen; k++, bitPos++)
            {
                code = (code << 1) | ((input[bitPos >> 3] >> (7 - (bitPos & 7))) & 1);
            }

            if (code == 256)
            {
                Reset();
                codeLen = 9;
                prev = null;
                continue;
            }

            if (code == 257)
            {
                break;
            }

            byte[] entry;
            if (code < table.Count)
            {
                entry = table[code];
                if (prev is not null)
                {
                    table.Add([.. prev, entry[0]]);
                }
            }
            else if (prev is not null)
            {
                entry = [.. prev, prev[0]];
                table.Add(entry);
            }
            else
            {
                break;
            }

            output.AddRange(entry);
            prev = entry;
            int limit = (1 << codeLen) - earlyChange;
            if (table.Count >= limit && codeLen < 12)
            {
                codeLen++;
            }
        }

        return output.ToArray();
    }

    private static byte[] AsciiHex(byte[] input)
    {
        var output = new List<byte>(input.Length / 2);
        int hi = -1;
        foreach (byte b in input)
        {
            if (b == '>')
            {
                break;
            }

            if (!PdfLexer.IsHex(b))
            {
                continue;
            }

            if (hi < 0)
            {
                hi = PdfLexer.HexVal(b);
            }
            else
            {
                output.Add((byte)((hi << 4) | PdfLexer.HexVal(b)));
                hi = -1;
            }
        }

        if (hi >= 0)
        {
            output.Add((byte)(hi << 4));
        }

        return output.ToArray();
    }

    private static byte[] Ascii85(byte[] input)
    {
        var output = new List<byte>(input.Length);
        uint tuple = 0;
        int count = 0;
        int start = input.AsSpan().IndexOf("<~"u8) is int s and >= 0 ? s + 2 : 0;
        for (int i = start; i < input.Length; i++)
        {
            byte b = input[i];
            if (b == '~')
            {
                break;
            }

            if (b == 'z' && count == 0)
            {
                output.AddRange(new byte[4]);
                continue;
            }

            if (b < '!' || b > 'u')
            {
                continue;
            }

            tuple = (tuple * 85) + (uint)(b - '!');
            if (++count == 5)
            {
                output.Add((byte)(tuple >> 24));
                output.Add((byte)(tuple >> 16));
                output.Add((byte)(tuple >> 8));
                output.Add((byte)tuple);
                tuple = 0;
                count = 0;
            }
        }

        if (count > 1)
        {
            for (int k = count; k < 5; k++)
            {
                tuple = (tuple * 85) + 84;
            }

            for (int k = 0; k < count - 1; k++)
            {
                output.Add((byte)(tuple >> (24 - (k * 8))));
            }
        }

        return output.ToArray();
    }

    private static byte[] RunLength(byte[] input)
    {
        var output = new List<byte>(input.Length * 2);
        int i = 0;
        while (i < input.Length)
        {
            int len = input[i++];
            if (len == 128)
            {
                break;
            }

            if (len < 128)
            {
                int n = Math.Min(len + 1, input.Length - i);
                output.AddRange(input.AsSpan(i, n).ToArray());
                i += n;
            }
            else if (i < input.Length)
            {
                byte v = input[i++];
                for (int k = 0; k < 257 - len; k++)
                {
                    output.Add(v);
                }
            }
        }

        return output.ToArray();
    }
}
