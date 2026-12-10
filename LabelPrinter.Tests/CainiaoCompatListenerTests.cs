using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using LabelPrinter.Services;
using Xunit;

namespace LabelPrinter.Tests;

public class CainiaoCompatListenerTests
{
    private static string FixtureTemplate() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "CUSTOME_IMG_38_zh.template"));

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private sealed class Fixture : IDisposable
    {
        public readonly List<string> PrintedTo = new();
        public readonly List<string> Logs = new();
        public readonly CainiaoCompatListener Listener;
        public readonly int Port = FreePort();
        public volatile bool FailPrints;
        public ManualResetEventSlim? HoldPrints;

        public Fixture(string configuredPrinter = "Configured Printer", bool printPreviews = false, CainiaoPrintHistory? history = null)
        {
            Listener = new CainiaoCompatListener(
                new CainiaoCompatConfig { Enabled = true, PrinterName = configuredPrinter, PrintPreviews = printPreviews },
                log: l => { lock (Logs) Logs.Add(l); },
                port: Port,
                installedPrinters: () => new[] { "BIXOLON XD3", "Configured Printer" },
                systemDefaultPrinter: () => "BIXOLON XD3",
                fetchText: _ => FixtureTemplate(),
                fetchBytes: _ => CainiaoJobRunnerTests.PngBytes(),
                print: (_, printer) =>
                {
                    HoldPrints?.Wait(TimeSpan.FromSeconds(10));
                    if (FailPrints)
                        throw new IOException("paper jam");
                    lock (PrintedTo) PrintedTo.Add(printer);
                },
                reportFailure: (_, _, _, _) => { },
                queueStorePath: null,
                history: history);
        }

        public JsonElement Send(string message) => JsonDocument.Parse(Listener.HandleMessage(message, origin: null)).RootElement;

        public void Dispose() => Listener.Dispose();
    }

    [Fact]
    public void GetPrinters_lists_installed_printers_with_the_configured_one_as_default()
    {
        using var f = new Fixture();

        var res = f.Send("""{"cmd":"getPrinters","requestID":"123458976","version":"1.0"}""");

        Assert.Equal("success", res.GetProperty("status").GetString());
        Assert.Equal("Configured Printer", res.GetProperty("defaultPrinter").GetString());
        Assert.Equal(2, res.GetProperty("printers").GetArrayLength());
    }

    [Fact]
    public void GetPrinters_defaults_to_the_system_printer_when_none_is_configured()
    {
        using var f = new Fixture(configuredPrinter: "");

        Assert.Equal("BIXOLON XD3", f.Send("""{"cmd":"getPrinters"}""").GetProperty("defaultPrinter").GetString());
    }

    [Fact]
    public void Real_print_is_acknowledged_at_once_and_printed_in_the_background()
    {
        using var f = new Fixture();
        var command = CainiaoProtocolTests.RealPrintCommand.Replace("\"preview\":true", "\"preview\":false");

        var res = f.Send(command);

        Assert.Equal("success", res.GetProperty("status").GetString());
        Assert.Equal("taskId9e2935e9", res.GetProperty("taskID").GetString());
        Assert.True(SpinWait.SpinUntil(() => { lock (f.PrintedTo) return f.PrintedTo.Count == 1; }, TimeSpan.FromSeconds(5)));
        Assert.Equal("Configured Printer", f.PrintedTo[0]); // command's printer is null → configured fallback
    }

    [Fact]
    public void Invalid_messages_and_unprintable_commands_get_a_failed_reply()
    {
        using var f = new Fixture();

        Assert.Equal("failed", f.Send("garbage").GetProperty("status").GetString());
        var bad = f.Send("""{"cmd":"print","requestID":"r"}""");
        Assert.Equal("failed", bad.GetProperty("status").GetString());
        Assert.Equal("r", bad.GetProperty("requestID").GetString());
    }

    [Fact]
    public void Unknown_commands_succeed_without_doing_anything()
    {
        using var f = new Fixture();

        var res = f.Send("""{"cmd":"getAgentInfo","requestID":"a"}""");

        Assert.Equal("success", res.GetProperty("status").GetString());
        Assert.Equal("getAgentInfo", res.GetProperty("cmd").GetString());
    }

    [Fact]
    public void Requests_are_counted_for_the_self_check()
    {
        using var f = new Fixture();

        f.Listener.HandleMessage("""{"cmd":"getPrinters"}""", origin: "http://b.fbdshipping.com");

        var snap = f.Listener.Stats.Snapshot();
        Assert.Equal(1, snap.Total);
        Assert.Equal("http://b.fbdshipping.com", snap.LastOrigin);
        Assert.Equal(1, snap.ByCommand["getPrinters"]);
    }

    [Fact]
    public async Task Preview_returns_a_local_url_that_serves_the_label_page()
    {
        using var f = new Fixture();
        f.Listener.Start();
        Assert.True(f.Listener.IsListening);

        var res = f.Send(CainiaoProtocolTests.RealPrintCommand);

        Assert.Equal("success", res.GetProperty("status").GetString());
        var url = res.GetProperty("previewURL").GetString()!;
        Assert.StartsWith($"http://localhost:{f.Port}/preview/", url);
        using var http = new HttpClient();
        var html = await http.GetStringAsync(url);
        Assert.Contains("http://b.fbdshipping.com/label/x_scale1.500_.png", html);
        Assert.Empty(f.PrintedTo); // preview never prints
    }

    [Fact]
    public async Task With_PrintPreviews_a_preview_command_prints_and_the_page_confirms_and_closes()
    {
        using var f = new Fixture(printPreviews: true);
        f.Listener.Start();

        var res = f.Send(CainiaoProtocolTests.RealPrintCommand); // 一票一件 sends preview=true

        Assert.Equal("success", res.GetProperty("status").GetString());
        Assert.True(SpinWait.SpinUntil(() => { lock (f.PrintedTo) return f.PrintedTo.Count == 1; }, TimeSpan.FromSeconds(5)),
            string.Join(Environment.NewLine, f.Logs));
        Assert.Equal("Configured Printer", f.PrintedTo[0]);

        using var http = new HttpClient();
        var html = await http.GetStringAsync(res.GetProperty("previewURL").GetString());
        Assert.Contains("Configured Printer", html);
        Assert.Contains("window.close()", html);
        Assert.DoesNotContain("lpPrint", html);
    }

    [Fact]
    public async Task Without_PrintPreviews_the_preview_page_print_button_queues_a_real_print()
    {
        using var f = new Fixture(printPreviews: false);
        f.Listener.Start();
        var url = f.Send(CainiaoProtocolTests.RealPrintCommand).GetProperty("previewURL").GetString()!;
        using var http = new HttpClient();

        var html = await http.GetStringAsync(url);
        Assert.Contains("lpPrint", html);
        Thread.Sleep(300);
        Assert.Empty(f.PrintedTo);

        var reply = await http.PostAsync(url + "/print", null);
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        Assert.Contains("Configured Printer", await reply.Content.ReadAsStringAsync());
        Assert.True(SpinWait.SpinUntil(() => { lock (f.PrintedTo) return f.PrintedTo.Count == 1; }, TimeSpan.FromSeconds(5)),
            string.Join(Environment.NewLine, f.Logs));

        var expired = await http.PostAsync($"http://localhost:{f.Port}/preview/{new string('0', 32)}/print", null);
        Assert.Equal(HttpStatusCode.NotFound, expired.StatusCode);
    }

    [Fact]
    public void Preview_is_not_auto_printed_when_no_printer_is_available()
    {
        using var f = new Fixture(configuredPrinter: "", printPreviews: true);

        var res = f.Send(CainiaoProtocolTests.RealPrintCommand);

        Assert.Equal("success", res.GetProperty("status").GetString());
        Assert.Equal(0, f.Listener.PendingJobs);
        Assert.Contains(f.Logs, l => l.Contains("not auto-printed"));
    }

    private static readonly string RealPrint =
        CainiaoProtocolTests.RealPrintCommand.Replace("\"preview\":true", "\"preview\":false");

    private static void AssertPrintedExactly(Fixture f, int count)
    {
        Assert.True(SpinWait.SpinUntil(() => { lock (f.PrintedTo) return f.PrintedTo.Count >= count; }, TimeSpan.FromSeconds(5)),
            string.Join(Environment.NewLine, f.Logs));
        Assert.True(SpinWait.SpinUntil(() => f.Listener.PendingJobs == 0, TimeSpan.FromSeconds(5)));
        Thread.Sleep(200);
        lock (f.PrintedTo)
            Assert.Equal(count, f.PrintedTo.Count);
    }

    [Fact]
    public void The_same_label_prints_at_most_once_in_30_seconds_whichever_way_it_arrives()
    {
        var clock = new DateTime(2026, 12, 7, 8, 0, 0, DateTimeKind.Utc);
        using var f = new Fixture(printPreviews: true, history: new CainiaoPrintHistory(() => clock));

        f.Send(CainiaoProtocolTests.RealPrintCommand);                                  // preview → auto-print
        Assert.Equal("success", f.Send(RealPrint).GetProperty("status").GetString());  // real print of the same label
        AssertPrintedExactly(f, 1);                                                     // the window runs from here
        clock = clock.AddSeconds(29);
        Assert.Equal("success", f.Send(RealPrint).GetProperty("status").GetString());  // clicked again
        f.Send(CainiaoProtocolTests.RealPrintCommand);                                  // previewed again

        AssertPrintedExactly(f, 1);
        Assert.Equal(3, f.Logs.Count(l => l.Contains("SKIP duplicate")));

        clock = clock.AddSeconds(2);                                                    // 31 s after the print
        f.Send(RealPrint);
        AssertPrintedExactly(f, 2);
    }

    [Fact]
    public void A_label_still_waiting_in_the_queue_is_a_duplicate_however_long_it_waits()
    {
        var clock = new DateTime(2026, 12, 7, 8, 0, 0, DateTimeKind.Utc);
        using var hold = new ManualResetEventSlim(false);
        using var f = new Fixture(history: new CainiaoPrintHistory(() => clock)) { HoldPrints = hold };

        f.Send(RealPrint);                         // queued, printer still busy
        clock = clock.AddSeconds(90);              // long backlog: operator clicks again
        f.Send(RealPrint);
        Assert.Contains(f.Logs, l => l.Contains("SKIP duplicate") && l.Contains("still queued"));

        hold.Set();
        AssertPrintedExactly(f, 1);

        clock = clock.AddSeconds(29);              // 29 s after it printed: still held back
        f.Send(RealPrint);
        AssertPrintedExactly(f, 1);

        clock = clock.AddSeconds(2);               // 31 s after it printed
        f.Send(RealPrint);
        AssertPrintedExactly(f, 2);
    }

    // Real 魔方 data: an image URL with several query parameters and Chinese text. Re-serializing
    // the command (preview → real print, failure-list retry) escapes these as & / \uXXXX.
    private static readonly string PreviewWithEscapes = CainiaoProtocolTests.RealPrintCommand
        .Replace("x_scale1.500_.png", "x.png?w=100&h=150")
        .Replace("\"autoWidth\":\"100\"", "\"autoWidth\":\"100\",\"receiver\":\"张三\"");

    [Fact]
    public void Signature_compares_data_by_value_not_by_how_it_was_escaped()
    {
        CainiaoPrintTask Task(string command) => CainiaoProtocol.ReadPrintTask(CainiaoProtocol.Parse(command).Root);

        var original = CainiaoPrintHistory.Signature(Task(PreviewWithEscapes));

        Assert.Equal(original, CainiaoPrintHistory.Signature(Task(CainiaoWsClient.AsRealPrint(PreviewWithEscapes))));
        Assert.Equal(original, CainiaoPrintHistory.Signature(Task(PreviewWithEscapes.Replace("\"张三\"", "\"\\u5F20\\u4E09\""))));
        Assert.Equal(original, CainiaoPrintHistory.Signature(Task(PreviewWithEscapes.Replace(",\"receiver\"", " ,  \"receiver\""))));
        Assert.NotEqual(original, CainiaoPrintHistory.Signature(Task(PreviewWithEscapes.Replace("张三", "李四"))));
    }

    [Fact]
    public void An_auto_printed_preview_with_escaped_data_can_print_again_after_30_seconds()
    {
        var clock = new DateTime(2026, 12, 7, 8, 0, 0, DateTimeKind.Utc);
        using var f = new Fixture(printPreviews: true, history: new CainiaoPrintHistory(() => clock));

        f.Send(PreviewWithEscapes);
        AssertPrintedExactly(f, 1);

        clock = clock.AddSeconds(29);
        f.Send(PreviewWithEscapes);
        AssertPrintedExactly(f, 1);

        clock = clock.AddSeconds(2);                                   // 31 s after it printed
        f.Send(PreviewWithEscapes);
        AssertPrintedExactly(f, 2);
    }

    [Fact]
    public void A_failed_auto_printed_preview_with_escaped_data_can_be_retried_at_once()
    {
        using var f = new Fixture(printPreviews: true) { FailPrints = true };

        f.Send(PreviewWithEscapes);
        string? failure = null;
        Assert.True(SpinWait.SpinUntil(() => f.Listener.TryGetOutcome("taskId9e2935e9", out failure), TimeSpan.FromSeconds(5)));
        Assert.NotNull(failure);

        f.FailPrints = false;
        f.Send(PreviewWithEscapes);
        AssertPrintedExactly(f, 1);
    }

    [Fact]
    public void Different_labels_are_never_held_back()
    {
        using var f = new Fixture();

        f.Send(RealPrint);
        f.Send(RealPrint.Replace("taskId9e2935e9", "otherTask").Replace("\"data\":{", "\"data\":{\"waybill\":\"SF2\","));

        AssertPrintedExactly(f, 2);
    }

    [Fact]
    public void A_label_that_failed_to_print_can_be_printed_again_at_once()
    {
        using var f = new Fixture { FailPrints = true };

        f.Send(RealPrint);
        string? failure = null;
        Assert.True(SpinWait.SpinUntil(() => f.Listener.TryGetOutcome("taskId9e2935e9", out failure), TimeSpan.FromSeconds(5)));
        Assert.NotNull(failure);

        f.FailPrints = false;
        f.Send(RealPrint);
        AssertPrintedExactly(f, 1);
    }

    [Fact]
    public async Task A_repeat_preview_says_already_printed_and_closes()
    {
        using var f = new Fixture(printPreviews: true);
        f.Listener.Start();

        f.Send(CainiaoProtocolTests.RealPrintCommand);
        var second = f.Send(CainiaoProtocolTests.RealPrintCommand).GetProperty("previewURL").GetString()!;

        using var http = new HttpClient();
        var html = await http.GetStringAsync(second);
        Assert.Contains("已经打印过", html);
        Assert.Contains("window.close()", html);
        Assert.DoesNotContain("已发送到打印机", html);
        AssertPrintedExactly(f, 1);
    }

    [Fact]
    public async Task Clicking_Print_twice_on_the_preview_page_prints_once()
    {
        using var f = new Fixture(printPreviews: false);
        f.Listener.Start();
        var url = f.Send(CainiaoProtocolTests.RealPrintCommand).GetProperty("previewURL").GetString()!;
        using var http = new HttpClient();

        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync(url + "/print", null)).StatusCode);
        var again = await http.PostAsync(url + "/print", null);

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains("已经打印过", await again.Content.ReadAsStringAsync());
        AssertPrintedExactly(f, 1);
    }

    [Fact]
    public void Repeated_settings_tests_each_print()
    {
        using var f = new Fixture();

        f.Send(CainiaoCompatListener.BuildTestCommand(f.Port, "BIXOLON XD3"));
        f.Send(CainiaoCompatListener.BuildTestCommand(f.Port, "BIXOLON XD3"));

        AssertPrintedExactly(f, 2);
    }

    [Fact]
    public void The_duplicate_guard_and_outcomes_survive_Save_and_Apply()
    {
        var history = new CainiaoPrintHistory();
        using (var before = new Fixture(history: history))
        {
            before.Send(RealPrint);
            AssertPrintedExactly(before, 1);
        }

        using var after = new Fixture(history: history);                              // listener rebuilt
        after.Send(RealPrint);

        AssertPrintedExactly(after, 0);
        Assert.True(history.TryGetOutcome("taskId9e2935e9", out var failure));
        Assert.Null(failure);
    }

    [Fact]
    public async Task A_preview_for_a_printer_that_is_not_installed_is_not_reported_as_sent()
    {
        using var f = new Fixture(configuredPrinter: "Unplugged Printer", printPreviews: true);
        f.Listener.Start();

        var url = f.Send(CainiaoProtocolTests.RealPrintCommand).GetProperty("previewURL").GetString()!;

        Assert.Equal(0, f.Listener.PendingJobs);
        using var http = new HttpClient();
        var html = await http.GetStringAsync(url);
        Assert.Contains("没有找到可用的打印机", html);
        Assert.Contains("lpPrint", html);
        Assert.DoesNotContain("已发送到打印机", html);
        var press = await http.PostAsync(url + "/print", null);
        Assert.Equal(HttpStatusCode.Conflict, press.StatusCode);
    }

    [Theory]
    [InlineData("http://10.0.0.5", "10.0.0.5", true)]
    [InlineData("http://erp.example.com", "*.example.com", true)]
    [InlineData("http://example.com", "*.example.com", true)]
    [InlineData("http://example.com.evil.io", "*.example.com", false)]
    [InlineData("http://10.0.0.6", "10.0.0.5", false)]
    [InlineData("http://anything.io", "*.", false)]
    [InlineData("http://10.0.0.5", "http://10.0.0.5:8080/", true)]
    public void Extra_allowed_origins_from_settings(string origin, string allowed, bool expected) =>
        Assert.Equal(expected, CainiaoCompatListener.IsAllowedOrigin(origin, new[] { allowed }));

    [Fact]
    public void Outcome_of_a_task_is_available_once_it_printed()
    {
        using var f = new Fixture();
        var real = CainiaoProtocolTests.RealPrintCommand.Replace("\"preview\":true", "\"preview\":false");

        f.Send(real);

        string? failure = "unset";
        Assert.True(SpinWait.SpinUntil(() => f.Listener.TryGetOutcome("taskId9e2935e9", out failure), TimeSpan.FromSeconds(5)));
        Assert.Null(failure);
        Assert.Equal("taskId9e2935e9", CainiaoCompatListener.TaskIdOf(real));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("http://b.fbdshipping.com", true)]
    [InlineData("https://www.FBDshipping.com:8443", true)]
    [InlineData("http://localhost:13528", true)]
    [InlineData("http://127.0.0.1:5000", true)]
    [InlineData("https://evil.example.com", false)]
    [InlineData("http://fbdshipping.com.evil.io", false)]
    [InlineData("null", false)]
    public void Only_mofang_and_this_pc_may_open_the_socket(string? origin, bool allowed) =>
        Assert.Equal(allowed, CainiaoCompatListener.IsAllowedOrigin(origin));

    [Fact]
    public async Task A_socket_from_another_website_is_refused()
    {
        using var f = new Fixture();
        f.Listener.Start();

        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Origin", "https://evil.example.com");
        await Assert.ThrowsAnyAsync<WebSocketException>(
            () => ws.ConnectAsync(new Uri($"ws://localhost:{f.Port}"), CancellationToken.None));
        Assert.Contains(f.Logs, l => l.Contains("refused"));
    }

    [Theory]
    [InlineData(32, true)]
    [InlineData(183, true)]
    [InlineData(5, false)]
    public void Only_sharing_and_already_exists_errors_count_as_port_busy(int code, bool busy) =>
        Assert.Equal(busy, CainiaoCompatListener.IsPortConflict(code));

    [Fact]
    public async Task Browser_style_websocket_round_trip_works_like_mofang()
    {
        using var f = new Fixture();
        f.Listener.Start();

        // 魔方 opens one socket per command, sends once, closes on the first reply.
        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Origin", "http://b.fbdshipping.com");
        await ws.ConnectAsync(new Uri($"ws://localhost:{f.Port}"), CancellationToken.None);
        await ws.SendAsync(Encoding.UTF8.GetBytes("""{"cmd":"getPrinters","requestID":"123458976","version":"1.0"}"""),
            WebSocketMessageType.Text, true, CancellationToken.None);

        var buffer = new byte[64 * 1024];
        var result = await ws.ReceiveAsync(buffer, new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
        var reply = JsonDocument.Parse(Encoding.UTF8.GetString(buffer, 0, result.Count)).RootElement;
        Assert.Equal("123458976", reply.GetProperty("requestID").GetString());
        Assert.Equal("Configured Printer", reply.GetProperty("defaultPrinter").GetString());

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
        Assert.Equal("http://b.fbdshipping.com", f.Listener.Stats.Snapshot().LastOrigin);
    }

    [Fact]
    public async Task Test_endpoints_serve_a_template_and_label_image_for_the_settings_test_button()
    {
        using var f = new Fixture();
        f.Listener.Start();
        using var http = new HttpClient();

        var template = await http.GetStringAsync($"http://localhost:{f.Port}/_test/template");
        var png = await http.GetByteArrayAsync($"http://localhost:{f.Port}/_test/label.png");

        var page = CainiaoTemplate.Parse(template, JsonDocument.Parse("""{"imgSrc":"http://x/a.png"}""").RootElement);
        Assert.Equal(100, page.WidthMm);
        Assert.Equal(150, page.HeightMm);
        Assert.Equal(0x89, png[0]); // PNG signature
    }

    [Fact]
    public async Task The_settings_test_command_prints_through_the_listener_itself()
    {
        using var f = new Fixture();
        f.Listener.Start();

        var reply = await CainiaoWsClient.SendAsync(
            f.Port, CainiaoCompatListener.BuildTestCommand(f.Port, "BIXOLON XD3"), TimeSpan.FromSeconds(5));

        Assert.True(CainiaoWsClient.IsSuccess(reply, out _));
        Assert.True(SpinWait.SpinUntil(() => { lock (f.PrintedTo) return f.PrintedTo.Count == 1; }, TimeSpan.FromSeconds(10)),
            string.Join(Environment.NewLine, f.Logs));
        Assert.Equal("BIXOLON XD3", f.PrintedTo[0]);
        Assert.True(SpinWait.SpinUntil(() => f.Listener.PendingJobs == 0, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Reprinting_a_stored_preview_failure_turns_it_into_a_real_print()
    {
        var command = CainiaoWsClient.AsRealPrint(CainiaoProtocolTests.RealPrintCommand);

        var task = CainiaoProtocol.ReadPrintTask(JsonDocument.Parse(command).RootElement);
        Assert.False(task.Preview);
        Assert.Equal("taskId9e2935e9", task.TaskId);
    }

    [Fact]
    public void A_busy_port_is_reported_instead_of_throwing()
    {
        using var blocker = new Fixture();
        blocker.Listener.Start();
        var logs = new List<string>();
        using var second = new CainiaoCompatListener(
            new CainiaoCompatConfig(), logs.Add, port: blocker.Port, queueStorePath: null);

        second.Start();

        Assert.False(second.IsListening);
        Assert.True(second.PortInUse);
        Assert.NotNull(second.BindError);
        Assert.Contains(logs, l => l.Contains(blocker.Port.ToString()));
    }
}
