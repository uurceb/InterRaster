using System.Globalization;
using System.Text;

namespace TiffPdfConverter.Pdf;

/// <summary>
/// A small, forgiving PDF parser. Instead of trusting the cross reference table it scans the file for
/// <c>N G obj</c> headers (later definitions win, so incremental updates work) and also unpacks
/// compressed object streams (<c>/Type /ObjStm</c>, PDF 1.5+).
/// </summary>
public sealed class PdfDocument
{
    private readonly byte[] data;
    private readonly Dictionary<int, long> offsets = new();
    private readonly Dictionary<int, (int Stream, int Index)> compressed = new();
    private readonly Dictionary<int, PdfObject> cache = new();
    private readonly Dictionary<int, Dictionary<int, PdfObject>> objStmCache = new();
    private readonly HashSet<int> resolving = new();

    private PdfDocument(byte[] data)
    {
        this.data = data;
        if (data.Length < 8 || Encoding.ASCII.GetString(data, 0, Math.Min(1024, data.Length)).IndexOf("%PDF-", StringComparison.Ordinal) < 0)
        {
            throw new InvalidDataException("Not a PDF file (missing %PDF- header).");
        }

        ScanObjects();
        IndexObjectStreams();
        Trailer = FindTrailer();
        if (Trailer["Encrypt"] is not null)
        {
            throw new NotSupportedException("Encrypted PDFs are not supported.");
        }

        Catalog = Resolve(Trailer["Root"]) as PdfDict ?? FindCatalog()
            ?? throw new InvalidDataException("PDF catalog (/Root) not found.");
    }

    public PdfDict Trailer { get; }

    public PdfDict Catalog { get; }

    public static PdfDocument Open(string path) => new(File.ReadAllBytes(path));

    public static PdfDocument Open(byte[] data) => new(data);

    /// <summary>Follows indirect references until a direct object is reached.</summary>
    public PdfObject? Resolve(PdfObject? obj)
    {
        for (int guard = 0; obj is PdfRef r && guard < 32; guard++)
        {
            obj = GetObject(r.Num);
        }

        return obj;
    }

    public PdfObject? GetObject(int num)
    {
        if (cache.TryGetValue(num, out PdfObject? hit))
        {
            return hit;
        }

        if (!resolving.Add(num))
        {
            return null; // reference cycle, e.g. a stream /Length that points to itself
        }

        try
        {
            PdfObject? result = null;
            if (offsets.TryGetValue(num, out long off))
            {
                var lexer = new PdfLexer(data, (int)off, this);
                lexer.ReadToken(); // num
                lexer.ReadToken(); // gen
                lexer.ReadToken(); // obj
                result = lexer.ReadObject(allowStream: true);
            }
            else if (compressed.TryGetValue(num, out var loc))
            {
                result = GetFromObjectStream(loc.Stream, num);
            }

            if (result is not null)
            {
                cache[num] = result;
            }

            return result;
        }
        finally
        {
            resolving.Remove(num);
        }
    }

    public PdfDict? GetDict(PdfDict dict, string key) => Resolve(dict[key]) switch
    {
        PdfDict d => d,
        PdfStream s => s.Dict,
        _ => null,
    };

    public double? GetNumber(PdfDict dict, string key) => Resolve(dict[key]) is PdfNumber n ? n.Value : null;

    public string? GetName(PdfDict dict, string key) => Resolve(dict[key]) is PdfName n ? n.Value : null;

    /// <summary>Returns every page dictionary in document order, with inherited attributes.</summary>
    public List<PdfPage> GetPages()
    {
        var pages = new List<PdfPage>();
        var visited = new HashSet<PdfDict>();
        if (GetDict(Catalog, "Pages") is { } root)
        {
            Walk(root, null, null, 0, pages, visited);
        }

        return pages;
    }

    private void Walk(PdfDict node, PdfDict? resources, PdfArray? mediaBox, int rotate, List<PdfPage> pages, HashSet<PdfDict> visited)
    {
        if (!visited.Add(node))
        {
            return;
        }

        resources = GetDict(node, "Resources") ?? resources;
        mediaBox = Resolve(node["MediaBox"]) as PdfArray ?? mediaBox;
        rotate = GetNumber(node, "Rotate") is { } r ? (int)r : rotate;

        if (Resolve(node["Kids"]) is PdfArray kids)
        {
            foreach (PdfObject kid in kids.Items)
            {
                if (Resolve(kid) is PdfDict child)
                {
                    Walk(child, resources, mediaBox, rotate, pages, visited);
                }
            }
        }
        else
        {
            double[] box = mediaBox is { Count: 4 }
                ? mediaBox.Items.Select(i => Resolve(i) is PdfNumber n ? n.Value : 0).ToArray()
                : new double[] { 0, 0, 612, 792 }; // US Letter default
            pages.Add(new PdfPage(node, resources, box, ((rotate % 360) + 360) % 360));
        }
    }

