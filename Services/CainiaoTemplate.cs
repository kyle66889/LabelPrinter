using System.Drawing;
using System.Drawing.Text;
using System.Globalization;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LabelPrinter.Services;

/// <summary>An image placed on the page; all values in millimetres from the page's top-left.</summary>
public sealed record CainiaoImageBox(double LeftMm, double TopMm, double WidthMm, double HeightMm, string Src);

/// <summary>Text typography and alignment parsed and sanitized from CPML &lt;text style="..."&gt;.</summary>
public sealed record CainiaoTextStyle(
    string FontFamily = "Arial",
    double FontSizePt = 10,
    bool Bold = false,
    string Align = "left",
    string VAlign = "top");

/// <summary>A text element placed on the page in millimetres.</summary>
public sealed record CainiaoTextBox(
    double LeftMm,
    double TopMm,
    double WidthMm,
    double HeightMm,
    string Text,
    CainiaoTextStyle Style);

/// <summary>A barcode element placed on the page in millimetres.</summary>
public sealed record CainiaoBarcodeBox(
    double LeftMm,
    double TopMm,
    double WidthMm,
    double HeightMm,
    string Value,
    string BarcodeType = "code128",
    bool HideText = false,
    double Rotation = 0);

/// <summary>A straight line drawn on the page in millimetres.</summary>
public sealed record CainiaoLine(
    double StartXMm,
    double StartYMm,
    double EndXMm,
    double EndYMm,
    double LineWidthPx = 1,
    string Color = "#000",
    string LineType = "solid");

/// <summary>One cell in a CPML &lt;table&gt;.</summary>
public sealed record CainiaoTableCell(
    string Text,
    CainiaoTextStyle Style,
    double PadXMm = 1,
    double PadYMm = 1);

/// <summary>One row in a CPML &lt;table&gt;.</summary>
public sealed record CainiaoTableRow(
    bool IsHeader,
    double? MinHeightMm,
    IReadOnlyList<CainiaoTableCell> Cells);

/// <summary>A bordered table placed on the page in millimetres.</summary>
public sealed record CainiaoTable(
    double LeftMm,
    double TopMm,
    double WidthMm,
    IReadOnlyList<double> ColumnWidthsMm,
    IReadOnlyList<CainiaoTableRow> Rows);

/// <summary>One printed page: its paper size (mm) and all drawable elements placed on it.</summary>
public sealed record CainiaoPage(
    double WidthMm,
    double HeightMm,
    IReadOnlyList<CainiaoImageBox> Images,
    IReadOnlyList<CainiaoTextBox>? Texts = null,
    IReadOnlyList<CainiaoBarcodeBox>? Barcodes = null,
    IReadOnlyList<CainiaoLine>? Lines = null,
    IReadOnlyList<CainiaoTable>? Tables = null,
    bool Splitable = false)
{
    public IReadOnlyList<CainiaoTextBox> TextItems => Texts ?? Array.Empty<CainiaoTextBox>();
    public IReadOnlyList<CainiaoBarcodeBox> BarcodeItems => Barcodes ?? Array.Empty<CainiaoBarcodeBox>();
    public IReadOnlyList<CainiaoLine> LineItems => Lines ?? Array.Empty<CainiaoLine>();
    public IReadOnlyList<CainiaoTable> TableItems => Tables ?? Array.Empty<CainiaoTable>();

    public bool HasContent =>
        Images.Count > 0 || TextItems.Count > 0 || BarcodeItems.Count > 0 || LineItems.Count > 0 || TableItems.Count > 0;

    /// <summary>True for full-sheet paper sizes such as A4 (297x210 / 210x297 / 210x277) or Letter, as opposed to thermal labels.</summary>
    public bool IsA4 => Math.Min(WidthMm, HeightMm) >= 180;
}

/// <summary>
/// Reader for Cainiao CPML print templates used by 魔方:
/// supports pre-rendered image labels (&lt;image&gt;) as well as structured pick lists, packing slips,
/// box labels, receiving labels, and UPC barcode sheets (&lt;text&gt;, &lt;barcode&gt;, &lt;line&gt;, &lt;table&gt;,
/// simple &lt;% for (...) { %&gt; loops, automatic table overflow pagination, and group-aware layout pagination).
/// Anything unknown or unencodable is rejected rather than silently dropped or corrupted.
/// </summary>
public static class CainiaoTemplate
{
    private const string GroupPiTarget = "lp-group";

    private static readonly Regex TagToken = new(@"<%(?==)?[\s\S]*?%>", RegexOptions.Compiled);

    private static readonly Regex ForHeader = new(
        @"^for\s*\(\s*(?:(?:var|let)\s+)?([A-Za-z_][A-Za-z0-9_]*)\s*=\s*0\s*;\s*\1\s*<\s*_data\.([A-Za-z0-9_.]+(?:\[[A-Za-z0-9_]+\][A-Za-z0-9_.]*)*)\.length\s*;\s*\1\s*\+\+\s*\)\s*\{$",
        RegexOptions.Compiled);

    private static readonly Regex DataExpr = new(
        @"^_data\.([A-Za-z0-9_.\[\]]+)$",
        RegexOptions.Compiled);

    private static readonly Regex PathSegment = new(
        @"^([A-Za-z0-9_]+)(?:\[([A-Za-z0-9_]+)\])?$",
        RegexOptions.Compiled);

    private static readonly Regex SafeColor = new(
        @"^(?:#[0-9a-fA-F]{3}|#[0-9a-fA-F]{6}|[a-zA-Z]{3,20})$",
        RegexOptions.Compiled);

    private static readonly Regex SafeFontFamily = new(
        @"^[A-Za-z0-9 \u4e00-\u9fff_-]{1,64}$",
        RegexOptions.Compiled);

