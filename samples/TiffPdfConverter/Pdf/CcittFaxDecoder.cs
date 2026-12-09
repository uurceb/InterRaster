namespace TiffPdfConverter.Pdf;

/// <summary>
/// CCITT T.4 (Group 3, 1D and 2D) and T.6 (Group 4) fax decoder for <c>/CCITTFaxDecode</c>.
/// Produces 1 bit per pixel rows in PDF sample order (with <c>BlackIs1=false</c>: 0 = black).
/// </summary>
public static class CcittFaxDecoder
{
    private const int Eol = -2;
    private const int Invalid = -1;

    private static readonly Dictionary<int, int> WhiteCodes = BuildTable(WhiteTerminating(), WhiteMakeup(), ExtendedMakeup());
    private static readonly Dictionary<int, int> BlackCodes = BuildTable(BlackTerminating(), BlackMakeup(), ExtendedMakeup());

    public static byte[] Decode(byte[] data, int k, int columns, int rows, bool blackIs1, bool byteAlign)
    {
        int stride = (columns + 7) / 8;
        var output = new List<byte[]>();
        var reader = new BitReader(data);
        int[] refLine = { columns, columns }; // all white reference line
        int maxRows = rows > 0 ? rows : int.MaxValue;

        while (output.Count < maxRows && !reader.End)
        {
            if (byteAlign && k >= 0)
            {
                reader.AlignToByte();
            }

            int eols = SkipEols(reader);
            if ((k < 0 && eols > 0) || eols > 1)
            {
                break; // EOFB (Group 4) or RTC (Group 3): end of data
            }

            bool twoD = k < 0;
            if (k > 0)
            {
                twoD = reader.ReadBit() == 0; // tag bit: 1 = 1D line, 0 = 2D line
            }

            if (byteAlign && k < 0)
            {
                // Group 4 with EncodedByteAlign: each row starts on a byte boundary.
                if (output.Count > 0)
                {
                    reader.AlignToByte();
                }
            }

            List<int>? changes = twoD ? Decode2D(reader, refLine, columns) : Decode1D(reader, columns);
            if (changes is null)
            {
                break; // corrupt data or end of data
            }

            output.Add(ToRow(changes, columns, stride, blackIs1));
            changes.Add(columns);
            changes.Add(columns);
            refLine = changes.ToArray();
        }

        byte[] result = new byte[output.Count * stride];
        for (int i = 0; i < output.Count; i++)
        {
            output[i].CopyTo(result, i * stride);
        }

        return result;
    }

    /// <summary>Decodes alternating white/black runs (modified Huffman). Returns color change positions.</summary>
    private static List<int>? Decode1D(BitReader reader, int columns)
    {
        var changes = new List<int>();
        int a0 = 0;
        bool white = true;
        while (a0 < columns)
        {
            int run = ReadRun(reader, white);
            if (run < 0)
            {
                return changes.Count > 0 || a0 > 0 ? Finish(changes, columns) : null;
            }

            a0 = Math.Min(columns, a0 + run);
            changes.Add(a0);
            white = !white;
        }

        return Finish(changes, columns);
    }

    private static List<int>? Decode2D(BitReader reader, int[] refLine, int columns)
    {
        var changes = new List<int>();
        int a0 = -1;
        bool white = true;
        while (a0 < columns)
        {
            // b1: first changing element on the reference line right of a0 with the opposite color of a0.
            int i = 0;
            int start = Math.Max(a0, -1);
            while (i < refLine.Length && (refLine[i] <= start || (i % 2 == 0) != white))
            {
                i++;
            }

            int b1 = i < refLine.Length ? refLine[i] : columns;
            int b2 = i + 1 < refLine.Length ? refLine[i + 1] : columns;

            int mode = ReadMode(reader);
            switch (mode)
            {
                case 0: // pass
                    a0 = b2;
                    break;
                case 1: // horizontal
                {
                    int r1 = ReadRun(reader, white);
                    int r2 = ReadRun(reader, !white);
                    if (r1 < 0 || r2 < 0)
                    {
                        return null;
                    }

                    int a1 = Math.Max(a0, 0) + r1;
                    int a2 = a1 + r2;
                    changes.Add(Math.Min(a1, columns));
                    changes.Add(Math.Min(a2, columns));
                    a0 = a2;
                    break;
                }

                case >= 2 and <= 8: // vertical: V0, VR1..3, VL1..3
                {
                    int delta = mode switch { 2 => 0, 3 => 1, 4 => 2, 5 => 3, 6 => -1, 7 => -2, _ => -3 };
                    int a1 = Math.Clamp(b1 + delta, 0, columns);
                    changes.Add(a1);
                    a0 = a1;
                    white = !white;
                    break;
                }

                default:
                    return changes.Count > 0 ? Finish(changes, columns) : null;
            }
        }

        return Finish(changes, columns);
    }

