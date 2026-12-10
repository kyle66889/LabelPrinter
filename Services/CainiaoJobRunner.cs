using System.Drawing;
using System.Drawing.Imaging;
using LabelPrinter.Printing;

namespace LabelPrinter.Services;

/// <summary>
/// Turns a print task into pages by downloading and reading each content's template.
/// Templates are cached for a few seconds: a packing line sends the same template URL for
/// every label. Kept short so a template 魔方 changes at the same URL is used within
/// <see cref="DefaultCacheFor"/> (the fetcher revalidates with the server after that).
/// </summary>
public sealed class CainiaoTaskResolver
{
    private readonly Func<string, string> _fetchText;
    private readonly TimeSpan _cacheFor;
    private readonly Dictionary<string, (string Text, DateTime At)> _cache = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public CainiaoTaskResolver(Func<string, string> fetchText, TimeSpan? cacheFor = null)
    {
        _fetchText = fetchText;
        _cacheFor = cacheFor ?? DefaultCacheFor;
    }

    public static readonly TimeSpan DefaultCacheFor = TimeSpan.FromSeconds(30);

    /// <summary>One or more pages per document (splitable templates may span pages); contents of one document merge onto its page.</summary>
    public IReadOnlyList<CainiaoPage> Resolve(CainiaoPrintTask task) =>
        ResolveByDocument(task).SelectMany(d => d).ToList();

    /// <summary>The same pages as <see cref="Resolve"/>, grouped by the task document they come from (in order).</summary>
    public IReadOnlyList<IReadOnlyList<CainiaoPage>> ResolveByDocument(CainiaoPrintTask task)
    {
        var pages = new List<IReadOnlyList<CainiaoPage>>(task.Documents.Count);
        foreach (var document in task.Documents)
        {
            if (document.Contents.Count == 1)
            {
                var content = document.Contents[0];
                pages.Add(CainiaoTemplate.ParsePages(FetchTemplate(content.TemplateUrl), content.Data));
                continue;
            }

            var docPages = new List<CainiaoPage>();
            foreach (var content in document.Contents)
            {
                var parsedPages = CainiaoTemplate.ParsePages(FetchTemplate(content.TemplateUrl), content.Data);
                if (docPages.Count == 0)
                {
                    docPages.AddRange(parsedPages);
                }
                else if (SamePageSize(docPages[0], parsedPages[0]))
                {
                    var first = parsedPages[0];
                    docPages[0] = Merge(docPages[0], first);
                    for (var i = 1; i < parsedPages.Count; i++)
                        docPages.Add(parsedPages[i]);
                }
                else
                {
                    // Different paper sizes or orientations inside one document must stay separate pages.
                    docPages.AddRange(parsedPages);
                }
            }

            pages.Add(docPages);
        }

        return pages;
    }

    private static bool SamePageSize(CainiaoPage a, CainiaoPage b) =>
        Math.Abs(a.WidthMm - b.WidthMm) <= 0.5 && Math.Abs(a.HeightMm - b.HeightMm) <= 0.5;

    private static CainiaoPage Merge(CainiaoPage a, CainiaoPage b) => a with
    {
        Images = a.Images.Concat(b.Images).ToList(),
        Texts = a.TextItems.Concat(b.TextItems).ToList(),
        Barcodes = a.BarcodeItems.Concat(b.BarcodeItems).ToList(),
        Lines = a.LineItems.Concat(b.LineItems).ToList(),
        Tables = a.TableItems.Concat(b.TableItems).ToList()
    };

    private string FetchTemplate(string url)
    {
        lock (_gate)
        {
            if (_cache.TryGetValue(url, out var hit) && DateTime.UtcNow - hit.At < _cacheFor)
                return hit.Text;
        }

        string text;
        try
        {
            text = _fetchText(url);
        }
        catch (Exception ex)
        {
            throw new CainiaoJobException(CainiaoFailure.TemplateFetchFailed, ex.Message, url, ex);
        }

        lock (_gate)
            _cache[url] = (text, DateTime.UtcNow);
        return text;
    }
}

