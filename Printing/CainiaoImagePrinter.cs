using System.Drawing;
using System.Drawing.Printing;
using LabelPrinter.Services;

namespace LabelPrinter.Printing;

/// <summary>
/// Prints prepared 魔方/Cainiao pages through the printer's GDI driver. Each page gets its
/// exact paper size from the template (mm → 1/100 in) and zero margins, and is drawn from
/// the top-left of the printable area — the same anchoring as PdfPagePrinter, which matches
/// how MZL labels already come out on these printers. All pages of a task go out as one
/// spooler job so another job can't land in the middle of a batch.
/// </summary>
public static class CainiaoImagePrinter
{
    public static int MmToHundredthsInch(double mm) => (int)Math.Round(mm / 25.4 * 100);

    /// <summary>
    /// Where <paramref name="box"/> lands, in GDI page units (1/100 in), when
    /// <paramref name="page"/> is scaled uniformly to fit <paramref name="printable"/>.
    /// </summary>
    public static RectangleF Place(CainiaoPage page, CainiaoImageBox box, RectangleF printable)
    {
        var pageW = (float)(page.WidthMm / 25.4 * 100);
        var pageH = (float)(page.HeightMm / 25.4 * 100);
        var scale = Math.Min(printable.Width / pageW, printable.Height / pageH);
        if (scale <= 0 || float.IsNaN(scale) || float.IsInfinity(scale))
            throw new InvalidOperationException($"Printer draw area is unusable ({printable.Width}x{printable.Height}).");

        float H(double mm) => (float)(mm / 25.4 * 100) * scale;
        return new RectangleF(H(box.LeftMm), H(box.TopMm), H(box.WidthMm), H(box.HeightMm));
    }

    public static void Print(string printerName, CainiaoPreparedPrint prepared, string documentName)
    {
        if (prepared.Pages.Count == 0)
            throw new InvalidOperationException("Nothing to print.");

        using var doc = new PrintDocument();
        doc.PrinterSettings.PrinterName = printerName;
        if (!doc.PrinterSettings.IsValid)
            throw new InvalidOperationException($"Printer '{printerName}' is not available.");
        doc.DocumentName = documentName;
        doc.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);
        ApplyPageSettings(doc.DefaultPageSettings, prepared.Pages[0].Layout);

        var index = 0;
        // Pages of one task may differ in size/orientation (e.g. landscape A4 pick list + 4x6 label), so set each one.
        doc.QueryPageSettings += (_, e) =>
        {
            ApplyPageSettings(e.PageSettings, prepared.Pages[index].Layout);
            e.PageSettings.Margins = new Margins(0, 0, 0, 0);
        };
        doc.PrintPage += (_, e) =>
        {
            var page = prepared.Pages[index];
            var area = ResolveDrawArea(e);
            CainiaoPageRenderer.DrawPage(e.Graphics!, page.Layout, page.Images, area);

            index++;
            e.HasMorePages = index < prepared.Pages.Count;
        };

        // Shares PrintModel's process-wide gate: GDI printing isn't thread-safe and the REST /
        // MZL paths may be printing at the same moment.
        PrintModel.RunSerialized(doc.Print);
    }

    internal static void ApplyPageSettings(PageSettings settings, CainiaoPage page)
    {
        // Only full sheets (A4/Letter) use the driver's landscape mode: office drivers expect the
        // paper in portrait (width <= height) plus Landscape=true. Thermal drivers feed label stock
        // by the paper size as given, so a 100x50 label must stay 100 wide x 50 long, unrotated —
        // swapping it would make the driver feed 100 mm per label.
        var landscape = page.IsA4 && page.WidthMm > page.HeightMm;
        settings.Landscape = landscape;
        var w = MmToHundredthsInch(landscape ? page.HeightMm : page.WidthMm);
        var h = MmToHundredthsInch(landscape ? page.WidthMm : page.HeightMm);
        settings.PaperSize = new PaperSize("Label", w, h);
    }

    internal static RectangleF NormalizePrintableArea(RectangleF printable, bool landscape) =>
        landscape && printable.Height > printable.Width
            ? new RectangleF(0, 0, printable.Height, printable.Width)
            : new RectangleF(0, 0, printable.Width, printable.Height);

    private static RectangleF ResolveDrawArea(PrintPageEventArgs e)
    {
        var printable = e.PageSettings!.PrintableArea;
        if (printable.Width >= 1 && printable.Height >= 1)
            return NormalizePrintableArea(printable, e.PageSettings.Landscape);

        var margins = e.MarginBounds;
        if (margins.Width >= 1 && margins.Height >= 1)
            return new RectangleF(0, 0, margins.Width, margins.Height);

        return new RectangleF(0, 0, e.PageBounds.Width, e.PageBounds.Height);
    }
}
