using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using LabelPrinter.Services;

namespace LabelPrinter.Printing;

/// <summary>
/// Renders a <see cref="CainiaoPage"/> (images, lines, bordered tables, Code 128 barcodes, and text)
/// onto any GDI+ <see cref="Graphics"/> surface — used both by <see cref="CainiaoImagePrinter"/>
/// and for off-screen bitmap rendering / unit tests.
/// </summary>
public static class CainiaoPageRenderer
{
    private const float MmPerInch = 25.4f;
    private const float PtPerInch = 72f;
    private const float PxPerInch = 96f;

    /// <summary>
    /// Draws <paramref name="page"/> scaled uniformly to fit <paramref name="printable"/> (in GDI page units,
    /// typically 1/100 inch from <see cref="System.Drawing.Printing.PrintDocument"/>, or pixels for a bitmap).
    /// </summary>
    public static void DrawPage(
        Graphics g,
        CainiaoPage page,
        IReadOnlyList<Image> images,
        RectangleF printable,
        float unitsPerInch = 100f)
    {
        var pageW = (float)(page.WidthMm / MmPerInch * unitsPerInch);
        var pageH = (float)(page.HeightMm / MmPerInch * unitsPerInch);
        var scale = Math.Min(printable.Width / pageW, printable.Height / pageH);
        if (scale <= 0 || float.IsNaN(scale) || float.IsInfinity(scale))
            throw new InvalidOperationException($"Printer draw area is unusable ({printable.Width}x{printable.Height}).");

        var mmToUnits = (unitsPerInch / MmPerInch) * scale;
        var originX = printable.X;
        var originY = printable.Y;

        float X(double mm) => originX + (float)mm * mmToUnits;
        float Y(double mm) => originY + (float)mm * mmToUnits;
        float S(double mm) => (float)mm * mmToUnits;

        var saved = g.Save();
        try
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            // 1. Pre-rendered images
            var imgCount = Math.Min(page.Images.Count, images.Count);
            for (var i = 0; i < imgCount; i++)
            {
                var box = page.Images[i];
                g.DrawImage(images[i], new RectangleF(X(box.LeftMm), Y(box.TopMm), S(box.WidthMm), S(box.HeightMm)));
            }

            // 2. Lines
            foreach (var line in page.LineItems)
                DrawLine(g, line, X, Y, S);

            // 3. Tables
            foreach (var table in page.TableItems)
                DrawTable(g, table, X, Y, S, scale, unitsPerInch);

            // 4. Barcodes
            foreach (var bc in page.BarcodeItems)
                DrawBarcode(g, bc, X, Y, S, scale, unitsPerInch);

            // 5. Text boxes
            foreach (var txt in page.TextItems)
                DrawTextBox(g, txt, X, Y, S, scale, unitsPerInch);
        }
        finally
        {
            g.Restore(saved);
        }
    }

    /// <summary>Renders a <see cref="CainiaoPage"/> onto an off-screen white bitmap at <paramref name="dpi"/>.</summary>
    public static Bitmap RenderToBitmap(CainiaoPage page, IReadOnlyList<Image>? images = null, int dpi = 200)
    {
        var pxW = Math.Max(1, (int)Math.Round(page.WidthMm / MmPerInch * dpi));
        var pxH = Math.Max(1, (int)Math.Round(page.HeightMm / MmPerInch * dpi));
        var bmp = new Bitmap(pxW, pxH);
        bmp.SetResolution(dpi, dpi);
        using var g = Graphics.FromImage(bmp);
        g.PageUnit = GraphicsUnit.Pixel;
        g.Clear(Color.White);
        DrawPage(g, page, images ?? Array.Empty<Image>(), new RectangleF(0, 0, pxW, pxH), unitsPerInch: dpi);
        return bmp;
    }

    private static void DrawLine(Graphics g, CainiaoLine line, Func<double, float> X, Func<double, float> Y, Func<double, float> S)
    {
        var widthMm = Math.Max(0.2, line.LineWidthPx * (MmPerInch / PxPerInch));
        using var pen = new Pen(ParseColor(line.Color), S(widthMm));
        if (line.LineType.Equals("dashed", StringComparison.OrdinalIgnoreCase))
            pen.DashStyle = DashStyle.Dash;
        else if (line.LineType.Equals("dotted", StringComparison.OrdinalIgnoreCase))
            pen.DashStyle = DashStyle.Dot;
        g.DrawLine(pen, X(line.StartXMm), Y(line.StartYMm), X(line.EndXMm), Y(line.EndYMm));
    }

    private static void DrawTable(
        Graphics g,
        CainiaoTable table,
        Func<double, float> X,
        Func<double, float> Y,
        Func<double, float> S,
        float scale,
        float unitsPerInch)
    {
        if (table.Rows.Count == 0 || table.ColumnWidthsMm.Count == 0)
            return;

        using var borderPen = new Pen(Color.Black, Math.Max(0.5f, S(0.25)));
        var curY = table.TopMm;

        foreach (var row in table.Rows)
        {
            var rowH = CainiaoTemplate.MeasureTableRowHeightMm(table, row);
            var curX = table.LeftMm;

            for (var c = 0; c < table.ColumnWidthsMm.Count; c++)
            {
                var colW = table.ColumnWidthsMm[c];
                var cellRect = new RectangleF(X(curX), Y(curY), S(colW), S(rowH));
                g.DrawRectangle(borderPen, cellRect.X, cellRect.Y, cellRect.Width, cellRect.Height);

                if (c < row.Cells.Count)
                {
                    var cell = row.Cells[c];
                    if (!string.IsNullOrEmpty(cell.Text))
                    {
                        var padX = S(cell.PadXMm);
                        var padY = S(cell.PadYMm);
                        var inner = new RectangleF(
                            cellRect.X + padX,
                            cellRect.Y + padY,
                            Math.Max(1f, cellRect.Width - padX * 2),
                            Math.Max(1f, cellRect.Height - padY * 2));

                        var emUnits = (float)(cell.Style.FontSizePt / PtPerInch * unitsPerInch) * scale;
                        using var font = CreateFontWithSize(cell.Style, emUnits);
                        // Clip inside cell bounds so text can never bleed across borders into adjacent rows/columns.
                        using var fmt = CreateStringFormat(cell.Style, wrap: true, clip: true);
                        g.DrawString(cell.Text, font, Brushes.Black, inner, fmt);
                    }
                }

                curX += colW;
            }

            curY += rowH;
        }
    }

    private static void DrawBarcode(
        Graphics g,
        CainiaoBarcodeBox bc,
        Func<double, float> X,
        Func<double, float> Y,
        Func<double, float> S,
        float scale,
        float unitsPerInch)
    {
        if (string.IsNullOrWhiteSpace(bc.Value))
            return;

        var modules = Code128Encoder.Encode(bc.Value);
        if (modules.Length == 0)
            return;

        var rect = new RectangleF(X(bc.LeftMm), Y(bc.TopMm), S(bc.WidthMm), S(bc.HeightMm));
        if (rect.Width <= 0 || rect.Height <= 0)
            return;

        var state = g.Save();
        try
        {
            // Bars must be crisp with zero anti-aliasing blur for scanner readability.
            g.SmoothingMode = SmoothingMode.None;

            if (Math.Abs(bc.Rotation) > 0.01)
            {
                var cx = rect.X + rect.Width / 2f;
                var cy = rect.Y + rect.Height / 2f;
                g.TranslateTransform(cx, cy);
                g.RotateTransform((float)bc.Rotation);
                g.TranslateTransform(-cx, -cy);
            }

            var textGap = bc.HideText ? 0f : S(0.8);
            var textReserveH = bc.HideText ? 0f : Math.Min(rect.Height * 0.30f, S(5.2));
            var barH = Math.Max(1f, rect.Height - textReserveH - textGap);

            const int quiet = 10;
            var totalModules = modules.Length + quiet * 2;
            // Printer Graphics report the device DPI; page units are 1/unitsPerInch inch.
            var dotsPerUnit = g.DpiX / unitsPerInch;
            var (moduleW, startX) = LayoutModules(rect.X, rect.Width, totalModules, dotsPerUnit);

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

                var bx = startX + (quiet + start) * moduleW;
                var bw = (i - start) * moduleW;
                g.FillRectangle(Brushes.Black, bx, rect.Y, bw, barH);
            }

            if (!bc.HideText)
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                var pt = Math.Clamp(bc.HeightMm * 0.32, 7.0, 9.5);
                var emUnits = (float)(pt / PtPerInch * unitsPerInch) * scale;
                using var font = new Font(CainiaoTemplate.ResolveFontFamily("Arial"), Math.Max(1f, emUnits), FontStyle.Regular, GraphicsUnit.World);
                using var fmt = new StringFormat(StringFormat.GenericTypographic)
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Near,
                    FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip
                };
                var textRect = new RectangleF(rect.X, rect.Y + barH + textGap, rect.Width, textReserveH);
                g.DrawString(bc.Value, font, Brushes.Black, textRect, fmt);
            }
        }
        finally
        {
            g.Restore(state);
        }
    }

    /// <summary>
    /// Module width and left edge for a barcode in a box <paramref name="width"/> units wide.
    /// Each module is a whole number of printer dots (e.g. 3 dots at 203 dpi) so every bar and
    /// space keeps its exact 1:2:3:4 ratio — fractional widths snap to 3 or 4 dots unevenly and
    /// hurt scanning. The symbol is centred in the box and starts on a dot boundary. When the box
    /// is narrower than one dot per module, falls back to stretching it across the box.
    /// </summary>
    internal static (float ModuleWidth, float StartX) LayoutModules(float x, float width, int totalModules, float dotsPerUnit)
    {
        var stretched = width / totalModules;
        if (dotsPerUnit <= 0 || float.IsNaN(dotsPerUnit) || float.IsInfinity(dotsPerUnit))
            return (stretched, x);

        var dots = MathF.Floor(width * dotsPerUnit / totalModules + 0.001f);
        if (dots < 1)
            return (stretched, x);

        var moduleW = dots / dotsPerUnit;
        var start = x + (width - moduleW * totalModules) / 2f;
        start = MathF.Round(start * dotsPerUnit) / dotsPerUnit;
        return (moduleW, start);
    }

    private static void DrawTextBox(
        Graphics g,
        CainiaoTextBox txt,
        Func<double, float> X,
        Func<double, float> Y,
        Func<double, float> S,
        float scale,
        float unitsPerInch)
    {
        if (string.IsNullOrEmpty(txt.Text))
            return;

        var rect = new RectangleF(X(txt.LeftMm), Y(txt.TopMm), S(txt.WidthMm), S(txt.HeightMm));
        var emUnits = (float)(txt.Style.FontSizePt / PtPerInch * unitsPerInch) * scale;

        // Short single-line labels (like "Pick Area :" or "客户标识:") often have editor boxes within ~1mm
        // of their measured text width; allow slight overhang instead of breaking onto two lines.
        var singleLineMm = txt.Style.FontSizePt * (MmPerInch / PtPerInch) * 1.25;
        var singleLineBox = txt.HeightMm < singleLineMm * 1.75 && !txt.Text.Contains('\n');

        using var font = CreateFontWithSize(txt.Style, emUnits);
        if (singleLineBox)
        {
            using var fmtNoWrap = CreateStringFormat(txt.Style, wrap: false, clip: false);
            var measured = g.MeasureString(txt.Text, font, new PointF(0, 0), fmtNoWrap);
            if (measured.Width <= rect.Width * 1.12f)
            {
                g.DrawString(txt.Text, font, Brushes.Black, rect, fmtNoWrap);
                return;
            }

            // Long value inside a single-line box (e.g. multi-carrier list): shrink font so it fits cleanly
            // inside the box (single line if >= 9pt, otherwise wrapped at ~55% size so 2 lines fit inside rect.Height).
            var fitRatio = rect.Width / Math.Max(1f, measured.Width);
            var fitPt = txt.Style.FontSizePt * fitRatio;
            if (fitPt >= 8.5)
            {
                var fitEm = (float)(fitPt / PtPerInch * unitsPerInch) * scale;
                using var fitFont = CreateFontWithSize(txt.Style, fitEm);
                g.DrawString(txt.Text, fitFont, Brushes.Black, rect, fmtNoWrap);
                return;
            }

            var wrapPt = Math.Clamp(txt.Style.FontSizePt * 0.55, 7.0, 10.0);
            var wrapEm = (float)(wrapPt / PtPerInch * unitsPerInch) * scale;
            using var wrapFont = CreateFontWithSize(txt.Style, wrapEm);
            using var fmtClip = CreateStringFormat(txt.Style, wrap: true, clip: true);
            g.DrawString(txt.Text, wrapFont, Brushes.Black, rect, fmtClip);
            return;
        }

        using var fmt = CreateStringFormat(txt.Style, wrap: true, clip: false);
        g.DrawString(txt.Text, font, Brushes.Black, rect, fmt);
    }

    private static Font CreateFontWithSize(CainiaoTextStyle style, float emWorldUnits) =>
        new(CainiaoTemplate.ResolveFontFamily(style.FontFamily), Math.Max(1f, emWorldUnits),
            style.Bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.World);

    private static StringFormat CreateStringFormat(CainiaoTextStyle style, bool wrap, bool clip)
    {
        var fmt = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = style.Align switch
            {
                "center" => StringAlignment.Center,
                "right" => StringAlignment.Far,
                _ => StringAlignment.Near
            },
            LineAlignment = style.VAlign switch
            {
                "middle" or "center" => StringAlignment.Center,
                "bottom" => StringAlignment.Far,
                _ => StringAlignment.Near
            },
            Trimming = StringTrimming.None
        };

        if (!clip)
            fmt.FormatFlags |= StringFormatFlags.NoClip;
        if (!wrap)
            fmt.FormatFlags |= StringFormatFlags.NoWrap;
        return fmt;
    }

    private static Color ParseColor(string? color)
    {
        if (string.IsNullOrWhiteSpace(color))
            return Color.Black;
        try
        {
            var c = color.Trim();
            if (c.StartsWith('#') && c.Length == 4)
                c = $"#{c[1]}{c[1]}{c[2]}{c[2]}{c[3]}{c[3]}";
            return ColorTranslator.FromHtml(c);
        }
        catch
        {
            return Color.Black;
        }
    }
}
