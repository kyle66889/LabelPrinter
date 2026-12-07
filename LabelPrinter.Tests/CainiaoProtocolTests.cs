using System.Text.Json;
using LabelPrinter.Services;
using Xunit;

namespace LabelPrinter.Tests;

public class CainiaoProtocolTests
{
    // Shape captured from 魔方's /transferApi/wps/v1/print/caiNiaoPrint (LABEL_38, preview) on 2026-12-04.
    internal const string RealPrintCommand = """
        {"cmd":"print","requestID":"requestId02bac605","version":"1.0",
         "task":{"taskID":"taskId9e2935e9","preview":true,"previewType":"pdf","printer":null,
           "documents":[{"documentID":"documentIDd4fdb131","contents":[{
             "templateURL":"http://b.fbdshipping.com/plug-js/cainiaocreationtemplatefile/CUSTOME_IMG_38_zh.template",
             "signature":"",
             "data":{"imgSrc":"http://b.fbdshipping.com/label/x_scale1.500_.png","autoWidth":"100","autoHeight":"150.0"}}]}]}}
        """;

    private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement;

    [Fact]
    public void Parse_reads_the_command_and_request_id_mofang_sends_for_getPrinters()
    {
        var req = CainiaoProtocol.Parse("""{"cmd":"getPrinters","requestID":"123458976","version":"1.0"}""");

        Assert.Equal("getPrinters", req.Cmd);
        Assert.Equal("123458976", req.RequestId);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"requestID":"1"}""")]
    public void Parse_rejects_messages_without_a_command(string message)
    {
        Assert.Throws<FormatException>(() => CainiaoProtocol.Parse(message));
    }

    [Fact]
    public void PrintersResponse_has_the_fields_mofang_reads()
    {
        var json = Json(CainiaoProtocol.PrintersResponse("123458976", new[] { "BIXOLON", "Laser" }, "BIXOLON"));

        Assert.Equal("getPrinters", json.GetProperty("cmd").GetString());
        Assert.Equal("123458976", json.GetProperty("requestID").GetString());
        Assert.Equal("success", json.GetProperty("status").GetString());
        Assert.Equal("BIXOLON", json.GetProperty("defaultPrinter").GetString());
        var names = json.GetProperty("printers").EnumerateArray().Select(p => p.GetProperty("name").GetString()).ToArray();
        Assert.Equal(new[] { "BIXOLON", "Laser" }, names);
    }

    [Fact]
    public void ReadPrintTask_extracts_the_real_mofang_label_command()
    {
        var task = CainiaoProtocol.ReadPrintTask(Json(RealPrintCommand));

        Assert.Equal("taskId9e2935e9", task.TaskId);
        Assert.True(task.Preview);
        Assert.Null(task.Printer);
        var doc = Assert.Single(task.Documents);
        var content = Assert.Single(doc.Contents);
        Assert.Equal("http://b.fbdshipping.com/plug-js/cainiaocreationtemplatefile/CUSTOME_IMG_38_zh.template", content.TemplateUrl);
        Assert.Equal("100", content.Data!.Value.GetProperty("autoWidth").GetString());
    }

    [Fact]
    public void ReadPrintTask_reads_the_printer_mofang_fills_in_from_its_dropdown()
    {
        var task = CainiaoProtocol.ReadPrintTask(Json("""
            {"cmd":"print","task":{"taskID":"t","preview":false,"printer":"BIXOLON XD3",
              "documents":[{"contents":[{"templateURL":"http://x/t","data":{}}]}]}}
            """));

        Assert.False(task.Preview);
        Assert.Equal("BIXOLON XD3", task.Printer);
    }

    [Theory]
    [InlineData("""{"cmd":"print"}""")]
    [InlineData("""{"cmd":"print","task":{"documents":[]}}""")]
    [InlineData("""{"cmd":"print","task":{"documents":[{"contents":[]}]}}""")]
    [InlineData("""{"cmd":"print","task":{"documents":[{"contents":[{"data":{}}]}]}}""")]
    public void ReadPrintTask_rejects_commands_with_nothing_printable(string command)
    {
        var ex = Assert.Throws<CainiaoJobException>(() => CainiaoProtocol.ReadPrintTask(Json(command)));
        Assert.Equal(CainiaoFailure.BadCommand, ex.Reason);
    }

    [Fact]
    public void PrintAccepted_echoes_ids_and_carries_the_preview_url_mofang_opens()
    {
        var json = Json(CainiaoProtocol.PrintAccepted("r1", "t1", "http://localhost:13528/preview/abc"));

        Assert.Equal("print", json.GetProperty("cmd").GetString());
        Assert.Equal("r1", json.GetProperty("requestID").GetString());
        Assert.Equal("t1", json.GetProperty("taskID").GetString());
        Assert.Equal("success", json.GetProperty("status").GetString());
        Assert.Equal("http://localhost:13528/preview/abc", json.GetProperty("previewURL").GetString());
        Assert.False(Json(CainiaoProtocol.PrintAccepted("r1", "t1")).TryGetProperty("previewURL", out _));
    }

    [Fact]
    public void Failed_and_Ok_responses_keep_the_command_name()
    {
        var failed = Json(CainiaoProtocol.Failed("print", "r1", "t1", "boom"));
        Assert.Equal("failed", failed.GetProperty("status").GetString());
        Assert.Equal("boom", failed.GetProperty("msg").GetString());

        var ok = Json(CainiaoProtocol.Ok("getAgentInfo", "r2"));
        Assert.Equal("getAgentInfo", ok.GetProperty("cmd").GetString());
        Assert.Equal("success", ok.GetProperty("status").GetString());
    }
}
