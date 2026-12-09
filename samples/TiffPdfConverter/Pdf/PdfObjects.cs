using System.Text;

namespace TiffPdfConverter.Pdf;

/// <summary>PDF object model (only what the image extractor needs).</summary>
public abstract class PdfObject
{
}

public sealed class PdfNull : PdfObject
{
    public static readonly PdfNull Instance = new();
}

public sealed class PdfBool(bool value) : PdfObject
{
    public bool Value { get; } = value;
}

public sealed class PdfNumber(double value) : PdfObject
{
    public double Value { get; } = value;

    public int Int => (int)Value;
}

public sealed class PdfName(string value) : PdfObject
{
    public string Value { get; } = value;

    public override string ToString() => "/" + Value;
}

/// <summary>A bare keyword such as an operator in a content stream (<c>cm</c>, <c>Do</c>).</summary>
public sealed class PdfKeyword(string value) : PdfObject
{
    public string Value { get; } = value;

    public override string ToString() => Value;
}

public sealed class PdfString(byte[] bytes) : PdfObject
{
    public byte[] Bytes { get; } = bytes;

    public override string ToString() => Encoding.Latin1.GetString(Bytes);
}

public sealed class PdfRef(int num, int gen) : PdfObject
{
    public int Num { get; } = num;

    public int Gen { get; } = gen;
}

public sealed class PdfArray(List<PdfObject> items) : PdfObject
{
    public List<PdfObject> Items { get; } = items;

    public int Count => Items.Count;

    public PdfObject this[int i] => Items[i];
}

public sealed class PdfDict : PdfObject
{
    public Dictionary<string, PdfObject> Entries { get; } = new(StringComparer.Ordinal);

    public PdfObject? this[string key] => Entries.TryGetValue(key, out PdfObject? v) ? v : null;
}

public sealed class PdfStream(PdfDict dict, byte[] raw) : PdfObject
{
    public PdfDict Dict { get; } = dict;

    /// <summary>Gets the still-encoded stream bytes.</summary>
    public byte[] Raw { get; } = raw;
}
