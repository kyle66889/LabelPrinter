using System.Text.Json;
using LabelPrinter.Services;
using Xunit;

namespace LabelPrinter.Tests;

public class CainiaoTemplateTests
{
    private static string Fixture() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "CUSTOME_IMG_38_zh.template"));

    private static JsonElement Data(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void Real_mofang_template_becomes_one_full_page_image()
    {
        var page = CainiaoTemplate.Parse(Fixture(), Data("""
            { "imgSrc": "http://b.fbdshipping.com/label/a/b_scale1.500_.png", "autoWidth": "100", "autoHeight": "150.0" }
            """));

        Assert.Equal(100, page.WidthMm);
        Assert.Equal(150, page.HeightMm);
        var img = Assert.Single(page.Images);
        Assert.Equal("http://b.fbdshipping.com/label/a/b_scale1.500_.png", img.Src);
        Assert.Equal(new CainiaoImageBox(0, 0, 100, 150, img.Src), img);
    }

    [Fact]
    public void Substituted_values_are_xml_escaped_so_query_strings_survive()
    {
        var page = CainiaoTemplate.Parse(Fixture(), Data("""
            { "imgSrc": "http://x/label.png?a=1&b=2", "autoWidth": 100, "autoHeight": 150 }
            """));

        Assert.Equal("http://x/label.png?a=1&b=2", Assert.Single(page.Images).Src);
    }

    [Fact]
    public void Tag_whitespace_and_nested_paths_are_supported()
    {
        const string template = """
            <page xmlns="http://cloudprint.cainiao.com/print" width="<%= _data.size.w %>" height="<%=_data.size.h%>">
              <layout><image src="<%= _data.img %>"/></layout>
            </page>
            """;

        var page = CainiaoTemplate.Parse(template, Data("""{ "size": { "w": 101.6, "h": 76.2 }, "img": "http://x/1.png" }"""));

        Assert.Equal(101.6, page.WidthMm, 3);
        Assert.Equal(76.2, page.HeightMm, 3);
        Assert.Equal(new CainiaoImageBox(0, 0, 101.6, 76.2, "http://x/1.png"), Assert.Single(page.Images));
    }

    [Fact]
    public void Layout_position_and_size_place_the_image_and_nested_layouts_add_offsets()
    {
        const string template = """
            <page xmlns="http://cloudprint.cainiao.com/print" width="100" height="150">
              <layout left="10" top="20" width="50" height="60"><image src="http://x/a.png"/></layout>
              <layout left="5" top="5"><layout left="1" top="2" width="3" height="4"><image src="http://x/b.png"/></layout></layout>
            </page>
            """;

        var page = CainiaoTemplate.Parse(template, null);

        Assert.Equal(new CainiaoImageBox(10, 20, 50, 60, "http://x/a.png"), page.Images[0]);
        Assert.Equal(new CainiaoImageBox(6, 7, 3, 4, "http://x/b.png"), page.Images[1]);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("barcode")]
    [InlineData("table")]
    public void Visible_elements_other_than_images_are_unsupported(string element)
    {
        var template = $"""
            <page xmlns="http://cloudprint.cainiao.com/print" width="100" height="150">
              <layout><{element}>x</{element}></layout>
            </page>
            """;

        var ex = Assert.Throws<CainiaoJobException>(() => CainiaoTemplate.Parse(template, null));
        Assert.Equal(CainiaoFailure.TemplateUnsupported, ex.Reason);
        Assert.Contains(element, ex.Message);
    }

    [Fact]
    public void Template_logic_that_cannot_be_evaluated_is_unsupported()
    {
        const string template = """
            <page width="100" height="150"><% if (_data.x) { %><layout><image src="http://x/a.png"/></layout><% } %></page>
            """;

        var ex = Assert.Throws<CainiaoJobException>(() => CainiaoTemplate.Parse(template, null));
        Assert.Equal(CainiaoFailure.TemplateUnsupported, ex.Reason);
    }

    [Theory]
    [InlineData("""{ "imgSrc": "http://x/a.png" }""")]                                    // no size
    [InlineData("""{ "imgSrc": "", "autoWidth": "100", "autoHeight": "150" }""")]          // empty image
    public void Missing_size_or_image_is_unsupported(string data)
    {
        var ex = Assert.Throws<CainiaoJobException>(() => CainiaoTemplate.Parse(Fixture(), Data(data)));
        Assert.Equal(CainiaoFailure.TemplateUnsupported, ex.Reason);
    }

    [Fact]
    public void A_page_without_any_image_is_unsupported()
    {
        const string template = """<page width="100" height="150"><layout/></page>""";

        var ex = Assert.Throws<CainiaoJobException>(() => CainiaoTemplate.Parse(template, null));
        Assert.Equal(CainiaoFailure.TemplateUnsupported, ex.Reason);
    }

    [Fact]
    public void Invalid_xml_is_unsupported()
    {
        var ex = Assert.Throws<CainiaoJobException>(() => CainiaoTemplate.Parse("<page width=\"1\"", null));
        Assert.Equal(CainiaoFailure.TemplateUnsupported, ex.Reason);
    }
}