    private void ScanObjects()
    {
        // Looks for "<digits> <digits> obj" at line starts or after whitespace.
        for (int i = 0; i < data.Length - 4; i++)
        {
            if (data[i] != (byte)'o' || data[i + 1] != (byte)'b' || data[i + 2] != (byte)'j')
            {
                continue;
            }

            int p = i - 1;
            if (p < 0 || !PdfLexer.IsWhite(data[p]))
            {
                continue;
            }

            while (p >= 0 && PdfLexer.IsWhite(data[p]))
            {
                p--;
            }

            int genEnd = p;
            while (p >= 0 && char.IsAsciiDigit((char)data[p]))
            {
                p--;
            }

            if (p == genEnd || p < 0 || !PdfLexer.IsWhite(data[p]))
            {
                continue;
            }

            while (p >= 0 && PdfLexer.IsWhite(data[p]))
            {
                p--;
            }

            int numEnd = p;
            while (p >= 0 && char.IsAsciiDigit((char)data[p]))
            {
                p--;
            }

            if (p == numEnd || (p >= 0 && !PdfLexer.IsWhite(data[p]) && !PdfLexer.IsDelimiter(data[p])))
            {
                continue;
            }

            if (int.TryParse(Encoding.ASCII.GetString(data, p + 1, numEnd - p), NumberStyles.None, CultureInfo.InvariantCulture, out int num))
            {
                offsets[num] = p + 1; // last definition wins (incremental updates)
            }
        }
    }

    private void IndexObjectStreams()
    {
        foreach (int num in offsets.Keys.ToList())
        {
            if (GetObject(num) is PdfStream s && GetName(s.Dict, "Type") == "ObjStm")
            {
                byte[] content = PdfFilters.Decode(this, s, out _);
                int n = (int)(GetNumber(s.Dict, "N") ?? 0);
                var lexer = new PdfLexer(content, 0, this);
                for (int i = 0; i < n; i++)
                {
                    if (lexer.ReadObject(false) is PdfNumber objNum && lexer.ReadObject(false) is PdfNumber)
                    {
                        // A plain "N G obj" in the file body takes precedence over a compressed copy.
                        if (!offsets.ContainsKey(objNum.Int))
                        {
                            compressed[objNum.Int] = (num, i);
                        }
                    }
                }
            }
        }
    }

    private PdfObject? GetFromObjectStream(int streamNum, int objNum)
    {
        if (!objStmCache.TryGetValue(streamNum, out var objects))
        {
            objects = new Dictionary<int, PdfObject>();
            objStmCache[streamNum] = objects;
            if (GetObject(streamNum) is PdfStream s)
            {
                byte[] content = PdfFilters.Decode(this, s, out _);
                int n = (int)(GetNumber(s.Dict, "N") ?? 0);
                int first = (int)(GetNumber(s.Dict, "First") ?? 0);
                var header = new PdfLexer(content, 0, this);
                var entries = new List<(int Num, int Offset)>();
                for (int i = 0; i < n; i++)
                {
                    if (header.ReadObject(false) is PdfNumber a && header.ReadObject(false) is PdfNumber b)
                    {
                        entries.Add((a.Int, b.Int));
                    }
                }

                foreach ((int num, int offset) in entries)
                {
                    var lexer = new PdfLexer(content, first + offset, this);
                    objects[num] = lexer.ReadObject(false);
                }
            }
        }

        return objects.TryGetValue(objNum, out PdfObject? o) ? o : null;
    }

    private PdfDict FindTrailer()
    {
        // Classic trailer: use the last one that names a /Root.
        string text = Encoding.Latin1.GetString(data);
        int idx = text.Length;
        while ((idx = text.LastIndexOf("trailer", idx - 1, StringComparison.Ordinal)) >= 0)
        {
            var lexer = new PdfLexer(data, idx + 7, this);
            if (lexer.ReadObject(false) is PdfDict d && d["Root"] is not null)
            {
                return d;
            }

            if (idx == 0)
            {
                break;
            }
        }

        // PDF 1.5 cross reference stream: its dictionary doubles as the trailer.
        foreach (int num in offsets.Keys.OrderByDescending(k => offsets[k]))
        {
            if (GetObject(num) is PdfStream s && GetName(s.Dict, "Type") == "XRef" && s.Dict["Root"] is not null)
            {
                return s.Dict;
            }
        }

        return new PdfDict();
    }

