using LabelPrinter.Services;
using Xunit;

namespace LabelPrinter.Tests;

public class CainiaoPreviewStoreTests
{
    private static CainiaoPage Page(string src, double w = 100, double h = 150) =>
        new(w, h, new[] { new CainiaoImageBox(0, 0, w, h, src) });

    [Fact]
    public void Stored_preview_renders_each_page_at_its_millimetre_size()
    {
        var store = new CainiaoPreviewStore();
        var id = store.Add(new[] { Page("http://x/1.png"), Page("http://x/2.png") });

        Assert.True(store.TryGetHtml(id, out var html));
        Assert.Contains("size: 100mm 150mm", html);
        Assert.Contains("src=\"http://x/1.png\"", html);
        Assert.Contains("src=\"http://x/2.png\"", html);
        Assert.Contains("width:100mm;height:150mm", html);
    }

    [Fact]
    public void Image_urls_are_html_escaped()
    {
        var store = new CainiaoPreviewStore();
        var id = store.Add(new[] { Page("http://x/a.png?a=1&b=\"2\"") });

        Assert.True(store.TryGetHtml(id, out var html));
        Assert.Contains("src=\"http://x/a.png?a=1&amp;b=&quot;2&quot;\"", html);
    }

    [Fact]
    public void Ids_are_url_safe_and_unknown_ids_are_not_found()
    {
        var store = new CainiaoPreviewStore();
        var id = store.Add(new[] { Page("http://x/1.png") });

        Assert.Matches("^[0-9a-f]{32}$", id);
        Assert.False(store.TryGetHtml("nope", out _));
    }

    [Fact]
    public void Page_offers_a_print_button_unless_it_was_already_sent()
    {
        var store = new CainiaoPreviewStore();
        var pending = store.Add(new[] { Page("http://x/1.png") }, "{}");
        var sent = store.Add(new[] { Page("http://x/1.png") }, "{}", sentToPrinter: "BIXOLON <XD3>");

        Assert.True(store.TryGetHtml(pending, out var pendingHtml));
        Assert.Contains($"/preview/{pending}/print", pendingHtml);
        Assert.Contains(".bar{display:none}", pendingHtml); // the button bar never reaches paper on Ctrl+P

        Assert.True(store.TryGetHtml(sent, out var sentHtml));
        Assert.Contains("BIXOLON &lt;XD3&gt;", sentHtml);
        Assert.Contains("window.close()", sentHtml);
        Assert.DoesNotContain("lpPrint", sentHtml);
    }

    [Fact]
    public void Oldest_previews_are_evicted_past_capacity()
    {
        var store = new CainiaoPreviewStore(capacity: 2);
        var first = store.Add(new[] { Page("http://x/1.png") });
        var second = store.Add(new[] { Page("http://x/2.png") });
        var third = store.Add(new[] { Page("http://x/3.png") });

        Assert.False(store.TryGetHtml(first, out _));
        Assert.True(store.TryGetHtml(second, out _));
        Assert.True(store.TryGetHtml(third, out _));
    }
}