    private static List<int> Finish(List<int> changes, int columns)
    {
        // Clamp and drop trailing changes at the right edge.
        while (changes.Count > 0 && changes[^1] >= columns)
        {
            changes.RemoveAt(changes.Count - 1);
        }

        return changes;
    }

    private static byte[] ToRow(List<int> changes, int columns, int stride, bool blackIs1)
    {
        byte[] row = new byte[stride];
        bool black = false;
        int x = 0;
        foreach (int c in changes.Append(columns))
        {
            int end = Math.Min(c, columns);
            if (black == blackIs1)
            {
                // These pixels must be 1 bits: black when BlackIs1, white otherwise.
                for (int p = x; p < end; p++)
                {
                    row[p >> 3] |= (byte)(0x80 >> (p & 7));
                }
            }

            x = Math.Max(x, end);
            black = !black;
        }

        return row;
    }

    private static int SkipEols(BitReader reader)
    {
        // An EOL is eleven or more 0 bits (fill) followed by a 1.
        int count = 0;
        int zeros;
        while ((zeros = reader.CountZeros()) >= 11)
        {
            reader.Skip(zeros + 1);
            count++;
        }

        return count;
    }

    /// <summary>Reads a run length: makeup codes followed by one terminating code.</summary>
    private static int ReadRun(BitReader reader, bool white)
    {
        Dictionary<int, int> table = white ? WhiteCodes : BlackCodes;
        int total = 0;
        while (true)
        {
            int run = ReadCode(reader, table);
            if (run < 0)
            {
                return Invalid;
            }

            total += run;
            if (run < 64)
            {
                return total;
            }
        }
    }

    private static int ReadCode(BitReader reader, Dictionary<int, int> table)
    {
        int code = 0;
        for (int len = 1; len <= 13; len++)
        {
            int bit = reader.ReadBit();
            if (bit < 0)
            {
                return Invalid;
            }

            code = (code << 1) | bit;
            if (len >= 2 && table.TryGetValue((len << 16) | code, out int run))
            {
                return run;
            }
        }

        return Invalid;
    }

    /// <summary>0 pass, 1 horizontal, 2 V0, 3-5 VR1-3, 6-8 VL1-3, -1 invalid/EOL.</summary>
    private static int ReadMode(BitReader reader)
    {
        int code = 0;
        for (int len = 1; len <= 7; len++)
        {
            int bit = reader.ReadBit();
            if (bit < 0)
            {
                return Invalid;
            }

            code = (code << 1) | bit;
            switch (len, code)
            {
                case (1, 0b1): return 2;
                case (3, 0b011): return 3;
                case (3, 0b010): return 6;
                case (3, 0b001): return 1;
                case (4, 0b0001): return 0;
                case (6, 0b000011): return 4;
                case (6, 0b000010): return 7;
                case (7, 0b0000011): return 5;
                case (7, 0b0000010): return 8;
            }
        }

        return Eol;
    }

    private static Dictionary<int, int> BuildTable(params (string Code, int Run)[][] groups)
    {
        var table = new Dictionary<int, int>();
        foreach ((string code, int run) in groups.SelectMany(g => g))
        {
            table[(code.Length << 16) | Convert.ToInt32(code, 2)] = run;
        }

        return table;
    }

    private static (string, int)[] Indexed(string[] codes, int first, int step) =>
        codes.Select((c, i) => (c, first + (i * step))).ToArray();