    private PdfDict? FindCatalog()
    {
        foreach (int num in offsets.Keys.Concat(compressed.Keys))
        {
            if (GetObject(num) is PdfDict d && GetName(d, "Type") == "Catalog")
            {
                return d;
            }
        }

        return null;
    }
}

public sealed record PdfPage(PdfDict Dict, PdfDict? Resources, double[] MediaBox, int Rotate)
{
    public double WidthPt => Math.Abs(MediaBox[2] - MediaBox[0]);

    public double HeightPt => Math.Abs(MediaBox[3] - MediaBox[1]);
}

/// <summary>Tokenizer + object parser for PDF syntax.</summary>
internal sealed class PdfLexer
{
    private readonly byte[] d;
    private readonly PdfDocument? doc;
    private int pos;

    public PdfLexer(byte[] data, int position, PdfDocument? doc)
    {
        d = data;
        pos = position;
        this.doc = doc;
    }

    public static bool IsWhite(byte b) => b is 0 or 9 or 10 or 12 or 13 or 32;

    public static bool IsDelimiter(byte b) => b is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';

    public string? ReadToken()
    {
        SkipWhite();
        if (pos >= d.Length)
        {
            return null;
        }

        int start = pos;
        while (pos < d.Length && !IsWhite(d[pos]) && !IsDelimiter(d[pos]))
        {
            pos++;
        }

        if (pos == start)
        {
            pos++; // single delimiter
        }

        return Encoding.Latin1.GetString(d, start, pos - start);
    }

    public bool AtEnd
    {
        get
        {
            SkipWhite();
            return pos >= d.Length;
        }
    }

    /// <summary>Skips inline image data (after the ID operator) up to the EI keyword.</summary>
    public void SkipInlineImage()
    {
        while (pos + 2 < d.Length && !(IsWhite(d[pos]) && d[pos + 1] == 'E' && d[pos + 2] == 'I' && (pos + 3 >= d.Length || IsWhite(d[pos + 3]))))
        {
            pos++;
        }

        pos += 3;
    }

