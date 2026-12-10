using System.Text.Json;
using LabelPrinter.Printing;
using LabelPrinter.Services;
using Xunit;

namespace LabelPrinter.Tests;

public class CainiaoTemplateTests
{
    private static string Fixture(string name = "CUSTOME_IMG_38_zh.template") =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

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
    public void Values_inside_cdata_are_not_double_escaped()
    {
        const string template = """
            <page xmlns="http://cloudprint.cainiao.com/print" width="100" height="150">
              <layout width="80" height="10" left="5" top="5">
                <text style="fontFamily:Arial;fontSize:12;"><![CDATA[<%=_data.sku%>]]></text>
              </layout>
            </page>
            """;

        var page = CainiaoTemplate.Parse(template, Data("""{ "sku": "A&B <C> \"D\"" }"""));

        Assert.Equal("A&B <C> \"D\"", Assert.Single(page.TextItems).Text);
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
    [InlineData("rect")]
    [InlineData("ellipse")]
    public void Unknown_visible_elements_are_unsupported(string element)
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
    public void A_page_without_any_content_is_unsupported()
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

    [Fact]
    public void Real_mofang_distributeOrder_pick_list_parses_renders_and_previews()
    {
        var data = Data("""
            {
              "distributionNumber": "P2658921",
              "userType": "one order",
              "distributionChannelTL": "UPSFLP, OntracGround",
              "distributionArea": "A area - 1 row",
              "instructionsTypeTL": "Spontaneous parcel",
              "sendQuantity": "51",
              "quantity": "51",
              "createDate": "12/11/2026 03:29:08",
              "items": [
                { "sku": "EFDELTA3C+10KQI1-US", "enProductName": "Portable Power Station", "UPC": "123456789012", "quantity": "12", "shelfCode": "fQ-02", "barCode": "BEIZZBJJ", "fnsku": "X001ABC", "extraBarcode1": "", "userCode": "UF00073" },
                { "sku": "ZMR620-B-US&NCBOX", "enProductName": "Power Bank & Cable", "UPC": "987654321098", "quantity": "39", "shelfCode": "FQ-11", "barCode": "2HKAM6QJ", "fnsku": "", "extraBarcode1": "", "userCode": "UF00073" }
              ]
            }
            """);

        var pages = CainiaoTemplate.ParsePages(Fixture("distributeOrder_4_v4_en.template"), data);

        var page = Assert.Single(pages);
        Assert.Equal(297, page.WidthMm);
        Assert.Equal(210, page.HeightMm);
        Assert.Single(page.BarcodeItems);
        Assert.Equal("P2658921", page.BarcodeItems[0].Value);
        var table = Assert.Single(page.TableItems);
        Assert.Equal(3, table.Rows.Count); // 1 header + 2 items
        Assert.Equal("ZMR620-B-US&NCBOX", table.Rows[2].Cells[0].Text);

        using var bmp = CainiaoPageRenderer.RenderToBitmap(page, dpi: 150);
        Assert.False(PdfPagePrinter.IsMostlyBlank(bmp));

        var html = CainiaoPreviewStore.BuildHtml(pages);
        Assert.Contains("Pick List", html);
        Assert.Contains("EFDELTA3C+10KQI1-US", html);
        Assert.Contains("<svg", html);
    }

    [Fact]
    public void Splitable_pick_list_table_paginates_and_repeats_table_header()
    {
        var items = Enumerable.Range(1, 35).Select(i => new
        {
            sku = $"SKU-LONG-ITEM-{i:D3}",
            enProductName = $"Portable Power Station Model {i}",
            UPC = $"00000000{i:D4}",
            quantity = $"{i}",
            shelfCode = $"A-{i:D2}",
            barCode = $"BC{i:D6}",
            fnsku = $"FN{i:D6}",
            extraBarcode1 = "",
            userCode = "UF00073"
        });
        var data = Data(JsonSerializer.Serialize(new
        {
            distributionNumber = "P2658999",
            userType = "one order",
            distributionChannelTL = "UPS",
            distributionArea = "Area A",
            instructionsTypeTL = "Normal",
            sendQuantity = "35",
            quantity = "630",
            createDate = "12/11/2026",
            items
        }));

        var pages = CainiaoTemplate.ParsePages(Fixture("distributeOrder_4_v4_en.template"), data);

        Assert.True(pages.Count >= 2, $"Expected multiple pages for 35 items, got {pages.Count}");
        // Every page repeats the header row and together all 35 data rows are preserved.
        Assert.All(pages, p => Assert.True(p.TableItems[0].Rows[0].IsHeader));
        Assert.Equal(35, pages.Sum(p => p.TableItems[0].Rows.Count - 1));
    }

    [Fact]
    public void All_other_real_mofang_templates_parse_and_render_non_blank()
    {
        var cases = new (string File, string Json)[]
        {
            ("chuKu_1_v2_zh.template", """
                {
                  "instructionNumber": "MKIS3064775637", "numberCode": "1",
                  "contactName": "Lowell Austin", "phoneNumber": "7042138795",
                  "uspsNumber": "9400111899223", "channelCodeTl": "FedEx Ground",
                  "nickName": "EcoFlow", "distributionNumber": "P2658921",
                  "details": [{ "upcBarcode": "EFDELTA3C", "shelfCode": "fQ-02", "quantity": "1", "skuCode": "SKU1", "productName": "套装商品" }]
                }
                """),
            ("feiYangChuKu_3_v4_zh.template", """
                {
                  "instructionNumber": "MKIS3064775637", "distributionNumber": "P2658921",
                  "nickName": "EcoFlow", "userCode": "UF00073", "instructionsTypeTL": "自发包裹",
                  "contactName": "Lowell Austin", "phoneNumber": "7042138795",
                  "theThirdNumber": "TEAPPLIX-2385782020", "createDate": "12/10/2026", "userRemark": "Handle with care",
                  "details": [{ "upcBarcode": "EFDELTA3C", "UPC": "123456", "quantity": "2", "shelfCode": "fQ-02", "fnsku": "X1", "extraBarcode1": "", "extraBarcode2": "" }]
                }
                """),
            ("18_distributeOrderBoxNumber_v2_en.template", """
                { "instructionNumber": "MKIS3064775637", "numberCode": "12", "distributionNumber": "P2658921", "sku": "EFDELTA3C*1" }
                """),
            ("slmQingDianLabel_6_v1_en.template", """
                { "nickName": "FBD Testing", "printDate": "2026-12-10", "containerNumber": "CTN-001", "upcBarcode": "SKU-998877", "receiveBatch": "ST261210-001" }
                """),
            ("10_upcBarcode_v2_zh.template", """
                { "barcodeList": [
                  { "barcodeLeft": "10", "barcodeTop": "10", "upcBarcode": "TEST123456", "markLeft": "10", "markTop": "25", "mark": "TEST ITEM 1" },
                  { "barcodeLeft": "80", "barcodeTop": "10", "upcBarcode": "TEST654321", "markLeft": "80", "markTop": "25", "mark": "TEST ITEM 2" }
                ] }
                """)
        };

        foreach (var (file, json) in cases)
        {
            var pages = CainiaoTemplate.ParsePages(Fixture(file), Data(json));
            Assert.NotEmpty(pages);
            using var bmp = CainiaoPageRenderer.RenderToBitmap(pages[0], dpi: 150);
            Assert.False(PdfPagePrinter.IsMostlyBlank(bmp), $"{file} rendered blank");
        }
    }

    [Fact]
    public void Code128_encoder_produces_valid_modules_and_svg()
    {
        var modules = Code128Encoder.Encode("P2658921");
        // Starts with StartB (211214 -> first 2 true) and ends with Stop (2331112 -> last 2 true).
        Assert.NotEmpty(modules);
        Assert.True(modules[0] && modules[1] && !modules[2]);
        Assert.True(modules[^1] && modules[^2] && !modules[^3]);
        // Code C compresses the 6 digits "265892" + "1" cleanly into fewer modules than pure Code B.
        Assert.True(modules.Length < 11 * 11);

        var svg = Code128Encoder.BuildSvg("P2658921", hideText: false);
        Assert.Contains("<svg", svg);
        Assert.Contains("P2658921", svg);
    }

    [Fact]
    public void Css_style_values_are_sanitized_against_injection_in_preview_html()
    {
        const string template = """
            <page xmlns="http://cloudprint.cainiao.com/print" width="100" height="150">
              <line startX="0" startY="10" endX="100" endY="10" style="lineType:solid;background:url(x);lineColor:#000;position:fixed;" />
              <layout left="0" top="20" width="100" height="10">
                <text style="fontFamily:Arial;color:red;align:center;evil:1;valign:middle;">Hello</text>
              </layout>
            </page>
            """;

        var pages = CainiaoTemplate.ParsePages(template, null);
        var line = Assert.Single(pages[0].LineItems);
        Assert.Equal("#000", line.Color);
        Assert.Equal("solid", line.LineType);
        var text = Assert.Single(pages[0].TextItems);
        Assert.Equal("Arial", text.Style.FontFamily);
        Assert.Equal("center", text.Style.Align);
        Assert.Equal("middle", text.Style.VAlign);

        // Even with malicious single-token values (no semicolons), invalid tokens fall back to safe defaults.
        const string sneaky = """
            <page xmlns="http://cloudprint.cainiao.com/print" width="100" height="150">
              <line startX="0" startY="10" endX="100" endY="10" style="lineType:expression(1);lineColor:url(evil)" />
              <layout left="0" top="20" width="100" height="10">
                <text style="fontFamily:Arial)url(x;align:evil();valign:bad()">Hi</text>
              </layout>
            </page>
            """;

        var safePages = CainiaoTemplate.ParsePages(sneaky, null);
        Assert.Equal("solid", safePages[0].LineItems[0].LineType);
        Assert.Equal("#000", safePages[0].LineItems[0].Color);
        Assert.Equal("Arial", safePages[0].TextItems[0].Style.FontFamily);
        Assert.Equal("left", safePages[0].TextItems[0].Style.Align);
        Assert.Equal("top", safePages[0].TextItems[0].Style.VAlign);

        var html = CainiaoPreviewStore.BuildHtml(safePages);
        Assert.DoesNotContain("expression(", html);
        Assert.DoesNotContain("url(evil)", html);
    }

    [Fact]
    public void Landscape_pages_configure_landscape_settings_and_swap_portrait_printable_area()
    {
        var landscapePage = new CainiaoPage(297, 210, Array.Empty<CainiaoImageBox>());
        var settings = new System.Drawing.Printing.PageSettings();
        CainiaoImagePrinter.ApplyPageSettings(settings, landscapePage);

        Assert.True(settings.Landscape);
        Assert.Equal(CainiaoImagePrinter.MmToHundredthsInch(210), settings.PaperSize.Width);
        Assert.Equal(CainiaoImagePrinter.MmToHundredthsInch(297), settings.PaperSize.Height);

        var swapped = CainiaoImagePrinter.NormalizePrintableArea(new System.Drawing.RectangleF(12, 12, 800, 1140), landscape: true);
        Assert.Equal(new System.Drawing.RectangleF(0, 0, 1140, 800), swapped);

        var portraitPage = new CainiaoPage(100, 150, Array.Empty<CainiaoImageBox>());
        var portraitSettings = new System.Drawing.Printing.PageSettings();
        CainiaoImagePrinter.ApplyPageSettings(portraitSettings, portraitPage);
        Assert.False(portraitSettings.Landscape);
        Assert.Equal(CainiaoImagePrinter.MmToHundredthsInch(100), portraitSettings.PaperSize.Width);
        Assert.Equal(CainiaoImagePrinter.MmToHundredthsInch(150), portraitSettings.PaperSize.Height);

        // A wide thermal label (100x50) keeps its paper as given: no landscape, no swap.
        var wideLabel = new CainiaoPage(100, 50, Array.Empty<CainiaoImageBox>());
        var wideSettings = new System.Drawing.Printing.PageSettings();
        CainiaoImagePrinter.ApplyPageSettings(wideSettings, wideLabel);
        Assert.False(wideSettings.Landscape);
        Assert.Equal(CainiaoImagePrinter.MmToHundredthsInch(100), wideSettings.PaperSize.Width);
        Assert.Equal(CainiaoImagePrinter.MmToHundredthsInch(50), wideSettings.PaperSize.Height);
    }

    [Fact]
    public async Task Listener_end_to_end_previews_and_prints_real_pick_list_template()
    {
        var printed = new List<(int Pages, string Printer)>();
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();

        using var listener = new CainiaoCompatListener(
            new CainiaoCompatConfig { Enabled = true, PrinterName = "Office A4", PrintPreviews = true },
            log: _ => { },
            port: port,
            installedPrinters: () => new[] { "Office A4" },
            systemDefaultPrinter: () => "Office A4",
            fetchText: _ => Fixture("distributeOrder_4_v4_en.template"),
            fetchBytes: _ => Array.Empty<byte>(),
            print: (prep, printer) => { lock (printed) printed.Add((prep.Pages.Count, printer)); },
            reportFailure: (_, _, _, _) => { },
            queueStorePath: null);
        listener.Start();

        var cmd = """
            {
              "cmd": "print",
              "requestID": "req-picklist",
              "version": "1.0",
              "task": {
                "taskID": "task-picklist-1",
                "preview": true,
                "printer": null,
                "documents": [{
                  "documentID": "doc-1",
                  "contents": [{
                    "templateURL": "http://b.fbdshipping.com/plug-js/cainiaocreationtemplatefile/distributeOrder_4_v4_en.template",
                    "data": {
                      "distributionNumber": "P2658921",
                      "userType": "one order",
                      "distributionChannelTL": "UPSFLP, OntracGround",
                      "distributionArea": "A area",
                      "instructionsTypeTL": "Spontaneous parcel",
                      "sendQuantity": "51",
                      "quantity": "51",
                      "createDate": "12/11/2026 03:29:08",
                      "items": [
                        { "sku": "EFDELTA3C+10KQI1-US", "enProductName": "Portable Power Station", "UPC": "123456", "quantity": "12", "shelfCode": "fQ-02", "barCode": "BEIZZBJJ", "fnsku": "", "extraBarcode1": "", "userCode": "UF00073" }
                      ]
                    }
                  }]
                }]
              }
            }
            """;

        var reply = JsonDocument.Parse(listener.HandleMessage(cmd, "http://b.fbdshipping.com")).RootElement;
        Assert.Equal("success", reply.GetProperty("status").GetString());
        var previewUrl = reply.GetProperty("previewURL").GetString()!;

        Assert.True(SpinWait.SpinUntil(() => { lock (printed) return printed.Count == 1; }, TimeSpan.FromSeconds(5)));
        Assert.Equal((1, "Office A4"), printed[0]);

        using var http = new HttpClient();
        var html = await http.GetStringAsync(previewUrl);
        Assert.Contains("Pick List", html);
        Assert.Contains("EFDELTA3C+10KQI1-US", html);
        Assert.Contains("Office A4", html);
    }

    [Fact]
    public void FeiYangChuKu_with_30_details_auto_paginates_without_dropping_any_items()
    {
        var details = Enumerable.Range(1, 30).Select(i => new
        {
            upcBarcode = $"SKU-{i:D3}",
            UPC = $"84278300{i:D4}",
            quantity = $"{i}",
            shelfCode = $"A-{i:D2}",
            fnsku = $"X00{i:D4}",
            extraBarcode1 = "",
            extraBarcode2 = ""
        });
        var data = Data(JsonSerializer.Serialize(new
        {
            instructionNumber = "MKIS3064775637",
            distributionNumber = "P2658921",
            nickName = "EcoFlow",
            userCode = "UF00073",
            instructionsTypeTL = "自发包裹",
            contactName = "Lowell Austin",
            phoneNumber = "7042138795",
            theThirdNumber = "TEAPPLIX-2385782020",
            createDate = "12/10/2026",
            userRemark = "Multi-SKU order",
            details
        }));

        var pages = CainiaoTemplate.ParsePages(Fixture("feiYangChuKu_3_v4_zh.template"), data);

        Assert.True(pages.Count >= 2, $"Expected >=2 pages for 30 details on 210mm A4, got {pages.Count}");
        var renderedSkus = new List<string>();
        foreach (var p in pages)
        {
            var table = Assert.Single(p.TableItems);
            Assert.True(table.Rows[0].IsHeader);
            var tableBottom = table.TopMm + table.Rows.Sum(r => CainiaoTemplate.MeasureTableRowHeightMm(table, r));
            Assert.True(tableBottom <= p.HeightMm, $"Table overflowed page height: {tableBottom:F1}mm > {p.HeightMm}mm");
            renderedSkus.AddRange(table.Rows.Skip(1).Select(r => r.Cells[0].Text));
        }

        Assert.Equal(Enumerable.Range(1, 30).Select(i => $"SKU-{i:D3}"), renderedSkus);
    }

    [Fact]
    public void Upc_barcode_sheet_keeps_barcode_and_caption_together_across_page_breaks()
    {
        // Row 1 fits on page 1 (top 10..29.47). Row 2 crosses the 277mm page boundary
        // (barcode 270..284, caption 285..289.47) across 3 columns.
        var data = Data("""
            {
              "barcodeList": [
                { "barcodeLeft": "10",  "barcodeTop": "10",  "upcBarcode": "SKU-ROW1-A", "markLeft": "10",  "markTop": "25",  "mark": "ROW1-A" },
                { "barcodeLeft": "10",  "barcodeTop": "270", "upcBarcode": "SKU-ROW2-A", "markLeft": "10",  "markTop": "285", "mark": "ROW2-A" },
                { "barcodeLeft": "75",  "barcodeTop": "270", "upcBarcode": "SKU-ROW2-B", "markLeft": "75",  "markTop": "285", "mark": "ROW2-B" },
                { "barcodeLeft": "140", "barcodeTop": "270", "upcBarcode": "SKU-ROW2-C", "markLeft": "140", "markTop": "285", "mark": "ROW2-C" }
              ]
            }
            """);

        var pages = CainiaoTemplate.ParsePages(Fixture("10_upcBarcode_v2_zh.template"), data);

        Assert.Equal(2, pages.Count);

        // Page 1 holds only row 1, nothing clipped past 277mm.
        Assert.Equal(new[] { "SKU-ROW1-A" }, pages[0].BarcodeItems.Select(b => b.Value));
        Assert.Equal(new[] { "ROW1-A" }, pages[0].TextItems.Select(t => t.Text));
        Assert.All(pages[0].BarcodeItems, b => Assert.True(b.TopMm + b.HeightMm <= pages[0].HeightMm));
        Assert.All(pages[0].TextItems, t => Assert.True(t.TopMm + t.HeightMm <= pages[0].HeightMm));

        // Page 2 holds all 3 crossing labels intact (each barcode paired with its caption), aligned on the same row.
        Assert.Equal(new[] { "SKU-ROW2-A", "SKU-ROW2-B", "SKU-ROW2-C" }, pages[1].BarcodeItems.Select(b => b.Value));
        Assert.Equal(new[] { "ROW2-A", "ROW2-B", "ROW2-C" }, pages[1].TextItems.Select(t => t.Text));
        Assert.All(pages[1].BarcodeItems, b =>
        {
            Assert.Equal(5.0, b.TopMm, 2);
            Assert.True(b.TopMm + b.HeightMm <= pages[1].HeightMm);
        });
        Assert.All(pages[1].TextItems, t =>
        {
            Assert.Equal(20.0, t.TopMm, 2);
            Assert.True(t.TopMm + t.HeightMm <= pages[1].HeightMm);
        });
    }

    [Fact]
    public void Code128_rejects_non_ascii_characters_instead_of_silently_rewriting_sku()
    {
        Assert.False(Code128Encoder.IsSupported("SKU仓01"));
        Assert.True(Code128Encoder.IsSupported("SKU01"));
        Assert.Throws<ArgumentException>(() => Code128Encoder.Encode("SKU仓01"));

        var ex = Assert.Throws<CainiaoJobException>(() =>
            CainiaoTemplate.ParsePages(Fixture("18_distributeOrderBoxNumber_v2_en.template"), Data("""
                { "instructionNumber": "SKU仓01", "numberCode": "1", "distributionNumber": "P2658921", "sku": "SKU仓01" }
                """)));

        Assert.Equal(CainiaoFailure.TemplateUnsupported, ex.Reason);
        Assert.Contains("Code 128", ex.Message);
    }

    [Fact]
    public void Remaining_real_mofang_templates_and_mixed_a4_orientation_task_work()
    {
        // Remaining 5 real templates (bringing total covered real fixtures to all 12).
        var zhPick = CainiaoTemplate.ParsePages(Fixture("distributeOrder_4_v4_zh.template"), Data("""
            { "distributionNumber": "P2658921", "items": [{ "sku": "SKU-ZH", "quantity": "3" }] }
            """));
        Assert.Equal(297, zhPick[0].WidthMm);
        Assert.Equal(210, zhPick[0].HeightMm);
        Assert.Equal("SKU-ZH", zhPick[0].TableItems[0].Rows[1].Cells[0].Text);

        var dist1 = CainiaoTemplate.ParsePages(Fixture("distributeOrder1_zh.template"), Data("""
            { "distributionNumber": "P2658921", "items": [{ "sku": "SKU-D1", "quantity": "2" }] }
            """));
        Assert.Equal("SKU-D1", dist1[0].TableItems[0].Rows[1].Cells[0].Text);

        var chukuEn = CainiaoTemplate.ParsePages(Fixture("chuKu_1_v2_en.template"), Data("""
            { "instructionNumber": "MKIS1", "distributionNumber": "P1", "details": [{ "upcBarcode": "UPC-EN", "quantity": "1" }] }
            """));
        Assert.Equal(100, chukuEn[0].WidthMm);
        Assert.Equal(150, chukuEn[0].HeightMm);
        Assert.Equal("UPC-EN", chukuEn[0].TableItems[0].Rows[1].Cells[0].Text);

        var express = CainiaoTemplate.ParsePages(Fixture("expressLabel_2_v4_zh.template"), Data("""
            { "imgSrc": "http://b.fbdshipping.com/label/a.png", "autoHeight": "152" }
            """));
        Assert.Equal(100, express[0].WidthMm);
        Assert.Equal(152, express[0].HeightMm);
        Assert.Equal("http://b.fbdshipping.com/label/a.png", Assert.Single(express[0].Images).Src);

        // OUT_WAREHOUSE_28 combines landscape A4 packing slip + portrait A4 label in a single task.
        var resolver = new CainiaoTaskResolver(url => Fixture(Path.GetFileName(new Uri(url).AbsolutePath)));
        var mixedTask = CainiaoProtocol.ReadPrintTask(JsonDocument.Parse("""
            {
              "cmd": "print",
              "task": {
                "documents": [
                  { "contents": [{ "templateURL": "http://b.fbdshipping.com/plug-js/cainiaocreationtemplatefile/feiYangChuKu_3_v4_zh.template", "data": { "instructionNumber": "MKIS1", "distributionNumber": "P1", "details": [{ "upcBarcode": "SKU1", "quantity": "1" }] } }] },
                  { "contents": [{ "templateURL": "http://b.fbdshipping.com/plug-js/cainiaocreationtemplatefile/IMG_A4_27_zh.template", "data": { "imgSrc": "http://b.fbdshipping.com/label/a.png" } }] }
                ]
              }
            }
            """).RootElement);

        var mixedPages = resolver.Resolve(mixedTask);
        Assert.Equal(2, mixedPages.Count);
        var s0 = new System.Drawing.Printing.PageSettings();
        var s1 = new System.Drawing.Printing.PageSettings();
        CainiaoImagePrinter.ApplyPageSettings(s0, mixedPages[0]);
        CainiaoImagePrinter.ApplyPageSettings(s1, mixedPages[1]);
        Assert.True(s0.Landscape);   // 297x210 landscape A4 packing slip
        Assert.False(s1.Landscape);  // 210x297 portrait A4 label
    }

    [Fact]
    public void First_upc_group_crossing_page_bottom_shifts_without_clipping_and_taller_than_page_throws()
    {
        var data = Data("""
            {
              "barcodeList": [
                { "barcodeLeft": "10", "barcodeTop": "270", "upcBarcode": "SKU-ONLY-A", "markLeft": "10", "markTop": "285", "mark": "ONLY-A" },
                { "barcodeLeft": "75", "barcodeTop": "270", "upcBarcode": "SKU-ONLY-B", "markLeft": "75", "markTop": "285", "mark": "ONLY-B" }
              ]
            }
            """);

        var pages = CainiaoTemplate.ParsePages(Fixture("10_upcBarcode_v2_zh.template"), data);

        var page = Assert.Single(pages);
        Assert.Equal(2, page.BarcodeItems.Count);
        Assert.Equal(2, page.TextItems.Count);
        Assert.All(page.BarcodeItems, b =>
        {
            Assert.Equal(5.0, b.TopMm, 2);
            Assert.True(b.TopMm + b.HeightMm <= page.HeightMm);
        });
        Assert.All(page.TextItems, t =>
        {
            Assert.Equal(20.0, t.TopMm, 2);
            Assert.True(t.TopMm + t.HeightMm <= page.HeightMm);
        });

        // A single group taller than the page itself must fail rather than clip.
        const string giantGroup = """
            <page xmlns="http://cloudprint.cainiao.com/print" width="100" height="50" splitable="true">
              <% for(i=0;i<_data.items.length;i++) { %>
                <layout left="5" top="0" width="90" height="60"><text>Tall</text></layout>
              <% } %>
            </page>
            """;
        var ex = Assert.Throws<CainiaoJobException>(() =>
            CainiaoTemplate.ParsePages(giantGroup, Data("""{ "items": [{}] }""")));
        Assert.Equal(CainiaoFailure.TemplateUnsupported, ex.Reason);
    }

    [Fact]
    public void Tall_table_row_defers_to_next_page_and_page_exceeding_row_throws()
    {
        // Row taller than Page 1's remaining space below top=100 (~92mm) fits on continuation Page 2 (~182mm available).
        var mediumLong = string.Join(" ", Enumerable.Repeat("LONGWORD1234567890", 15));
        var deferData = Data(JsonSerializer.Serialize(new
        {
            instructionNumber = "MKIS1",
            distributionNumber = "P1",
            details = new[] { new { upcBarcode = mediumLong, UPC = "", quantity = "1", shelfCode = "", fnsku = "", extraBarcode1 = "", extraBarcode2 = "" } }
        }));

        var pages = CainiaoTemplate.ParsePages(Fixture("feiYangChuKu_3_v4_zh.template"), deferData);
        Assert.Equal(2, pages.Count);
        Assert.Empty(pages[0].TableItems); // no orphan empty table header on Page 1
        var contTable = Assert.Single(pages[1].TableItems);
        Assert.Equal(2, contTable.Rows.Count); // header + deferred tall row
        var contBottom = contTable.TopMm + contTable.Rows.Sum(r => CainiaoTemplate.MeasureTableRowHeightMm(contTable, r));
        Assert.True(contBottom <= pages[1].HeightMm);

        // Single row taller than a full continuation page (>200mm) must fail loudly rather than clip.
        var impossibleLong = string.Join(" ", Enumerable.Repeat("SUPERLONGWORD1234567890", 120));
        var impossibleData = Data(JsonSerializer.Serialize(new
        {
            instructionNumber = "MKIS1",
            distributionNumber = "P1",
            details = new[] { new { upcBarcode = impossibleLong, UPC = "", quantity = "1", shelfCode = "", fnsku = "", extraBarcode1 = "", extraBarcode2 = "" } }
        }));

        var ex = Assert.Throws<CainiaoJobException>(() =>
            CainiaoTemplate.ParsePages(Fixture("feiYangChuKu_3_v4_zh.template"), impossibleData));
        Assert.Equal(CainiaoFailure.TemplateUnsupported, ex.Reason);
    }

    [Fact]
    public void Different_paper_sizes_within_one_document_stay_separate_pages()
    {
        var resolver = new CainiaoTaskResolver(url => Fixture(Path.GetFileName(new Uri(url).AbsolutePath)));
        var task = CainiaoProtocol.ReadPrintTask(JsonDocument.Parse("""
            {
              "cmd": "print",
              "task": {
                "documents": [{
                  "contents": [
                    { "templateURL": "http://b.fbdshipping.com/plug-js/cainiaocreationtemplatefile/feiYangChuKu_3_v4_zh.template", "data": { "instructionNumber": "MKIS1", "distributionNumber": "P1", "details": [{ "upcBarcode": "SKU1", "quantity": "1" }] } },
                    { "templateURL": "http://b.fbdshipping.com/plug-js/cainiaocreationtemplatefile/IMG_A4_27_zh.template", "data": { "imgSrc": "http://b.fbdshipping.com/label/a.png" } }
                  ]
                }]
              }
            }
            """).RootElement);

        var pages = resolver.Resolve(task);

        Assert.Equal(2, pages.Count);
        Assert.Equal((297.0, 210.0), (pages[0].WidthMm, pages[0].HeightMm));
        Assert.Equal((210.0, 297.0), (pages[1].WidthMm, pages[1].HeightMm));
        Assert.Single(pages[0].TableItems);
        Assert.Single(pages[1].Images);
    }

    [Fact]
    public void Data_containing_template_delimiters_prints_literally_while_unclosed_template_tag_fails()
    {
        var data = Data("""
            {
              "instructionNumber": "MKIS3064775637",
              "distributionNumber": "P2658921",
              "userRemark": "Discount <% 10% and <%raw%> literal",
              "details": [{ "upcBarcode": "SKU-1", "quantity": "1" }]
            }
            """);

        var pages = CainiaoTemplate.ParsePages(Fixture("feiYangChuKu_3_v4_zh.template"), data);
        Assert.Contains(pages[0].TextItems, t => t.Text == "Discount <% 10% and <%raw%> literal");

        var ex = Assert.Throws<CainiaoJobException>(() =>
            CainiaoTemplate.ParsePages("<page width=\"100\" height=\"150\"><% unclosed", null));
        Assert.Equal(CainiaoFailure.TemplateUnsupported, ex.Reason);
    }

    [Fact]
    public void Multi_page_a4_continuation_pages_repeat_order_number_barcode_and_page_numbers()
    {
        var details = Enumerable.Range(1, 30).Select(i => new
        {
            upcBarcode = $"SKU-{i:D3}",
            UPC = "",
            quantity = "1",
            shelfCode = $"A-{i:D2}",
            fnsku = "",
            extraBarcode1 = "",
            extraBarcode2 = ""
        });
        var data = Data(JsonSerializer.Serialize(new
        {
            instructionNumber = "MKIS3064775637",
            distributionNumber = "P2658921",
            details
        }));

        var pages = CainiaoTemplate.ParsePages(Fixture("feiYangChuKu_3_v4_zh.template"), data);

        Assert.True(pages.Count >= 2);
        Assert.Contains(pages[0].TextItems, t => t.Text == $"1 / {pages.Count}");
        for (var i = 1; i < pages.Count; i++)
        {
            var bc = Assert.Single(pages[i].BarcodeItems);
            Assert.Equal("MKIS3064775637", bc.Value);
            Assert.Contains(pages[i].TextItems, t => t.Text == "MKIS3064775637");
            Assert.Contains(pages[i].TextItems, t => t.Text == $"{i + 1} / {pages.Count}");
        }
    }

    [Fact]
    public void A_loop_inside_a_layout_keeps_each_iteration_together_across_the_page_break()
    {
        const string template = """
            <page width="100" height="50" splitable="true">
              <layout left="0" top="0" width="100" height="50">
                <% for(i=0;i<_data.items.length;i++) {%>
                <layout left="5" top="<%=_data.items[i].top%>" width="60" height="10"><barcode>ABC123</barcode></layout>
                <layout left="5" top="<%=_data.items[i].textTop%>" width="60" height="5"><text><%=_data.items[i].caption%></text></layout>
                <%}%>
              </layout>
            </page>
            """;
        var data = Data("""{"items":[{"top":"5","textTop":"16","caption":"one"},{"top":"36","textTop":"47","caption":"two"}]}""");

        var pages = CainiaoTemplate.ParsePages(template, data);

        Assert.Equal(2, pages.Count);
        Assert.Equal("one", Assert.Single(pages[0].TextItems).Text);
        Assert.Single(pages[0].BarcodeItems);
        Assert.Equal("two", Assert.Single(pages[1].TextItems).Text);   // caption stays with its barcode
        Assert.Single(pages[1].BarcodeItems);
    }

    [Fact]
    public void Nested_loops_stay_in_the_outer_iteration_group()
    {
        const string template = """
            <page width="100" height="50" splitable="true">
              <% for(i=0;i<_data.rows.length;i++) {%>
              <layout left="5" top="<%=_data.rows[i].top%>" width="60" height="6"><text><%=_data.rows[i].name%></text></layout>
              <% for(j=0;j<_data.rows[i].marks.length;j++) {%>
              <layout left="<%=_data.rows[i].marks[j].left%>" top="<%=_data.rows[i].markTop%>" width="10" height="5"><text>m</text></layout>
              <%}%>
              <layout left="70" top="<%=_data.rows[i].tailTop%>" width="20" height="5"><text>tail-<%=_data.rows[i].name%></text></layout>
              <%}%>
            </page>
            """;
        var data = Data("""
            {"rows":[
              {"name":"r1","top":"5","markTop":"12","tailTop":"18","marks":[{"left":"5"},{"left":"20"}]},
              {"name":"r2","top":"36","markTop":"42","tailTop":"47","marks":[{"left":"5"},{"left":"20"}]}
            ]}
            """);

        var pages = CainiaoTemplate.ParsePages(template, data);

        Assert.Equal(2, pages.Count);
        Assert.Equal(new[] { "r1", "m", "m", "tail-r1" }, pages[0].TextItems.Select(t => t.Text));
        Assert.Equal(new[] { "r2", "m", "m", "tail-r2" }, pages[1].TextItems.Select(t => t.Text));
    }

    [Fact]
    public void Table_rows_on_the_first_page_stop_above_content_placed_below_the_table()
    {
        const string template = """
            <page width="100" height="150">
              <table left="0" top="20" width="100">
                <tr><th width="50">SKU</th><th width="50">Qty</th></tr>
                <% for(i=0;i<_data.items.length;i++) {%>
                <tr><td><%=_data.items[i].sku%></td><td>1</td></tr>
                <%}%>
              </table>
              <layout left="0" top="120" width="100" height="10"><text>合计 / Total</text></layout>
            </page>
            """;
        var items = string.Join(",", Enumerable.Range(1, 40).Select(i => $"{{\"sku\":\"S{i}\"}}"));
        var pages = CainiaoTemplate.ParsePages(template, Data($"{{\"items\":[{items}]}}"));

        Assert.True(pages.Count >= 2);
        var first = Assert.Single(pages[0].TableItems);
        var bottom = first.TopMm + first.Rows.Sum(r => CainiaoTemplate.MeasureTableRowHeightMm(first, r));
        Assert.True(bottom <= 120, $"first-page table ends at {bottom:0.0} mm, over the total line at 120 mm");
        Assert.Contains(pages[0].TextItems, t => t.Text == "合计 / Total");
        Assert.Equal(40, pages.Sum(p => p.TableItems.Sum(t => t.Rows.Count(r => !r.IsHeader))));
    }

    [Fact]
    public void Barcode_modules_are_a_whole_number_of_printer_dots()
    {
        // 60 mm box, Code 128 of a 12-digit UPC, on a 203 dpi thermal printer.
        var page = new CainiaoPage(100, 30, Array.Empty<CainiaoImageBox>(),
            Barcodes: new[] { new CainiaoBarcodeBox(10, 5, 60, 14, "012345678905", HideText: true) });

        using var bmp = LabelPrinter.Printing.CainiaoPageRenderer.RenderToBitmap(page, dpi: 203);

        var y = (int)Math.Round(12 / 25.4 * 203);
        var runs = new List<int>();
        var run = 0;
        var black = false;
        for (var x = 0; x < bmp.Width; x++)
        {
            var isBlack = bmp.GetPixel(x, y).R < 128;
            if (isBlack == black) { run++; continue; }
            if (run > 0 && black) runs.Add(run);
            black = isBlack;
            run = 1;
        }

        Assert.NotEmpty(runs);
        var module = runs.Min();
        Assert.True(module >= 2, $"module {module} dots");
        Assert.All(runs, r => Assert.Equal(0, r % module));
        Assert.True(runs.Max() <= module * 4);
    }

    [Fact]
    public void LayoutModules_snaps_to_whole_dots_and_centres_the_symbol()
    {
        const float dotsPerUnit = 2.03f;            // 203 dpi in 1/100 inch page units
        var width = (float)(60 / 25.4 * 100);       // 60 mm box

        var (moduleW, startX) = LabelPrinter.Printing.CainiaoPageRenderer.LayoutModules(50, width, 132, dotsPerUnit);

        Assert.Equal(3, moduleW * dotsPerUnit, 3);
        Assert.Equal(Math.Round(startX * dotsPerUnit), startX * dotsPerUnit, 3);
        Assert.True(startX >= 50 && startX + moduleW * 132 <= 50 + width + 0.5f);

        // Too narrow for one dot per module: stretch across the box as before.
        var (narrowW, narrowX) = LabelPrinter.Printing.CainiaoPageRenderer.LayoutModules(0, 50, 132, dotsPerUnit);
        Assert.Equal(50f / 132, narrowW, 4);
        Assert.Equal(0, narrowX);
    }
}
