using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using LabelPrinter.Printing;
using LabelPrinter.Services;
using Xunit;

namespace LabelPrinter.Tests;

public class CainiaoJobRunnerTests
{
    private static string FixtureTemplate() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "CUSTOME_IMG_38_zh.template"));

    private static CainiaoPrintTask Task(string command) =>
        CainiaoProtocol.ReadPrintTask(JsonDocument.Parse(command).RootElement);

    internal static byte[] PngBytes(int w = 30, int h = 45)
    {
        using var bmp = new Bitmap(w, h);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.White);
            g.FillRectangle(Brushes.Black, 2, 2, w / 2, h / 2);
        }

        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    [Fact]
    public void Resolver_turns_each_document_into_one_page_from_its_template()
    {
        var fetched = new List<string>();
        var resolver = new CainiaoTaskResolver(url => { fetched.Add(url); return FixtureTemplate(); });

        var pages = resolver.Resolve(Task(CainiaoProtocolTests.RealPrintCommand));

        var page = Assert.Single(pages);
        Assert.Equal(100, page.WidthMm);
        Assert.Equal(150, page.HeightMm);
        Assert.Equal("http://b.fbdshipping.com/label/x_scale1.500_.png", Assert.Single(page.Images).Src);
    }

    [Fact]
    public void Resolver_caches_templates_and_merges_contents_of_one_document()
    {
        var calls = 0;
        var resolver = new CainiaoTaskResolver(_ => { calls++; return FixtureTemplate(); });
        var task = Task("""
            {"cmd":"print","task":{"documents":[
              {"contents":[
                {"templateURL":"http://x/t","data":{"imgSrc":"http://x/a.png","autoWidth":"100","autoHeight":"150"}},
                {"templateURL":"http://x/t","data":{"imgSrc":"http://x/b.png","autoWidth":"100","autoHeight":"150"}}]},
              {"contents":[
                {"templateURL":"http://x/t","data":{"imgSrc":"http://x/c.png","autoWidth":"100","autoHeight":"150"}}]}]}}
            """);

        var pages = resolver.Resolve(task);

        Assert.Equal(1, calls);
        Assert.Equal(2, pages.Count);
        Assert.Equal(new[] { "http://x/a.png", "http://x/b.png" }, pages[0].Images.Select(i => i.Src));
        Assert.Equal("http://x/c.png", Assert.Single(pages[1].Images).Src);
    }

    [Fact]
    public void Resolver_reports_template_download_failures_with_the_url()
    {
        var resolver = new CainiaoTaskResolver(_ => throw new HttpRequestException("404"));

        var ex = Assert.Throws<CainiaoJobException>(() => resolver.Resolve(Task(CainiaoProtocolTests.RealPrintCommand)));

        Assert.Equal(CainiaoFailure.TemplateFetchFailed, ex.Reason);
        Assert.EndsWith("CUSTOME_IMG_38_zh.template", ex.Target);
    }

    [Fact]
    public void Prepare_downloads_and_decodes_every_image()
    {
        var runner = new CainiaoJobRunner(
            new CainiaoTaskResolver(_ => FixtureTemplate()),
            fetchBytes: _ => PngBytes());

        using var prepared = runner.Prepare(Task(CainiaoProtocolTests.RealPrintCommand));

        var page = Assert.Single(prepared.Pages);
        var image = Assert.Single(page.Images);
        Assert.Equal(30, image.Width);
        Assert.Equal(45, image.Height);
    }

    [Fact]
    public void Prepare_reports_image_download_failures_with_the_url()
    {
        var runner = new CainiaoJobRunner(
            new CainiaoTaskResolver(_ => FixtureTemplate()),
            fetchBytes: _ => throw new HttpRequestException("timeout"));

        var ex = Assert.Throws<CainiaoJobException>(() => runner.Prepare(Task(CainiaoProtocolTests.RealPrintCommand)));

        Assert.Equal(CainiaoFailure.ImageFetchFailed, ex.Reason);
        Assert.Equal("http://b.fbdshipping.com/label/x_scale1.500_.png", ex.Target);
    }

    [Fact]
    public void ImageLoader_rejects_bytes_that_are_not_an_image_or_pdf()
    {
        var html = System.Text.Encoding.UTF8.GetBytes("<html>login required</html>");

        var ex = Assert.Throws<CainiaoJobException>(() => CainiaoImageLoader.Decode(html, "http://x/a.png"));

        Assert.Equal(CainiaoFailure.ImageFetchFailed, ex.Reason);
    }

    [Fact]
    public void ImageLoader_renders_pdf_images_with_pdfium()
    {
        var pdf = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "mzl-waybill-blank-bug.pdf"));

        using var image = CainiaoImageLoader.Decode(pdf, "http://x/a.pdf");

        Assert.True(image.Width > 100 && image.Height > 100);
    }

    [Theory]
    [InlineData(100, 394)]   // 4 in
    [InlineData(150, 591)]   // 6 in
    [InlineData(25.4, 100)]
    public void Millimetres_convert_to_hundredths_of_an_inch(double mm, int expected)
    {
        Assert.Equal(expected, CainiaoImagePrinter.MmToHundredthsInch(mm));
    }

    [Fact]
    public void Layout_scales_the_page_into_the_printable_area_from_the_top_left()
    {
        var page = new CainiaoPage(100, 150, new[] { new CainiaoImageBox(10, 20, 50, 60, "x") });
        // Printable area exactly 4x6in (hundredths): scale 1.
        var rect = CainiaoImagePrinter.Place(page, page.Images[0], new RectangleF(0, 0, 393.7f, 590.55f));

        Assert.Equal(39.37f, rect.X, 0.05f);
        Assert.Equal(78.74f, rect.Y, 0.05f);
        Assert.Equal(196.85f, rect.Width, 0.05f);
        Assert.Equal(236.22f, rect.Height, 0.05f);

        // A smaller printable area shrinks everything by the limiting dimension.
        var half = CainiaoImagePrinter.Place(page, page.Images[0], new RectangleF(0, 0, 196.85f, 600f));
        Assert.Equal(98.43f, half.Width, 0.05f);
    }
}
