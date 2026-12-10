using System.Globalization;
using System.Net;
using System.Text;

namespace LabelPrinter.Services;

/// <summary>One stored preview: the laid-out pages, the 魔方 command that produced them, and,
/// when it was already sent to the printer, which printer.</summary>
public sealed record CainiaoPreview(IReadOnlyList<CainiaoPage> Pages, string Command, string? SentToPrinter, bool Duplicate = false, string? Warning = null);

/// <summary>
/// Keeps the last few preview tasks in memory and renders them as an HTML page served at
/// http://localhost:13528/preview/&lt;id&gt; (by LabelPrinter itself, on the same port as the
/// WebSocket). 魔方 sends preview=true for 一票一件 / 「批量打印面单」 and window.open()s the
/// previewURL we return. When the job was printed straight away the page says so and closes
/// itself; otherwise it offers a Print button that queues the stored command as a real print.
/// Ids are our own GUIDs, never the caller's taskID, so they are URL-safe and unguessable.
/// </summary>
public sealed class CainiaoPreviewStore
{
    private readonly int _capacity;
    private readonly object _gate = new();
    private readonly Dictionary<string, CainiaoPreview> _items = new();
    private readonly Queue<string> _order = new();

    public CainiaoPreviewStore(int capacity = 50) => _capacity = Math.Max(1, capacity);

    public string Add(IReadOnlyList<CainiaoPage> pages, string command = "", string? sentToPrinter = null, bool duplicate = false, string? warning = null)
    {
        var id = Guid.NewGuid().ToString("N");
        lock (_gate)
        {
            _items[id] = new CainiaoPreview(pages, command, sentToPrinter, duplicate, warning);
            _order.Enqueue(id);
            while (_order.Count > _capacity)
                _items.Remove(_order.Dequeue());
        }

        return id;
    }

    public bool TryGet(string id, out CainiaoPreview preview)
    {
        lock (_gate)
        {
            if (_items.TryGetValue(id, out var p))
            {
                preview = p;
                return true;
            }
        }

        preview = null!;
        return false;
    }

    public bool TryGetHtml(string id, out string html)
    {
        var found = TryGet(id, out var preview);
        html = found ? BuildHtml(preview.Pages, id, preview.SentToPrinter, preview.Duplicate, preview.Warning) : "";
        return found;
    }

