using System.Text;

namespace LabelPrinter.Services;

/// <summary>
/// Pure-C# ISO/IEC 15417 Code 128 encoder (Code B + automatic Code C digit-pair compression).
/// Produces exact module runs so barcodes draw as crisp vectors in GDI+ and inline SVG in HTML previews.
/// </summary>
public static class Code128Encoder
{
    private const int CodeC = 99;
    private const int CodeB = 100;
    private const int StartB = 104;
    private const int StartC = 105;
    private const int StopCode = 106;

    // Standard Code 128 bar/space module widths for symbols 0..106.
    // Symbols 0..105 have 6 alternating bar/space widths summing to 11 modules;
    // symbol 106 (Stop) has 7 widths summing to 13 modules.
    private static readonly string[] Patterns =
    {
        "212222", "222122", "222221", "121223", "121322", "131222", "122213", "122312",
        "132212", "221213", "221312", "231212", "112232", "122132", "122231", "113222",
        "123122", "123221", "223211", "221132", "221231", "213212", "223112", "312131",
        "311222", "321122", "321221", "312212", "322112", "322211", "212123", "212321",
        "232121", "111323", "131123", "131321", "112313", "132113", "132311", "211313",
        "231113", "231311", "112133", "112331", "132131", "113123", "113321", "133121",
        "313121", "211331", "231131", "213113", "213311", "213131", "311123", "311321",
        "331121", "312113", "312311", "332111", "314111", "221411", "431111", "111224",
        "111422", "121124", "121421", "141122", "141221", "112214", "112412", "122114",
        "122411", "142112", "142211", "241211", "221114", "413111", "241112", "134111",
        "111242", "121142", "121241", "114212", "124112", "124211", "411212", "421112",
        "421211", "212141", "214121", "412121", "111143", "111341", "131141", "114113",
        "114311", "411113", "411311", "113141", "114131", "311141", "411131", "211412",
        "211214", "211232", "2331112"
    };

    /// <summary>True when every character in <paramref name="text"/> is printable ASCII (0x20..0x7E) encodable in Code 128.</summary>
    public static bool IsSupported(string text)
    {
        if (string.IsNullOrEmpty(text))
            return true;

        foreach (var ch in text)
        {
            if (ch < 32 || ch > 126)
                return false;
        }

        return true;
    }

    /// <summary>
    /// Encodes <paramref name="text"/> into Code 128 black/white modules (without quiet zones).
    /// Throws <see cref="ArgumentException"/> if <paramref name="text"/> contains characters outside printable ASCII,
    /// rather than silently stripping them and producing a different barcode.
    /// </summary>
    public static bool[] Encode(string text)
    {
        if (string.IsNullOrEmpty(text))
            return Array.Empty<bool>();

        foreach (var ch in text)
        {
            if (ch < 32 || ch > 126)
                throw new ArgumentException(
                    $"Code 128 does not support character '{ch}' (U+{(int)ch:X4}) in barcode value '{text}'.",
                    nameof(text));
        }

        var codes = BuildCodeValues(text);
        var checksum = codes[0];
        for (var i = 1; i < codes.Count; i++)
            checksum += codes[i] * i;
        codes.Add(checksum % 103);
        codes.Add(StopCode);

        var totalModules = 0;
        foreach (var c in codes)
        {
            foreach (var w in Patterns[c])
                totalModules += w - '0';
        }

        var modules = new bool[totalModules];
        var pos = 0;
        foreach (var c in codes)
        {
            var bar = true;
            foreach (var ch in Patterns[c])
            {
                var width = ch - '0';
                if (bar)
                {
                    for (var k = 0; k < width; k++)
                        modules[pos + k] = true;
                }

                pos += width;
                bar = !bar;
            }
        }

        return modules;
    }

    /// <summary>
    /// Builds an inline SVG string for <paramref name="text"/> with standard 10-module quiet zones.
    /// Returns an empty string if <paramref name="text"/> cannot be encoded.
    /// </summary>
    public static string BuildSvg(string text, bool hideText)
    {
        var modules = Encode(text);
        if (modules.Length == 0)
            return "";

        const int quiet = 10;
        var totalWidth = modules.Length + quiet * 2;
        const int barHeight = 60;
        var totalHeight = hideText ? barHeight : 76;

        var sb = new StringBuilder(modules.Length * 4 + 256);
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {totalWidth} {totalHeight}\" preserveAspectRatio=\"none\" style=\"width:100%;height:100%;display:block\">");
        sb.Append("<rect width=\"100%\" height=\"100%\" fill=\"#fff\"/>");

        var i = 0;
        while (i < modules.Length)
        {
            if (!modules[i])
            {
                i++;
                continue;
            }

            var start = i;
            while (i < modules.Length && modules[i])
                i++;
            sb.Append($"<rect x=\"{quiet + start}\" y=\"0\" width=\"{i - start}\" height=\"{barHeight}\" fill=\"#000\"/>");
        }

        if (!hideText)
        {
            sb.Append($"<text x=\"{totalWidth / 2}\" y=\"{barHeight + 13}\" text-anchor=\"middle\" font-family=\"Arial,sans-serif\" font-size=\"13\" fill=\"#000\">")
              .Append(System.Net.WebUtility.HtmlEncode(text))
              .Append("</text>");
        }

        sb.Append("</svg>");
        return sb.ToString();
    }

    internal static List<int> BuildCodeValues(string text)
    {
        var codes = new List<int>(text.Length + 4);
        var i = 0;
        var leadingDigits = CountDigits(text, 0);
        var inCodeC = leadingDigits >= 4 || (leadingDigits == 2 && text.Length == 2);
        codes.Add(inCodeC ? StartC : StartB);

        while (i < text.Length)
        {
            if (inCodeC)
            {
                if (i + 1 < text.Length && IsDigit(text[i]) && IsDigit(text[i + 1]))
                {
                    codes.Add((text[i] - '0') * 10 + (text[i + 1] - '0'));
                    i += 2;
                }
                else
                {
                    codes.Add(CodeB);
                    inCodeC = false;
                }
            }
            else
            {
                var digits = CountDigits(text, i);
                if (digits >= 4)
                {
                    // If an odd number of digits remain, emit the first in Code B so the rest pair cleanly in Code C.
                    if ((digits & 1) == 1)
                    {
                        codes.Add(text[i] - 32);
                        i++;
                    }

                    codes.Add(CodeC);
                    inCodeC = true;
                }
                else
                {
                    codes.Add(text[i] - 32);
                    i++;
                }
            }
        }

        return codes;
    }

    private static int CountDigits(string s, int start)
    {
        var n = 0;
        while (start + n < s.Length && IsDigit(s[start + n]))
            n++;
        return n;
    }

    private static bool IsDigit(char c) => c >= '0' && c <= '9';
}