/// <summary>
/// A page ready to print: its layout plus one decoded image per <see cref="CainiaoPage.Images"/> entry.
/// <paramref name="DocumentIndex"/> is the task document it came from (0-based).
/// </summary>
public sealed record CainiaoPreparedPage(CainiaoPage Layout, IReadOnlyList<Image> Images, int DocumentIndex = 0);

/// <summary>Decoded pages for one task. Owns the bitmaps — dispose after printing.</summary>
public sealed class CainiaoPreparedPrint : IDisposable
{
    public IReadOnlyList<CainiaoPreparedPage> Pages { get; }

    public CainiaoPreparedPrint(IReadOnlyList<CainiaoPreparedPage> pages) => Pages = pages;

    public void Dispose()
    {
        foreach (var page in Pages)
            foreach (var image in page.Images)
                image.Dispose();
    }
}

/// <summary>Downloads everything a task needs before the printer slot is taken, so a slow download never blocks other jobs.</summary>
public sealed class CainiaoJobRunner
{
    private readonly CainiaoTaskResolver _resolver;
    private readonly Func<string, byte[]> _fetchBytes;

    public CainiaoJobRunner(CainiaoTaskResolver resolver, Func<string, byte[]> fetchBytes)
    {
        _resolver = resolver;
        _fetchBytes = fetchBytes;
    }

    public CainiaoPreparedPrint Prepare(CainiaoPrintTask task)
    {
        var prepared = new List<CainiaoPreparedPage>();
        try
        {
            var byDocument = _resolver.ResolveByDocument(task);
            foreach (var (layout, docIndex) in byDocument.SelectMany((pages, d) => pages.Select(p => (p, d))))
            {
                var images = new List<Image>(layout.Images.Count);
                prepared.Add(new CainiaoPreparedPage(layout, images, docIndex));
                foreach (var box in layout.Images)
                {
                    byte[] bytes;
                    try
                    {
                        bytes = _fetchBytes(box.Src);
                    }
                    catch (Exception ex)
                    {
                        throw new CainiaoJobException(CainiaoFailure.ImageFetchFailed, ex.Message, box.Src, ex);
                    }

                    images.Add(CainiaoImageLoader.Decode(bytes, box.Src));
                }
            }

            return new CainiaoPreparedPrint(prepared);
        }
        catch
        {
            new CainiaoPreparedPrint(prepared).Dispose();
            throw;
        }
    }
}

/// <summary>Decodes a downloaded &lt;image&gt; source: PNG/JPEG/GIF/BMP directly, PDF via PDFium (first page).</summary>
public static class CainiaoImageLoader
{
    public static Image Decode(byte[] bytes, string src)
    {
        if (IsPdf(bytes))
        {
            List<Image> pages;
            try
            {
                (pages, _) = PdfPagePrinter.RenderPages(bytes);
            }
            catch (Exception ex)
            {
                throw new CainiaoJobException(CainiaoFailure.ImageFetchFailed, $"PDF could not be rendered: {ex.Message}", src, ex);
            }

            for (var i = 1; i < pages.Count; i++)
                pages[i].Dispose();
            return pages[0];
        }

        if (!IsRasterImage(bytes))
            throw new CainiaoJobException(
                CainiaoFailure.ImageFetchFailed,
                $"downloaded {bytes.Length} bytes are not an image (PNG/JPEG/GIF/BMP/PDF)",
                src);

        try
        {
            using var ms = new MemoryStream(bytes);
            using var loaded = Image.FromStream(ms);
            // Copy so the bitmap doesn't depend on the (disposed) stream.
            return new Bitmap(loaded);
        }
        catch (Exception ex)
        {
            throw new CainiaoJobException(CainiaoFailure.ImageFetchFailed, $"image could not be decoded: {ex.Message}", src, ex);
        }
    }

    private static bool IsPdf(byte[] b) => b.Length > 4 && b[0] == '%' && b[1] == 'P' && b[2] == 'D' && b[3] == 'F';

    private static bool IsRasterImage(byte[] b) =>
        b.Length > 8 && (
            (b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G') ||
            (b[0] == 0xFF && b[1] == 0xD8) ||
            (b[0] == 'G' && b[1] == 'I' && b[2] == 'F') ||
            (b[0] == 'B' && b[1] == 'M'));
}
