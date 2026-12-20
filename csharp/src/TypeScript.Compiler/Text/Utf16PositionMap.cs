using System.Text;

namespace TypeScript.Compiler.Text;

/// <summary>
/// Maps between UTF-8 byte offsets and UTF-16 code-unit offsets for source text.
/// Mirrors the Go PositionMap: each non-ASCII character contributes one entry
/// storing its end byte offset and cumulative (UTF-8 - UTF-16) delta.
/// </summary>
internal sealed class Utf16PositionMap
{
    private readonly int[] utf8Positions;
    private readonly int[] deltas;

    private Utf16PositionMap(int[] utf8Positions, int[] deltas)
    {
        this.utf8Positions = utf8Positions;
        this.deltas = deltas;
    }

    public static Utf16PositionMap Empty { get; } = new([], []);

    public bool IsAsciiOnly => utf8Positions.Length == 0;

    public static Utf16PositionMap Compute(ReadOnlySpan<byte> text)
    {
        if (Ascii.IsValid(text))
            return Empty;
        List<int> positions = [];
        List<int> deltas = [];
        int delta = 0;
        for (int i = 0; i < text.Length;)
        {
            if (text[i] < 0x80)
            {
                i++;
                continue;
            }
            int value = Wtf8.Decode(text[i..], out int width);
            int utf16Size = value >= 0x10000 ? 2 : 1;
            delta += width - utf16Size;
            positions.Add(i + width);
            deltas.Add(delta);
            i += width;
        }
        return new(positions.ToArray(), deltas.ToArray());
    }

    public int Utf8ToUtf16(int utf8Offset)
    {
        if (IsAsciiOnly)
            return utf8Offset;
        int lo = 0, hi = utf8Positions.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (utf8Positions[mid] <= utf8Offset)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo == 0 ? utf8Offset : utf8Offset - deltas[lo - 1];
    }

    public int Utf16ToUtf8(int utf16Offset)
    {
        if (IsAsciiOnly)
            return utf16Offset;
        int lo = 0, hi = utf8Positions.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            int utf16Position = utf8Positions[mid] - deltas[mid];
            if (utf16Position <= utf16Offset)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo == 0 ? utf16Offset : utf16Offset + deltas[lo - 1];
    }
}