    public PdfObject ReadObject(bool allowStream)
    {
        SkipWhite();
        if (pos >= d.Length)
        {
            return PdfNull.Instance;
        }

        byte c = d[pos];
        switch (c)
        {
            case (byte)'/':
                return ReadName();
            case (byte)'(':
                return ReadLiteralString();
            case (byte)'[':
            {
                pos++;
                var items = new List<PdfObject>();
                while (true)
                {
                    SkipWhite();
                    if (pos >= d.Length)
                    {
                        break;
                    }

                    if (d[pos] == ']')
                    {
                        pos++;
                        break;
                    }

                    items.Add(ReadValue());
                }

                return new PdfArray(items);
            }

            case (byte)'<' when pos + 1 < d.Length && d[pos + 1] == '<':
            {
                pos += 2;
                var dict = new PdfDict();
                while (true)
                {
                    SkipWhite();
                    if (pos >= d.Length)
                    {
                        break;
                    }

                    if (d[pos] == '>' && pos + 1 < d.Length && d[pos + 1] == '>')
                    {
                        pos += 2;
                        break;
                    }

                    if (d[pos] != '/')
                    {
                        ReadToken(); // garbage, skip it
                        continue;
                    }

                    string key = ReadName().Value;
                    dict.Entries[key] = ReadValue();
                }

                return allowStream && TryReadStream(dict) is { } stream ? stream : dict;
            }

            case (byte)'<':
                return ReadHexString();
        }

        string? tok = ReadToken();
        return tok switch
        {
            null => PdfNull.Instance,
            "true" => new PdfBool(true),
            "false" => new PdfBool(false),
            "null" => PdfNull.Instance,
            _ when double.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) => new PdfNumber(v),
            _ => new PdfKeyword(tok),
        };
    }

    /// <summary>Reads a value inside an array/dict, folding "n g R" into a reference.</summary>
    private PdfObject ReadValue()
    {
        PdfObject o = ReadObject(false);
        if (o is PdfNumber n && n.Value == Math.Floor(n.Value) && n.Value >= 0)
        {
            int save = pos;
            if (ReadToken() is { } genTok && int.TryParse(genTok, NumberStyles.None, CultureInfo.InvariantCulture, out int gen)
                && ReadToken() == "R")
            {
                return new PdfRef(n.Int, gen);
            }

            pos = save;
        }

        return o;
    }

    private PdfStream? TryReadStream(PdfDict dict)
    {
        int save = pos;
        SkipWhite();
        if (ReadToken() != "stream")
        {
            pos = save;
            return null;
        }

        // "stream" is followed by CRLF or LF.
        if (pos < d.Length && d[pos] == '\r')
        {
            pos++;
        }

        if (pos < d.Length && d[pos] == '\n')
        {
            pos++;
        }

        int start = pos;
        int length = doc?.Resolve(dict["Length"]) is PdfNumber n ? n.Int : -1;
        bool lengthOk = length >= 0 && start + length <= d.Length && LooksLikeEndStream(start + length);
        if (!lengthOk)
        {
            // Broken or unresolvable /Length: search for the endstream keyword instead.
            int e = IndexOf(d, "endstream"u8, start);
            length = (e < 0 ? d.Length : e) - start;
            while (length > 0 && d[start + length - 1] is (byte)'\n' or (byte)'\r')
            {
                length--;
            }
        }

        pos = start + length;
        return new PdfStream(dict, d.AsSpan(start, length).ToArray());
    }

    private bool LooksLikeEndStream(int p)
    {
        while (p < d.Length && IsWhite(d[p]))
        {
            p++;
        }

        return d.AsSpan(p).StartsWith("endstream"u8);
    }

    private static int IndexOf(byte[] hay, ReadOnlySpan<byte> needle, int from)
    {
        int i = hay.AsSpan(from).IndexOf(needle);
        return i < 0 ? -1 : from + i;
    }

    private PdfName ReadName()
    {
        pos++; // '/'
        var sb = new StringBuilder();
        while (pos < d.Length && !IsWhite(d[pos]) && !IsDelimiter(d[pos]))
        {
            if (d[pos] == '#' && pos + 2 < d.Length && IsHex(d[pos + 1]) && IsHex(d[pos + 2]))
            {
                sb.Append((char)((HexVal(d[pos + 1]) << 4) | HexVal(d[pos + 2])));
                pos += 3;
            }
            else
            {
                sb.Append((char)d[pos++]);
            }
        }

        return new PdfName(sb.ToString());
    }

    private PdfString ReadLiteralString()
    {
        pos++; // '('
        var bytes = new List<byte>();
        int depth = 1;
        while (pos < d.Length)
        {
            byte b = d[pos++];
            if (b == '\\' && pos < d.Length)
            {
                byte e = d[pos++];
                switch (e)
                {
                    case (byte)'n': bytes.Add(10); break;
                    case (byte)'r': bytes.Add(13); break;
                    case (byte)'t': bytes.Add(9); break;
                    case (byte)'b': bytes.Add(8); break;
                    case (byte)'f': bytes.Add(12); break;
                    case (byte)'\r':
                        if (pos < d.Length && d[pos] == '\n')
                        {
                            pos++;
                        }

                        break;
                    case (byte)'\n': break;
                    case >= (byte)'0' and <= (byte)'7':
                    {
                        int v = e - '0';
                        for (int k = 0; k < 2 && pos < d.Length && d[pos] is >= (byte)'0' and <= (byte)'7'; k++)
                        {
                            v = (v * 8) + (d[pos++] - '0');
                        }

                        bytes.Add((byte)v);
                        break;
                    }

                    default: bytes.Add(e); break;
                }
            }
            else if (b == '(')
            {
                depth++;
                bytes.Add(b);
            }
            else if (b == ')')
            {
                if (--depth == 0)
                {
                    break;
                }

                bytes.Add(b);
            }
            else
            {
                bytes.Add(b);
            }
        }

        return new PdfString(bytes.ToArray());
    }

    private PdfString ReadHexString()
    {
        pos++; // '<'
        var bytes = new List<byte>();
        int hi = -1;
        while (pos < d.Length && d[pos] != '>')
        {
            byte b = d[pos++];
            if (!IsHex(b))
            {
                continue;
            }

            if (hi < 0)
            {
                hi = HexVal(b);
            }
            else
            {
                bytes.Add((byte)((hi << 4) | HexVal(b)));
                hi = -1;
            }
        }

        if (hi >= 0)
        {
            bytes.Add((byte)(hi << 4));
        }

        pos++; // '>'
        return new PdfString(bytes.ToArray());
    }

    private void SkipWhite()
    {
        while (pos < d.Length)
        {
            if (IsWhite(d[pos]))
            {
                pos++;
            }
            else if (d[pos] == '%')
            {
                while (pos < d.Length && d[pos] is not (byte)'\n' and not (byte)'\r')
                {
                    pos++;
                }
            }
            else
            {
                break;
            }
        }
    }

    internal static bool IsHex(byte b) => b is (>= (byte)'0' and <= (byte)'9') or (>= (byte)'a' and <= (byte)'f') or (>= (byte)'A' and <= (byte)'F');

    internal static int HexVal(byte b) => b <= '9' ? b - '0' : (b | 0x20) - 'a' + 10;
}