    /// <param name="id">Preview id, used by the Print button; null renders no button (tests, static use).</param>
    /// <param name="sentToPrinter">Set when the job is already printing: show a banner and close the window.</param>
    /// <param name="duplicate">The same label was printed moments ago, so this one was not: say so, then close.</param>
    /// <param name="warning">Shown above the Print button when the label could not be auto-printed.</param>
    public static string BuildHtml(IReadOnlyList<CainiaoPage> pages, string? id = null, string? sentToPrinter = null, bool duplicate = false, string? warning = null)
    {
        static string Mm(double v) => v.ToString("0.###", CultureInfo.InvariantCulture) + "mm";

        var first = pages.Count > 0 ? pages[0] : new CainiaoPage(100, 150, Array.Empty<CainiaoImageBox>());
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>LabelPrinter preview</title><style>");
        sb.Append($"@page {{ size: {Mm(first.WidthMm)} {Mm(first.HeightMm)}; margin: 0 }}");
        sb.Append("html,body{margin:0;padding:0;background:#888;font-family:'Microsoft YaHei',sans-serif}");
        sb.Append(".bar{position:sticky;top:0;z-index:1;padding:10px 16px;background:#fff;box-shadow:0 1px 4px rgba(0,0,0,.3);font-size:15px;text-align:center}");
        sb.Append(".bar.ok{background:#e6f4ea;color:#1e6b34}.bar.err{background:#fce8e6;color:#a50e0e}.bar.warn{background:#fef7e0;color:#7a4f01}");
        sb.Append(".bar button{font-size:15px;padding:6px 22px;margin-left:12px;cursor:pointer}");
        sb.Append(".page{position:relative;overflow:hidden;background:#fff;margin:12px auto;page-break-after:always;color:#000}");
        sb.Append(".page img,.page .el{position:absolute;box-sizing:border-box}");
        sb.Append(".page .txt{display:flex;overflow:visible;white-space:pre-wrap;line-height:1.2}");
        sb.Append(".page table.cpml{position:absolute;border-collapse:collapse;table-layout:fixed}");
        sb.Append(".page table.cpml th,.page table.cpml td{border:0.25mm solid #000;word-break:break-word;font-weight:normal}");
        sb.Append("@media print{html,body{background:none}.bar{display:none}.page{margin:0}}");
        sb.Append("</style></head><body>");

        if (duplicate)
        {
            sb.Append("<div class=\"bar warn\">")
              .Append(WebUtility.HtmlEncode(CainiaoCompatListener.DuplicateText))
              .Append("</div>");
        }
        else if (sentToPrinter is not null)
        {
            sb.Append("<div class=\"bar ok\">已发送到打印机 <b>")
              .Append(WebUtility.HtmlEncode(sentToPrinter))
              .Append("</b>，窗口即将关闭 / Sent to printer, closing…</div>");
        }
        else if (id is not null)
        {
            sb.Append(warning is null ? "<div class=\"bar\" id=\"bar\">" : "<div class=\"bar warn\" id=\"bar\">")
              .Append("<span id=\"msg\">")
              .Append(warning is null ? "预览 / Preview" : WebUtility.HtmlEncode(warning))
              .Append("</span><button id=\"print\" onclick=\"lpPrint()\">打印 / Print</button></div>");
        }

        foreach (var page in pages)
        {
            sb.Append($"<div class=\"page\" style=\"width:{Mm(page.WidthMm)};height:{Mm(page.HeightMm)}\">");
            foreach (var img in page.Images)
            {
                sb.Append($"<img src=\"{WebUtility.HtmlEncode(img.Src)}\" style=\"left:{Mm(img.LeftMm)};top:{Mm(img.TopMm)};");
                sb.Append($"width:{Mm(img.WidthMm)};height:{Mm(img.HeightMm)}\">");
            }

            foreach (var line in page.LineItems)
            {
                var dx = line.EndXMm - line.StartXMm;
                var dy = line.EndYMm - line.StartYMm;
                var len = Math.Sqrt(dx * dx + dy * dy);
                var angle = Math.Atan2(dy, dx) * 180.0 / Math.PI;
                var strokeMm = Math.Max(0.2, line.LineWidthPx * (25.4 / 96.0));
                sb.Append($"<div class=\"el\" style=\"left:{Mm(line.StartXMm)};top:{Mm(line.StartYMm)};width:{Mm(len)};")
                  .Append($"height:0;border-top:{Mm(strokeMm)} {WebUtility.HtmlEncode(line.LineType)} {WebUtility.HtmlEncode(line.Color)};")
                  .Append($"transform-origin:0 0;transform:rotate({angle.ToString("0.##", CultureInfo.InvariantCulture)}deg)\"></div>");
            }

            foreach (var table in page.TableItems)
            {
                sb.Append($"<table class=\"cpml\" style=\"left:{Mm(table.LeftMm)};top:{Mm(table.TopMm)};width:{Mm(table.WidthMm)}\">");
                if (table.ColumnWidthsMm.Count > 0)
                {
                    sb.Append("<colgroup>");
                    foreach (var cw in table.ColumnWidthsMm)
                        sb.Append($"<col style=\"width:{Mm(cw)}\">");
                    sb.Append("</colgroup>");
                }

                foreach (var row in table.Rows)
                {
                    sb.Append("<tr>");
                    var tag = row.IsHeader ? "th" : "td";
                    for (var c = 0; c < table.ColumnWidthsMm.Count; c++)
                    {
                        var cell = c < row.Cells.Count ? row.Cells[c] : null;
                        sb.Append($"<{tag} style=\"");
                        if (row.MinHeightMm is { } mh)
                            sb.Append($"height:{Mm(mh)};");
                        if (cell is not null)
                        {
                            sb.Append($"padding:{Mm(cell.PadYMm)} {Mm(cell.PadXMm)};");
                            AppendTextCss(sb, cell.Style);
                            sb.Append($"text-align:{cell.Style.Align};vertical-align:{cell.Style.VAlign};");
                        }
                        sb.Append("\">");
                        if (cell is not null)
                            sb.Append(WebUtility.HtmlEncode(cell.Text));
                        sb.Append($"</{tag}>");
                    }
                    sb.Append("</tr>");
                }

                sb.Append("</table>");
            }

            foreach (var bc in page.BarcodeItems)
            {
                var svg = Code128Encoder.BuildSvg(bc.Value, bc.HideText);
                if (svg.Length == 0) continue;
                var rot = Math.Abs(bc.Rotation) > 0.01
                    ? $"transform:rotate({bc.Rotation.ToString("0.##", CultureInfo.InvariantCulture)}deg);"
                    : "";
                sb.Append($"<div class=\"el\" style=\"left:{Mm(bc.LeftMm)};top:{Mm(bc.TopMm)};width:{Mm(bc.WidthMm)};height:{Mm(bc.HeightMm)};{rot}\">")
                  .Append(svg)
                  .Append("</div>");
            }

            foreach (var txt in page.TextItems)
            {
                var justify = txt.Style.Align switch { "center" => "center", "right" => "flex-end", _ => "flex-start" };
                var alignItems = txt.Style.VAlign switch { "middle" or "center" => "center", "bottom" => "flex-end", _ => "flex-start" };
                sb.Append($"<div class=\"el txt\" style=\"left:{Mm(txt.LeftMm)};top:{Mm(txt.TopMm)};width:{Mm(txt.WidthMm)};height:{Mm(txt.HeightMm)};")
                  .Append($"justify-content:{justify};align-items:{alignItems};text-align:{txt.Style.Align};");
                AppendTextCss(sb, txt.Style);
                sb.Append("\">").Append(WebUtility.HtmlEncode(txt.Text)).Append("</div>");
            }

            sb.Append("</div>");
        }

        if (duplicate)
        {
            // Long enough to read the notice.
            sb.Append("<script>setTimeout(function(){window.close()},5000)</script>");
        }
        else if (sentToPrinter is not null)
        {
            // 魔方 opened this window with window.open(), so the script may close it.
            sb.Append("<script>setTimeout(function(){window.close()},2000)</script>");
        }
        else if (id is not null)
        {
            sb.Append("<script>function lpPrint(){var b=document.getElementById('print'),m=document.getElementById('msg'),bar=document.getElementById('bar');")
              .Append("b.disabled=true;m.textContent='发送中… / Sending…';")
              .Append($"fetch('/preview/{id}/print',{{method:'POST'}}).then(function(r){{return r.text().then(function(t){{")
              .Append("bar.className=r.ok?'bar ok':'bar err';m.textContent=t;if(r.ok){setTimeout(function(){window.close()},2000)}else{b.disabled=false}})})")
              .Append(".catch(function(e){bar.className='bar err';m.textContent='LabelPrinter 未运行 / not running: '+e;b.disabled=false})}</script>");
        }

        sb.Append("</body></html>");
        return sb.ToString();
    }

    private static void AppendTextCss(StringBuilder sb, CainiaoTextStyle style)
    {
        var fam = style.FontFamily switch
        {
            "黑体" or "SimHei" => "SimHei,'Microsoft YaHei',sans-serif",
            _ => $"{WebUtility.HtmlEncode(style.FontFamily)},'Microsoft YaHei',sans-serif"
        };
        sb.Append($"font-family:{fam};font-size:{style.FontSizePt.ToString("0.##", CultureInfo.InvariantCulture)}pt;");
        if (style.Bold)
            sb.Append("font-weight:bold;");
    }
}