    private static (string, int)[] WhiteTerminating() => Indexed(new[]
    {
        "00110101", "000111", "0111", "1000", "1011", "1100", "1110", "1111", "10011", "10100", "00111", "01000",
        "001000", "000011", "110100", "110101", "101010", "101011", "0100111", "0001100", "0001000", "0010111",
        "0000011", "0000100", "0101000", "0101011", "0010011", "0100100", "0011000", "00000010", "00000011",
        "00011010", "00011011", "00010010", "00010011", "00010100", "00010101", "00010110", "00010111", "00101000",
        "00101001", "00101010", "00101011", "00101100", "00101101", "00000100", "00000101", "00001010", "00001011",
        "01010010", "01010011", "01010100", "01010101", "00100100", "00100101", "01011000", "01011001", "01011010",
        "01011011", "01001010", "01001011", "00110010", "00110011", "00110100",
    }, 0, 1);

    private static (string, int)[] WhiteMakeup() => Indexed(new[]
    {
        "11011", "10010", "010111", "0110111", "00110110", "00110111", "01100100", "01100101", "01101000",
        "01100111", "011001100", "011001101", "011010010", "011010011", "011010100", "011010101", "011010110",
        "011010111", "011011000", "011011001", "011011010", "011011011", "010011000", "010011001", "010011010",
        "011000", "010011011",
    }, 64, 64);

    private static (string, int)[] BlackTerminating() => Indexed(new[]
    {
        "0000110111", "010", "11", "10", "011", "0011", "0010", "00011", "000101", "000100", "0000100", "0000101",
        "0000111", "00000100", "00000111", "000011000", "0000010111", "0000011000", "0000001000", "00001100111",
        "00001101000", "00001101100", "00000110111", "00000101000", "00000010111", "00000011000", "000011001010",
        "000011001011", "000011001100", "000011001101", "000001101000", "000001101001", "000001101010",
        "000001101011", "000011010010", "000011010011", "000011010100", "000011010101", "000011010110",
        "000011010111", "000001101100", "000001101101", "000011011010", "000011011011", "000001010100",
        "000001010101", "000001010110", "000001010111", "000001100100", "000001100101", "000001010010",
        "000001010011", "000000100100", "000000110111", "000000111000", "000000100111", "000000101000",
        "000001011000", "000001011001", "000000101011", "000000101100", "000001011010", "000001100110",
        "000001100111",
    }, 0, 1);

    private static (string, int)[] BlackMakeup() => Indexed(new[]
    {
        "0000001111", "000011001000", "000011001001", "000001011011", "000000110011", "000000110100",
        "000000110101", "0000001101100", "0000001101101", "0000001001010", "0000001001011", "0000001001100",
        "0000001001101", "0000001110010", "0000001110011", "0000001110100", "0000001110101", "0000001110110",
        "0000001110111", "0000001010010", "0000001010011", "0000001010100", "0000001010101", "0000001011010",
        "0000001011011", "0000001100100", "0000001100101",
    }, 64, 64);

    private static (string, int)[] ExtendedMakeup() => Indexed(new[]
    {
        "00000001000", "00000001100", "00000001101", "000000010010", "000000010011", "000000010100",
        "000000010101", "000000010110", "000000010111", "000000011100", "000000011101", "000000011110",
        "000000011111",
    }, 1792, 64);

    private sealed class BitReader(byte[] data)
    {
        private long pos;

        public bool End => pos >= (long)data.Length * 8;

        public int ReadBit()
        {
            if (End)
            {
                return -1;
            }

            int bit = (data[pos >> 3] >> (7 - (int)(pos & 7))) & 1;
            pos++;
            return bit;
        }

        public int CountZeros()
        {
            long p = pos;
            while (p < (long)data.Length * 8 && ((data[p >> 3] >> (7 - (int)(p & 7))) & 1) == 0)
            {
                p++;
            }

            return (int)(p - pos);
        }

        public void Skip(int bits) => pos += bits;

        public void AlignToByte() => pos = (pos + 7) & ~7L;
    }
}
