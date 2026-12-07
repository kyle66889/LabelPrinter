using System.Globalization;
using System.Security;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LabelPrinter.Services;

/// <summary>An image placed on the page; all values in millimetres from the page's top-left.</summary>
public sealed record CainiaoImageBox(double LeftMm, double TopMm, double WidthMm, double HeightMm, string Src);

/// <summary>One printed page: its paper size (mm) and the images drawn on it.</summary>
public sealed record CainiaoPage(double WidthMm, double HeightMm, IReadOnlyList<CainiaoImageBox> Images);

/// <summary>
/// Minimal reader for Cainiao CPML print templates — just enough for 魔方, whose templates
/// (e.g. CUSTOME_IMG_38_zh.template) place one pre-rendered label image on a page:
/// <code>&lt;page width="&lt;%=_data.autoWidth%&gt;" …&gt;&lt;layout …&gt;&lt;image src="&lt;%=_data.imgSrc%&gt;"/&gt;&lt;/layout&gt;&lt;/page&gt;</code>
/// Values come from the content's "data" object. Anything this reader can't reproduce
/// faithfully (text, barcodes, tables, template logic) is rejected instead of guessed at.
/// </summary>
public static class CainiaoTemplate
{
    private static readonly Regex Placeholder = new(@"<%=\s*_data\.([A-Za-z0-9_]+(?:\.[A-Za-z0-9_]+)*)\s*%>", RegexOptions.Compiled);

    // Structural elements we understand. Everything else that can appear in CPML draws
    // something (text, barcode, table, line, rect, …) and would silently go missing.
    private static readonly HashSet<string> AllowedElements =
        new(StringComparer.OrdinalIgnoreCase) { "page", "header", "footer", "layout", "image" };

    public static CainiaoPage Parse(string templateText, JsonElement? data)
    {
        var xml = Substitute(templateText, data);
        if (xml.Contains("<%", StringComparison.Ordinal))
            throw Unsupported("template contains logic (<% … %>) that LabelPrinter cannot evaluate");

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

        var images = new List<CainiaoImageBox>();
        foreach (var el in page.DescendantsAndSelf())
        {
            var name = el.Name.LocalName;
            if (!AllowedElements.Contains(name))
                throw Unsupported($"template uses <{name}>, which LabelPrinter cannot draw (only <image> is supported)");

            if (!name.Equals("image", StringComparison.OrdinalIgnoreCase))
                continue;

            var src = ((string?)el.Attribute("src"))?.Trim();
            if (string.IsNullOrEmpty(src))
                throw Unsupported("an <image> has an empty src");

            images.Add(PlaceImage(el, src, width, height));
        }

        if (images.Count == 0)
            throw Unsupported("template has no <image> to print");

        return new CainiaoPage(width, height, images);
    }

    /// <summary>Replaces each &lt;%=_data.path%&gt; with the XML-escaped value at that path in <paramref name="data"/>.</summary>
    public static string Substitute(string templateText, JsonElement? data) =>
        Placeholder.Replace(templateText, m => SecurityElement.Escape(Lookup(data, m.Groups[1].Value)) ?? "");

    private static string Lookup(JsonElement? data, string path)
    {
        if (data is not { } current)
            return "";

        foreach (var part in path.Split('.'))
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(part, out var next))
                return "";
            current = next;
        }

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

    /// <summary>
    /// An image fills its nearest &lt;layout&gt;; nested layouts offset each other. A layout
    /// without width/height extends to the page's right/bottom edge.
    /// </summary>
    private static CainiaoImageBox PlaceImage(XElement image, string src, double pageWidth, double pageHeight)
    {
        var layouts = image.Ancestors()
            .Where(a => a.Name.LocalName.Equals("layout", StringComparison.OrdinalIgnoreCase))
            .Reverse() // outermost first
            .ToList();

        double left = 0, top = 0;
        double? width = null, height = null;
        foreach (var layout in layouts)
        {
            left += ReadMm(layout, "left") ?? 0;
            top += ReadMm(layout, "top") ?? 0;
            width = ReadMm(layout, "width");
            height = ReadMm(layout, "height");
        }

        return new CainiaoImageBox(left, top, width ?? pageWidth - left, height ?? pageHeight - top, src);
    }

    private static double? ReadMm(XElement el, string attribute)
    {
        var raw = ((string?)el.Attribute(attribute))?.Trim();
        if (string.IsNullOrEmpty(raw))
            return null;
        if (raw.EndsWith("mm", StringComparison.OrdinalIgnoreCase))
            raw = raw[..^2].Trim();
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private static CainiaoJobException Unsupported(string message) =>
        new(CainiaoFailure.TemplateUnsupported, message);
}