    private static readonly HashSet<string> AllowedElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "page", "header", "footer", "layout", "image", "text", "barcode", "line", "table", "tr", "th", "td"
    };

    private static readonly HashSet<string> SupportedBarcodeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "code128", "code_128", "code-128"
    };

    // 300 DPI scratch surface so table row heights match high-DPI printer wrapping instead of 96 DPI screen metrics.
    private static readonly object MeasureGate = new();
    private static readonly Bitmap MeasureBitmap = CreateMeasureBitmap();

    private static Bitmap CreateMeasureBitmap()
    {
        var bmp = new Bitmap(16, 16);
        bmp.SetResolution(300, 300);
        return bmp;
    }

    /// <summary>Maps CPML font names (including Chinese aliases like "黑体") to Windows installed font families.</summary>
    public static string ResolveFontFamily(string? family)
    {
        if (string.IsNullOrWhiteSpace(family))
            return "Arial";
        return family.Trim() switch
        {
            "黑体" or "SimHei" => "SimHei",
            "宋体" or "SimSun" => "SimSun",
            "微软雅黑" or "Microsoft YaHei" => "Microsoft YaHei",
            var f => f
        };
    }

    /// <summary>Measures one table row's rendered height in millimetres at 300 DPI with slight safety margin.</summary>
    public static double MeasureTableRowHeightMm(CainiaoTable table, CainiaoTableRow row)
    {
        var height = row.MinHeightMm ?? (row.IsHeader ? 8.0 : 5.5);

        lock (MeasureGate)
        {
            using var g = Graphics.FromImage(MeasureBitmap);
            g.PageUnit = GraphicsUnit.Millimeter;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            for (var i = 0; i < row.Cells.Count && i < table.ColumnWidthsMm.Count; i++)
            {
                var cell = row.Cells[i];
                if (string.IsNullOrEmpty(cell.Text))
                    continue;

                // Measure at 96% of inner column width so minor driver DPI rounding never adds an unexpected wrap line.
                var contentW = Math.Max(1f, (float)((table.ColumnWidthsMm[i] - cell.PadXMm * 2) * 0.96));
                using var font = new Font(
                    ResolveFontFamily(cell.Style.FontFamily),
                    Math.Max(1f, (float)cell.Style.FontSizePt),
                    cell.Style.Bold ? FontStyle.Bold : FontStyle.Regular,
                    GraphicsUnit.Point);
                using var fmt = new StringFormat(StringFormat.GenericTypographic)
                {
                    Trimming = StringTrimming.None
                };
                var measured = g.MeasureString(cell.Text, font, new SizeF(contentW, 1000f), fmt);
                var cellH = measured.Height + (float)(cell.PadYMm * 2) + 0.8f;
                if (cellH > height)
                    height = cellH;
            }
        }

        return height;
    }

    /// <summary>Parses a template and returns its first (or only) page.</summary>
    public static CainiaoPage Parse(string templateText, JsonElement? data) =>
        ParsePages(templateText, data)[0];

    /// <summary>
    /// Parses a template into one or more pages:
    /// - Any table overflowing the page height is automatically paginated (even if the template set
    ///   <c>splitable="false"</c>, e.g. <c>feiYangChuKu_3_v4_zh.template</c>) so line items are never silently dropped.
    /// - When <c>splitable="true"</c> on a non-table sheet (e.g. <c>10_upcBarcode_v2_zh.template</c>), each loop
    ///   iteration's elements are kept together as an atomic group so barcodes are never clipped or detached from labels.
    /// </summary>
    public static IReadOnlyList<CainiaoPage> ParsePages(string templateText, JsonElement? data)
    {
        var xml = Expand(templateText, data, emitGroupMarkers: true);

        XDocument doc;
        try
        {
            doc = XDocument.Parse(xml);
        }
        catch (XmlException ex)
        {
            throw Unsupported($"template is not valid XML: {ex.Message}");
        }

        var page = doc.Root!;
        if (!page.Name.LocalName.Equals("page", StringComparison.OrdinalIgnoreCase))
            throw Unsupported($"root element is <{page.Name.LocalName}>, expected <page>");

        var width = ReadMm(page, "width") ?? throw Unsupported("page width is missing");
        var height = ReadMm(page, "height") ?? throw Unsupported("page height is missing");
        if (width <= 0 || height <= 0)
            throw Unsupported($"page size {width}x{height}mm is not usable");

        var splitable = string.Equals((string?)page.Attribute("splitable"), "true", StringComparison.OrdinalIgnoreCase);

        foreach (var el in page.DescendantsAndSelf())
        {
            var name = el.Name.LocalName;
            if (!AllowedElements.Contains(name))
                throw Unsupported($"template uses <{name}>, which LabelPrinter cannot draw");
        }

        var collector = new PageCollector();
        var headerHeight = 0.0;
        foreach (var child in page.Elements())
        {
            if (child.Name.LocalName.Equals("header", StringComparison.OrdinalIgnoreCase))
                headerHeight = ReadMm(child, "height") ?? 0;
        }

        CollectElements(page, offsetX: 0, offsetY: 0, headerHeight, width, height, collector);

        var singlePage = new CainiaoPage(
            width,
            height,
            collector.Images.Select(x => x.Item).ToList(),
            collector.Texts.Select(x => x.Item).ToList(),
            collector.Barcodes.Select(x => x.Item).ToList(),
            collector.Lines.Select(x => x.Item).ToList(),
            collector.Tables,
            splitable);

        if (!singlePage.HasContent)
            throw Unsupported("template has no printable content");

        // Auto-paginate any overflowing table even when splitable="false" so multi-SKU packing slips never lose rows.
        if (singlePage.TableItems.Count > 0 && (splitable || AnyTableOverflows(singlePage)))
            return PaginateTables(singlePage);

        if (splitable)
            return PaginateLayouts(singlePage, collector);

        return new[] { singlePage };
    }

    /// <summary>
    /// Expands supported &lt;% for(...) { %&gt;...&lt;% } %&gt; loops and replaces &lt;%=_data.path%&gt; placeholders.
    /// Values outside CDATA are XML-escaped; values inside CDATA are left unescaped (only breaking any "]]&gt;").
    /// </summary>
    public static string Substitute(string templateText, JsonElement? data) =>
        Expand(templateText, data, emitGroupMarkers: false);

    private static string Expand(string templateText, JsonElement? data, bool emitGroupMarkers)
    {
        var tokens = Tokenize(templateText);
        var index = 0;
        var sb = new StringBuilder(templateText.Length);
        var vars = new Dictionary<string, int>(StringComparer.Ordinal);
        var inCdata = false;

        RenderTokens(tokens, ref index, data, vars, sb, stopAtClosingBrace: false, emitGroupMarkers, ref inCdata);
        return sb.ToString();
    }

    private sealed class PageCollector
    {
        private int _nextGroupId = 1;

        // One entry per open loop iteration. A nested loop's iterations stay in the group of the
        // outer iteration they belong to, so the whole outer unit is kept together on one page.
        private readonly Stack<int> _loopGroups = new();

        public List<(CainiaoImageBox Item, int GroupId)> Images { get; } = new();
        public List<(CainiaoTextBox Item, int GroupId)> Texts { get; } = new();
        public List<(CainiaoBarcodeBox Item, int GroupId)> Barcodes { get; } = new();
        public List<(CainiaoLine Item, int GroupId)> Lines { get; } = new();
        public List<CainiaoTable> Tables { get; } = new();

        public void BeginLoopIteration() => _loopGroups.Push(_loopGroups.Count > 0 ? _loopGroups.Peek() : _nextGroupId++);

        public void EndLoopIteration()
        {
            if (_loopGroups.Count > 0)
                _loopGroups.Pop();
        }

        public int CurrentOrSingletonGroup() => _loopGroups.Count > 0 ? _loopGroups.Peek() : _nextGroupId++;

        /// <summary>Consumes a loop-iteration marker; false for any other node.</summary>
        public bool TryHandleMarker(XNode node)
        {
            if (node is not XProcessingInstruction pi || !pi.Target.Equals(GroupPiTarget, StringComparison.Ordinal))
                return false;
            if (pi.Data.Equals("start", StringComparison.Ordinal))
                BeginLoopIteration();
            else if (pi.Data.Equals("end", StringComparison.Ordinal))
                EndLoopIteration();
            return true;
        }
    }

    private enum TokenKind { Literal, Expr, Logic }
    private readonly record struct Token(TokenKind Kind, string Text);

    private static List<Token> Tokenize(string templateText)
    {
        var list = new List<Token>();
        var last = 0;
        foreach (Match m in TagToken.Matches(templateText))
        {
            if (m.Index > last)
                list.Add(new Token(TokenKind.Literal, templateText[last..m.Index]));

            var raw = m.Value;
            if (raw.StartsWith("<%=", StringComparison.Ordinal))
                list.Add(new Token(TokenKind.Expr, raw[3..^2].Trim()));
            else
                list.Add(new Token(TokenKind.Logic, raw[2..^2].Trim()));

            last = m.Index + m.Length;
        }

        if (last < templateText.Length)
            list.Add(new Token(TokenKind.Literal, templateText[last..]));

        // Reject an unclosed "<%" in the template source itself (while allowing literal "<%" inside _data values).
        foreach (var tok in list)
        {
            if (tok.Kind == TokenKind.Literal && tok.Text.Contains("<%", StringComparison.Ordinal))
                throw Unsupported("template contains unclosed <% tag");
        }

        return list;
    }

    private static void RenderTokens(
        List<Token> tokens,
        ref int index,
        JsonElement? data,
        Dictionary<string, int> vars,
        StringBuilder output,
        bool stopAtClosingBrace,
        bool emitGroupMarkers,
        ref bool inCdata)
    {
        while (index < tokens.Count)
        {
            var tok = tokens[index++];
            switch (tok.Kind)
            {
                case TokenKind.Literal:
                    output.Append(tok.Text);
                    UpdateCdataState(tok.Text, ref inCdata);
                    break;

                case TokenKind.Expr:
                    var mExpr = DataExpr.Match(tok.Text);
                    if (!mExpr.Success)
                        throw Unsupported($"template contains expression (<%={tok.Text}%>) that LabelPrinter cannot evaluate");
                    var value = Lookup(data, mExpr.Groups[1].Value, vars);
                    output.Append(inCdata
                        ? value.Replace("]]>", "]]]]><![CDATA[>", StringComparison.Ordinal)
                        : SecurityElement.Escape(value) ?? "");
                    break;

                case TokenKind.Logic:
                    if (tok.Text == "}")
                    {
                        if (!stopAtClosingBrace)
                            throw Unsupported("template contains unmatched <% } %>");
                        return;
                    }

                    var mFor = ForHeader.Match(tok.Text);
                    if (!mFor.Success)
                        throw Unsupported("template contains logic (<% … %>) that LabelPrinter cannot evaluate");

                    var varName = mFor.Groups[1].Value;
                    var arrayPath = mFor.Groups[2].Value;
                    var bodyStart = index;
                    var bodyEnd = FindMatchingCloseBrace(tokens, bodyStart);

                    var count = LookupArrayLength(data, arrayPath, vars);
                    var hadPrev = vars.TryGetValue(varName, out var prevVal);
                    var cdataAtLoopStart = inCdata;
                    try
                    {
                        for (var i = 0; i < count; i++)
                        {
                            vars[varName] = i;
                            var cursor = bodyStart;
                            var iterCdata = cdataAtLoopStart;
                            if (emitGroupMarkers && !iterCdata)
                                output.Append($"<?{GroupPiTarget} start?>");
                            RenderTokens(tokens, ref cursor, data, vars, output, stopAtClosingBrace: true, emitGroupMarkers, ref iterCdata);
                            if (emitGroupMarkers && !iterCdata)
                                output.Append($"<?{GroupPiTarget} end?>");
                            inCdata = iterCdata;
                        }
                    }
                    finally
                    {
                        if (hadPrev) vars[varName] = prevVal;
                        else vars.Remove(varName);
                    }

                    index = bodyEnd + 1;
                    break;
            }
        }

        if (stopAtClosingBrace)
            throw Unsupported("template contains unclosed <% for (...) { %> loop");
    }

    private static int FindMatchingCloseBrace(List<Token> tokens, int start)
    {
        var depth = 1;
        for (var i = start; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != TokenKind.Logic)
                continue;

            if (tokens[i].Text == "}")
            {
                depth--;
                if (depth == 0)
                    return i;
            }
            else if (ForHeader.IsMatch(tokens[i].Text))
            {
                depth++;
            }
            else
            {
                throw Unsupported("template contains logic (<% … %>) that LabelPrinter cannot evaluate");
            }
        }

        throw Unsupported("template contains unclosed <% for (...) { %> loop");
    }

    private static void UpdateCdataState(string literal, ref bool inCdata)
    {
        var pos = 0;
        while (pos < literal.Length)
        {
            if (!inCdata)
            {
                var open = literal.IndexOf("<![CDATA[", pos, StringComparison.Ordinal);
                if (open < 0) return;
                inCdata = true;
                pos = open + 9;
            }
            else
            {
                var close = literal.IndexOf("]]>", pos, StringComparison.Ordinal);
                if (close < 0) return;
                inCdata = false;
                pos = close + 3;
            }
        }
    }

    private static bool TryResolveElement(JsonElement? data, string path, IReadOnlyDictionary<string, int> vars, out JsonElement result)
    {
        result = default;
        if (data is not { } current)
            return false;

        foreach (var rawPart in path.Split('.'))
        {
            var m = PathSegment.Match(rawPart);
            if (!m.Success)
                return false;

            var propName = m.Groups[1].Value;
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(propName, out current))
                return false;

            if (m.Groups[2].Success)
            {
                var idxToken = m.Groups[2].Value;
                int idx;
                if (int.TryParse(idxToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out var literalIdx))
                    idx = literalIdx;
                else if (vars.TryGetValue(idxToken, out var varIdx))
                    idx = varIdx;
                else
                    return false;

                if (current.ValueKind != JsonValueKind.Array || idx < 0 || idx >= current.GetArrayLength())
                    return false;
                current = current[idx];
            }
        }

        result = current;
        return true;
    }

    private static int LookupArrayLength(JsonElement? data, string path, IReadOnlyDictionary<string, int> vars) =>
        TryResolveElement(data, path, vars, out var el) && el.ValueKind == JsonValueKind.Array
            ? el.GetArrayLength()
            : 0;

    private static string Lookup(JsonElement? data, string path, IReadOnlyDictionary<string, int> vars)
    {
        if (!TryResolveElement(data, path, vars, out var current))
            return "";

        return current.ValueKind switch
        {
            JsonValueKind.String => current.GetString() ?? "",
            JsonValueKind.Number => current.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null or JsonValueKind.Undefined => "",
            _ => current.GetRawText()
        };
    }

    private static void CollectElements(
        XElement container,
        double offsetX,
        double offsetY,
        double bodyTopOffset,
        double pageWidth,
        double pageHeight,
        PageCollector collector)
    {
        var isPage = container.Name.LocalName.Equals("page", StringComparison.OrdinalIgnoreCase);

        foreach (var node in container.Nodes())
        {
            if (collector.TryHandleMarker(node) || node is not XElement el)
                continue;

            var name = el.Name.LocalName.ToLowerInvariant();
            var yShift = isPage && name is not "header" and not "footer" ? bodyTopOffset : 0;

            switch (name)
            {
                case "header":
                    CollectElements(el, offsetX, offsetY, 0, pageWidth, pageHeight, collector);
                    break;

                case "footer":
                    var footerH = ReadMm(el, "height") ?? 0;
                    var footerTop = footerH > 0 ? Math.Max(0, pageHeight - footerH) : offsetY;
                    CollectElements(el, offsetX, footerTop, 0, pageWidth, pageHeight, collector);
                    break;

                case "layout":
                    var left = offsetX + (ReadMm(el, "left") ?? 0);
                    var top = offsetY + yShift + (ReadMm(el, "top") ?? 0);
                    var width = ReadMm(el, "width");
                    var height = ReadMm(el, "height");
                    CollectLayoutChildren(el, left, top, width, height, pageWidth, pageHeight, collector);
                    break;

                case "line":
                    collector.Lines.Add((ParseLine(el, offsetX, offsetY + yShift), collector.CurrentOrSingletonGroup()));
                    break;

                case "table":
                    collector.Tables.Add(ParseTable(el, offsetX, offsetY + yShift, pageWidth));
                    break;

                case "image":
                    collector.Images.Add((ParseImage(el, offsetX, offsetY + yShift, pageWidth - offsetX, pageHeight - offsetY - yShift), collector.CurrentOrSingletonGroup()));
                    break;

                case "text":
                    collector.Texts.Add((ParseText(el, offsetX, offsetY + yShift, pageWidth - offsetX, pageHeight - offsetY - yShift), collector.CurrentOrSingletonGroup()));
                    break;

                case "barcode":
                    collector.Barcodes.Add((ParseBarcode(el, offsetX, offsetY + yShift, pageWidth - offsetX, pageHeight - offsetY - yShift), collector.CurrentOrSingletonGroup()));
                    break;
            }
        }
    }

    private static void CollectLayoutChildren(
        XElement layout,
        double left,
        double top,
        double? width,
        double? height,
        double pageWidth,
        double pageHeight,
        PageCollector collector)
    {
        var boxW = width ?? Math.Max(0, pageWidth - left);
        var boxH = height ?? Math.Max(0, pageHeight - top);

        // Nodes(), not Elements(): loop-iteration markers inside a <layout> must be seen too.
        foreach (var node in layout.Nodes())
        {
            if (collector.TryHandleMarker(node) || node is not XElement child)
                continue;

            var name = child.Name.LocalName.ToLowerInvariant();
            switch (name)
            {
                case "layout":
                    var cLeft = left + (ReadMm(child, "left") ?? 0);
                    var cTop = top + (ReadMm(child, "top") ?? 0);
                    var cW = ReadMm(child, "width");
                    var cH = ReadMm(child, "height");
                    CollectLayoutChildren(child, cLeft, cTop, cW, cH, pageWidth, pageHeight, collector);
                    break;

                case "image":
                    collector.Images.Add((ParseImage(child, left, top, boxW, boxH), collector.CurrentOrSingletonGroup()));
                    break;

                case "text":
                    collector.Texts.Add((ParseText(child, left, top, boxW, boxH), collector.CurrentOrSingletonGroup()));
                    break;

                case "barcode":
                    collector.Barcodes.Add((ParseBarcode(child, left, top, boxW, boxH), collector.CurrentOrSingletonGroup()));
                    break;

                case "line":
                    collector.Lines.Add((ParseLine(child, left, top), collector.CurrentOrSingletonGroup()));
                    break;

                case "table":
                    collector.Tables.Add(ParseTable(child, left, top, pageWidth));
                    break;
            }
        }
    }

    private static CainiaoImageBox ParseImage(XElement el, double left, double top, double width, double height)
    {
        var src = ((string?)el.Attribute("src"))?.Trim();
        if (string.IsNullOrEmpty(src))
            throw Unsupported("an <image> has an empty src");
        return new CainiaoImageBox(left, top, width, height, src);
    }

    private static CainiaoTextBox ParseText(XElement el, double left, double top, double width, double height)
    {
        var style = ParseTextStyle((string?)el.Attribute("style"));
        var text = NormalizeText(el.Value);
        return new CainiaoTextBox(left, top, width, height, text, style);
    }

    private static CainiaoBarcodeBox ParseBarcode(XElement el, double left, double top, double width, double height)
    {
        var type = ((string?)el.Attribute("type"))?.Trim();
        if (string.IsNullOrEmpty(type))
            type = "code128";
        if (!SupportedBarcodeTypes.Contains(type))
            throw Unsupported($"barcode type '{type}' is not supported");

        var props = ParseStyle((string?)el.Attribute("style"));
        var hideText = props.TryGetValue("hideText", out var ht) &&
                       ht.Equals("true", StringComparison.OrdinalIgnoreCase);
        var rotation = props.TryGetValue("rotation", out var rot) &&
                       double.TryParse(rot, NumberStyles.Float, CultureInfo.InvariantCulture, out var r)
            ? r
            : 0;

        var value = el.Value.Trim();
        if (!string.IsNullOrEmpty(value) && !Code128Encoder.IsSupported(value))
            throw Unsupported($"barcode value '{value}' contains characters not supported by Code 128");

        return new CainiaoBarcodeBox(left, top, width, height, value, type, hideText, rotation);
    }

    private static CainiaoLine ParseLine(XElement el, double offsetX, double offsetY)
    {
        var startX = offsetX + (ReadMm(el, "startX") ?? 0);
        var startY = offsetY + (ReadMm(el, "startY") ?? 0);
        var endX = offsetX + (ReadMm(el, "endX") ?? 0);
        var endY = offsetY + (ReadMm(el, "endY") ?? 0);

        var props = ParseStyle((string?)el.Attribute("style"));
        var lineWidth = props.TryGetValue("lineWidth", out var lw) &&
                        double.TryParse(lw, NumberStyles.Float, CultureInfo.InvariantCulture, out var w) && w > 0
            ? w
            : 1.0;
        var color = props.TryGetValue("lineColor", out var c) && SafeColor.IsMatch(c.Trim()) ? c.Trim() : "#000";
        var lineType = props.TryGetValue("lineType", out var lt) ? NormalizeLineType(lt) : "solid";

        return new CainiaoLine(startX, startY, endX, endY, lineWidth, color, lineType);
    }

    private static CainiaoTable ParseTable(XElement el, double offsetX, double offsetY, double pageWidth)
    {
        var left = offsetX + (ReadMm(el, "left") ?? 0);
        var top = offsetY + (ReadMm(el, "top") ?? 0);
        var maxAvailableWidth = Math.Max(1, pageWidth - left);

        var rawWidth = ((string?)el.Attribute("width"))?.Trim();
        var declaredTableWidth = maxAvailableWidth;
        if (!string.IsNullOrEmpty(rawWidth))
        {
            if (rawWidth.EndsWith('%') &&
                double.TryParse(rawWidth[..^1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var pct) && pct > 0)
            {
                declaredTableWidth = Math.Min(maxAvailableWidth, pageWidth * pct / 100.0);
            }
            else if (TryParseMm(rawWidth, out var mm) && mm > 0)
            {
                declaredTableWidth = Math.Min(maxAvailableWidth, mm);
            }
        }

        var rows = new List<CainiaoTableRow>();
        var colWidthsRaw = new List<double?>();

        foreach (var tr in el.Elements().Where(e => e.Name.LocalName.Equals("tr", StringComparison.OrdinalIgnoreCase)))
        {
            var cellElements = tr.Elements()
                .Where(e => e.Name.LocalName.Equals("th", StringComparison.OrdinalIgnoreCase) ||
                            e.Name.LocalName.Equals("td", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (cellElements.Count == 0)
                continue;

            var isHeader = cellElements.All(c => c.Name.LocalName.Equals("th", StringComparison.OrdinalIgnoreCase));
            double? rowMinHeight = null;
            var cells = new List<CainiaoTableCell>(cellElements.Count);

            for (var cIdx = 0; cIdx < cellElements.Count; cIdx++)
            {
                var cellEl = cellElements[cIdx];
                if (isHeader && colWidthsRaw.Count <= cIdx)
                    colWidthsRaw.Add(ReadMm(cellEl, "width"));

                var h = ReadMm(cellEl, "height");
                if (h is > 0)
                    rowMinHeight = rowMinHeight is { } cur ? Math.Max(cur, h.Value) : h.Value;

                var (padX, padY) = ParsePadding((string?)cellEl.Attribute("style"), 1.0);
                var textEl = cellEl.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("text", StringComparison.OrdinalIgnoreCase));
                var textStyle = textEl is not null
                    ? ParseTextStyle((string?)textEl.Attribute("style"))
                    : new CainiaoTextStyle(Align: "center", VAlign: "middle");
                var text = NormalizeText(textEl is not null ? textEl.Value : cellEl.Value);

                cells.Add(new CainiaoTableCell(text, textStyle, padX, padY));
            }

            rows.Add(new CainiaoTableRow(isHeader, rowMinHeight, cells));
        }

        var colCount = Math.Max(colWidthsRaw.Count, rows.Count > 0 ? rows.Max(r => r.Cells.Count) : 0);
        var colWidths = ResolveColumnWidths(colWidthsRaw, colCount, declaredTableWidth, maxAvailableWidth);
        var actualWidth = colWidths.Sum();

        return new CainiaoTable(left, top, actualWidth, colWidths, rows);
    }

    private static List<double> ResolveColumnWidths(List<double?> declared, int colCount, double declaredTableWidth, double maxAvailableWidth)
    {
        if (colCount <= 0)
            return new List<double>();

        while (declared.Count < colCount)
            declared.Add(null);

        var knownSum = declared.Where(w => w is > 0).Sum(w => w!.Value);
        var unknownCount = declared.Count(w => w is null or <= 0);

        var widths = new List<double>(colCount);
        if (unknownCount == 0)
        {
            var scale = knownSum > maxAvailableWidth ? maxAvailableWidth / knownSum : 1.0;
            foreach (var w in declared)
                widths.Add(w!.Value * scale);
        }
        else
        {
            var remaining = Math.Max(unknownCount * 5.0, declaredTableWidth - knownSum);
            var perUnknown = remaining / unknownCount;
            foreach (var w in declared)
                widths.Add(w is > 0 ? w.Value : perUnknown);

            var sum = widths.Sum();
            if (sum > maxAvailableWidth)
            {
                var scale = maxAvailableWidth / sum;
                for (var i = 0; i < widths.Count; i++)
                    widths[i] *= scale;
            }
        }

        return widths;
    }

    private static bool AnyTableOverflows(CainiaoPage page)
    {
        var bottomMargin = page.HeightMm >= 180 ? 8.0 : 4.0;
        var maxY = page.HeightMm - bottomMargin;
        foreach (var table in page.TableItems)
        {
            var totalH = table.Rows.Sum(r => MeasureTableRowHeightMm(table, r));
            if (table.TopMm + totalH > FirstPageLimit(page, table, maxY))
                return true;
        }

        return false;
    }

    /// <summary>
    /// How far down <paramref name="table"/> may grow on its own page: the bottom margin, or the
    /// top of the first element placed below the table's top that overlaps it horizontally
    /// (a totals line, a signature box, footer content), whichever comes first — rows must never
    /// be drawn over them.
    /// </summary>
    private static double FirstPageLimit(CainiaoPage page, CainiaoTable table, double maxY)
    {
        const double gap = 1.0;
        var left = table.LeftMm;
        var right = table.LeftMm + table.WidthMm;
        var minTop = table.TopMm + 0.5;

        bool Overlaps(double l, double w) => l < right && l + w > left;

        var limit = maxY;
        void Consider(double top, double l, double w)
        {
            if (top > minTop && Overlaps(l, w))
                limit = Math.Min(limit, top - gap);
        }

        foreach (var t in page.TextItems) Consider(t.TopMm, t.LeftMm, t.WidthMm);
        foreach (var b in page.BarcodeItems) Consider(b.TopMm, b.LeftMm, b.WidthMm);
        foreach (var i in page.Images) Consider(i.TopMm, i.LeftMm, i.WidthMm);
        foreach (var ln in page.LineItems)
            Consider(Math.Min(ln.StartYMm, ln.EndYMm), Math.Min(ln.StartXMm, ln.EndXMm), Math.Max(0.1, Math.Abs(ln.EndXMm - ln.StartXMm)));
        foreach (var other in page.TableItems)
        {
            if (!ReferenceEquals(other, table))
                Consider(other.TopMm, other.LeftMm, other.WidthMm);
        }

        return limit;
    }

    private sealed class LayoutGroup
    {
        public double Top = double.PositiveInfinity;
        public double Bottom = double.NegativeInfinity;
        public List<CainiaoImageBox> Images { get; } = new();
        public List<CainiaoTextBox> Texts { get; } = new();
        public List<CainiaoBarcodeBox> Barcodes { get; } = new();
        public List<CainiaoLine> Lines { get; } = new();

        public void Include(double top, double bottom)
        {
            if (top < Top) Top = top;
            if (bottom > Bottom) Bottom = bottom;
        }
    }

    /// <summary>
    /// Group-aware pagination for non-table <c>splitable="true"</c> sheets (such as <c>10_upcBarcode_v2_zh.template</c>).
    /// Keeps every loop iteration's elements together as an atomic unit and checks the group's bottom edge
    /// so no barcode is clipped at a page break and no caption is separated onto the following page.
    /// </summary>
    private static IReadOnlyList<CainiaoPage> PaginateLayouts(CainiaoPage page, PageCollector collector)
    {
        var byGroup = new Dictionary<int, LayoutGroup>();
        LayoutGroup Get(int id)
        {
            if (!byGroup.TryGetValue(id, out var g))
                byGroup[id] = g = new LayoutGroup();
            return g;
        }

        foreach (var (img, gid) in collector.Images)
        {
            var g = Get(gid);
            g.Images.Add(img);
            g.Include(img.TopMm, img.TopMm + img.HeightMm);
        }

        foreach (var (txt, gid) in collector.Texts)
        {
            var g = Get(gid);
            g.Texts.Add(txt);
            g.Include(txt.TopMm, txt.TopMm + txt.HeightMm);
        }

        foreach (var (bc, gid) in collector.Barcodes)
        {
            var g = Get(gid);
            g.Barcodes.Add(bc);
            g.Include(bc.TopMm, bc.TopMm + bc.HeightMm);
        }

        foreach (var (ln, gid) in collector.Lines)
        {
            var g = Get(gid);
            g.Lines.Add(ln);
            g.Include(Math.Min(ln.StartYMm, ln.EndYMm), Math.Max(ln.StartYMm, ln.EndYMm));
        }

        if (byGroup.Count == 0)
            return new[] { page };

        var maxBottom = byGroup.Values.Max(g => g.Bottom);
        if (maxBottom <= page.HeightMm + 0.01)
            return new[] { page };

        var ordered = byGroup.Values.OrderBy(g => g.Top).ToList();
        var pages = new List<CainiaoPage>();

        var curImages = new List<CainiaoImageBox>();
        var curTexts = new List<CainiaoTextBox>();
        var curBarcodes = new List<CainiaoBarcodeBox>();
        var curLines = new List<CainiaoLine>();
        var pageOriginY = 0.0;
        var hasContent = false;

        void Flush()
        {
            if (!hasContent) return;
            pages.Add(new CainiaoPage(page.WidthMm, page.HeightMm, curImages, curTexts, curBarcodes, curLines, Array.Empty<CainiaoTable>(), page.Splitable));
            curImages = new List<CainiaoImageBox>();
            curTexts = new List<CainiaoTextBox>();
            curBarcodes = new List<CainiaoBarcodeBox>();
            curLines = new List<CainiaoLine>();
            hasContent = false;
        }

        foreach (var g in ordered)
        {
            var groupHeight = g.Bottom - g.Top;
            if (groupHeight > page.HeightMm + 0.01)
                throw Unsupported($"a layout group ({groupHeight:0.#}mm tall) exceeds the {page.HeightMm:0.#}mm page height");

            var relBottom = g.Bottom - pageOriginY;
            if (relBottom > page.HeightMm + 0.01)
            {
                if (hasContent)
                    Flush();
                // Shift so the overflowing group starts cleanly near the top of the page (whether first group or new page);
                // sibling columns sharing the exact same g.Top inherit the same pageOriginY and stay aligned side-by-side.
                var maxMargin = Math.Max(0.0, page.HeightMm - groupHeight);
                var topMargin = Math.Min(Math.Min(5.0, maxMargin), Math.Max(0.0, g.Top));
                pageOriginY = g.Top - topMargin;
            }

            foreach (var img in g.Images)
                curImages.Add(img with { TopMm = img.TopMm - pageOriginY });
            foreach (var txt in g.Texts)
                curTexts.Add(txt with { TopMm = txt.TopMm - pageOriginY });
            foreach (var bc in g.Barcodes)
                curBarcodes.Add(bc with { TopMm = bc.TopMm - pageOriginY });
            foreach (var ln in g.Lines)
                curLines.Add(ln with { StartYMm = ln.StartYMm - pageOriginY, EndYMm = ln.EndYMm - pageOriginY });
            hasContent = true;
        }

        Flush();
        return pages.Count > 0 ? pages : new[] { page };
    }

    private static IReadOnlyList<CainiaoPage> PaginateTables(CainiaoPage page)
    {
        var primaryBarcode = page.BarcodeItems.FirstOrDefault(b => !string.IsNullOrWhiteSpace(b.Value));
        var isLargeSheet = page.HeightMm >= 180;
        var bottomMargin = isLargeSheet ? 8.0 : 4.0;
        var contTop = primaryBarcode is not null
            ? (isLargeSheet ? 20.0 : 15.0)
            : (isLargeSheet ? 14.0 : 9.0);
        var maxY = Math.Max(contTop + 20.0, page.HeightMm - bottomMargin);

        var firstPageTables = new List<CainiaoTable>();
        var extraTables = new List<CainiaoTable>();

        foreach (var table in page.TableItems)
        {
            var headerRows = table.Rows.TakeWhile(r => r.IsHeader).ToList();
            var dataRows = table.Rows.Skip(headerRows.Count).ToList();

            var headerHeight = headerRows.Sum(r => MeasureTableRowHeightMm(table, r));
            var y = table.TopMm + headerHeight;
            var firstMaxY = FirstPageLimit(page, table, maxY);

            var firstRows = new List<CainiaoTableRow>(headerRows);
            var idx = 0;
            while (idx < dataRows.Count)
            {
                var rh = MeasureTableRowHeightMm(table, dataRows[idx]);
                if (contTop + headerHeight + rh > maxY + 0.01)
                    throw Unsupported($"table row ({rh:0.#}mm tall) exceeds the printable page height ({page.HeightMm:0.#}mm)");

                // If even the first row cannot fit in page 1's remaining space below the header, defer it cleanly to page 2.
                if (y + rh > firstMaxY + 0.01)
                    break;
                firstRows.Add(dataRows[idx]);
                y += rh;
                idx++;
            }

            if (firstRows.Count > headerRows.Count || dataRows.Count == 0)
                firstPageTables.Add(table with { Rows = firstRows });

            while (idx < dataRows.Count)
            {
                var contRows = new List<CainiaoTableRow>(headerRows);
                var cy = contTop + headerHeight;
                while (idx < dataRows.Count)
                {
                    var rh = MeasureTableRowHeightMm(table, dataRows[idx]);
                    if (contTop + headerHeight + rh > maxY + 0.01)
                        throw Unsupported($"table row ({rh:0.#}mm tall) exceeds the printable page height ({page.HeightMm:0.#}mm)");

                    if (cy + rh > maxY + 0.01)
                        break;
                    contRows.Add(dataRows[idx]);
                    cy += rh;
                    idx++;
                }

                extraTables.Add(table with { TopMm = contTop, Rows = contRows });
            }
        }

        var pages = new List<CainiaoPage>(1 + extraTables.Count);
        var firstPage = page with { Tables = firstPageTables };
        var hasFirstPage = firstPage.HasContent;
        var totalPages = (hasFirstPage ? 1 : 0) + extraTables.Count;

        if (hasFirstPage)
        {
            if (totalPages > 1)
            {
                var pageLabel = BuildPageNumberText(page, 1, totalPages);
                firstPage = firstPage with { Texts = firstPage.TextItems.Concat(new[] { pageLabel }).ToList() };
            }

            pages.Add(firstPage);
        }

        var pageNum = hasFirstPage ? 2 : 1;
        foreach (var contTable in extraTables)
        {
            var contTexts = new List<CainiaoTextBox> { BuildPageNumberText(page, pageNum, totalPages) };
            var contBarcodes = new List<CainiaoBarcodeBox>();

            // Repeat the primary order/pick-list barcode and number at the top of every continuation page
            // so sheets stay identifiable and scannable if multiple multi-page orders print back-to-back.
            if (primaryBarcode is not null)
            {
                var barLeft = Math.Max(4.0, contTable.LeftMm);
                var barTop = isLargeSheet ? 5.0 : 3.0;
                var barW = isLargeSheet ? 60.0 : Math.Min(48.0, page.WidthMm * 0.48);
                var barH = isLargeSheet ? 11.0 : 9.0;
                contBarcodes.Add(new CainiaoBarcodeBox(barLeft, barTop, barW, barH, primaryBarcode.Value, primaryBarcode.BarcodeType, HideText: true));

                var numLeft = barLeft + barW + 4.0;
                var numW = Math.Max(20.0, page.WidthMm - numLeft - 32.0);
                contTexts.Add(new CainiaoTextBox(
                    numLeft,
                    barTop,
                    numW,
                    barH,
                    primaryBarcode.Value,
                    new CainiaoTextStyle("Arial", isLargeSheet ? 14 : 10, Bold: true, Align: "left", VAlign: "middle")));
            }

            pages.Add(new CainiaoPage(
                page.WidthMm,
                page.HeightMm,
                Array.Empty<CainiaoImageBox>(),
                contTexts,
                contBarcodes,
                Array.Empty<CainiaoLine>(),
                new[] { contTable },
                page.Splitable));
            pageNum++;
        }

        return pages;
    }

    private static CainiaoTextBox BuildPageNumberText(CainiaoPage page, int pageNumber, int totalPages)
    {
        var isLargeSheet = page.HeightMm >= 180;
        var marginRight = isLargeSheet ? 10.0 : 4.0;
        var width = isLargeSheet ? 30.0 : 22.0;
        return new CainiaoTextBox(
            Math.Max(0, page.WidthMm - marginRight - width),
            isLargeSheet ? 5.0 : 3.0,
            width,
            isLargeSheet ? 8.0 : 6.0,
            $"{pageNumber} / {totalPages}",
            new CainiaoTextStyle("Arial", isLargeSheet ? 11 : 8, Bold: false, Align: "right", VAlign: "middle"));
    }

    private static CainiaoTextStyle ParseTextStyle(string? raw)
    {
        var props = ParseStyle(raw);
        var family = props.TryGetValue("fontFamily", out var ff) && SafeFontFamily.IsMatch(ff.Trim())
            ? ff.Trim()
            : "Arial";
        var size = props.TryGetValue("fontSize", out var fs) &&
                   double.TryParse(fs.Replace("pt", "", StringComparison.OrdinalIgnoreCase).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var pt) && pt > 0
            ? pt
            : 10.0;
        var bold = props.TryGetValue("fontWeight", out var fw) &&
                   (fw.Equals("bold", StringComparison.OrdinalIgnoreCase) || (int.TryParse(fw, out var w) && w >= 600));
        var align = props.TryGetValue("align", out var al) ? NormalizeAlign(al) : "left";
        var valign = props.TryGetValue("valign", out var va) ? NormalizeVAlign(va) : "top";
        return new CainiaoTextStyle(family, size, bold, align, valign);
    }

    private static string NormalizeAlign(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "center" => "center",
        "right" => "right",
        _ => "left"
    };

    private static string NormalizeVAlign(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "middle" or "center" => "middle",
        "bottom" => "bottom",
        _ => "top"
    };

    private static string NormalizeLineType(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "dashed" => "dashed",
        "dotted" => "dotted",
        _ => "solid"
    };

    private static (double PadX, double PadY) ParsePadding(string? raw, double defaultMm)
    {
        var props = ParseStyle(raw);
        if (!props.TryGetValue("padding", out var val) || string.IsNullOrWhiteSpace(val))
            return (defaultMm, defaultMm);

        var parts = val.Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1 && TryParseMm(parts[0], out var p) && p >= 0)
            return (p, p);
        if (parts.Length >= 2 && TryParseMm(parts[0], out var py) && TryParseMm(parts[1], out var px) && px >= 0 && py >= 0)
            return (px, py);
        return (defaultMm, defaultMm);
    }

    private static Dictionary<string, string> ParseStyle(string? raw)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw))
            return dict;

        foreach (var entry in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = entry.IndexOf(':');
            if (colon <= 0)
                continue;
            // Real 魔方 templates contain the typo "padding=:1 1"; strip trailing '=' from property names.
            var key = entry[..colon].Trim().TrimEnd('=').Trim();
            var value = entry[(colon + 1)..].Trim();
            if (key.Length > 0)
                dict[key] = value;
        }

        return dict;
    }

    private static string NormalizeText(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return "";
        return raw.Replace("\r\n", "\n").Trim();
    }

    private static double? ReadMm(XElement el, string attribute)
    {
        var raw = ((string?)el.Attribute(attribute))?.Trim();
        return TryParseMm(raw, out var v) ? v : null;
    }

    private static bool TryParseMm(string? raw, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;
        raw = raw.Trim();
        if (raw.EndsWith("mm", StringComparison.OrdinalIgnoreCase))
            raw = raw[..^2].Trim();
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static CainiaoJobException Unsupported(string message) =>
        new(CainiaoFailure.TemplateUnsupported, message);
}
