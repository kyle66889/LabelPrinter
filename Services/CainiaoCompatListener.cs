using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using LabelPrinter.Printing;

namespace LabelPrinter.Services;

/// <summary>
/// Stands in for the Cainiao print component (菜鸟云打印组件) on ws://localhost:13528 so 魔方
/// (b.fbdshipping.com) prints through LabelPrinter with no change on its side — and no longer
/// breaks when Cainiao auto-upgrades to a version 魔方 doesn't support.
///
/// 魔方 (assets/foreign/foreign.js) opens one WebSocket per command, sends one JSON message,
/// and closes on the first reply. It only uses:
///   getPrinters                 → fills the "Label 打印机" / "Packing slip 打印机" dropdowns
///   print (preview=false)       → reply ignored; we queue it and print in the background
///   print (preview=true)        → window.open(reply.previewURL). 一票一件 sends every label
///                                 this way, so by default (PrintPreviews) we also queue it as a
///                                 real print and the preview page just confirms and closes.
/// The same port also serves the preview pages (with a Print button when not auto-printed)
/// and the settings Test button's sample files.
/// </summary>
public sealed class CainiaoCompatListener : IDisposable
{
    public const int DefaultPort = 13528;

    /// <summary>Pass as queueStorePath to persist pending jobs at <see cref="CainiaoPrintQueue.DefaultStorePath"/>.</summary>
    public const string DefaultQueueStore = "<default>";

    private const int MaxMessageBytes = 4 * 1024 * 1024;
    private const int MaxLoggedCommandChars = 2048;
    private const long MaxImageBytes = 20L * 1024 * 1024;
    private const long MaxTemplateBytes = 1024 * 1024;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private readonly CainiaoCompatConfig _config;
    private readonly Action<string> _log;
    private readonly Func<IReadOnlyCollection<string>> _installedPrinters;
    private readonly Func<string?> _systemDefaultPrinter;
    private readonly Action<string, string, string?, string> _reportFailure;
    private readonly CainiaoTaskResolver _resolver;
    private readonly CainiaoPrintQueue _queue;
    private readonly CainiaoPreviewStore _previews = new();
    private readonly CainiaoPrintHistory _history;

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public int Port { get; }
    public bool IsListening => _listener?.IsListening == true;

    /// <summary>Why the last <see cref="Start"/> could not listen; null when it could (or was never called).</summary>
    public string? BindError { get; private set; }

    /// <summary>True when the last bind failed because another program holds the port.</summary>
    public bool PortInUse { get; private set; }

    // HttpListener error codes meaning "someone else has this port/prefix", as opposed to e.g.
    // access denied (5): ERROR_SHARING_VIOLATION (a plain socket, like the Cainiao component) and
    // ERROR_ALREADY_EXISTS (another HTTP.sys app registered the same prefix).
    internal static bool IsPortConflict(int errorCode) => errorCode is 32 or 183;
    public CainiaoRequestStats Stats { get; }

    /// <summary>Real print jobs queued or in progress.</summary>
    public int PendingJobs => _queue.PendingCount;

    public CainiaoCompatListener(
        CainiaoCompatConfig config,
        Action<string> log,
        CainiaoRequestStats? stats = null,
        int port = DefaultPort,
        Func<IReadOnlyCollection<string>>? installedPrinters = null,
        Func<string?>? systemDefaultPrinter = null,
        Func<string, string>? fetchText = null,
        Func<string, byte[]>? fetchBytes = null,
        Action<CainiaoPreparedPrint, string>? print = null,
        Action<string, string, string?, string>? reportFailure = null,
        string? queueStorePath = DefaultQueueStore,
        CainiaoPrintHistory? history = null)
    {
        _history = history ?? new CainiaoPrintHistory();
        _config = config;
        _log = log;
        Stats = stats ?? new CainiaoRequestStats();
        Port = port;
        _installedPrinters = installedPrinters ?? InstalledPrinters;
        _systemDefaultPrinter = systemDefaultPrinter ?? SystemDefaultPrinter;
        _reportFailure = reportFailure ?? LodopFailureReport.RecordCainiao;
        _resolver = new CainiaoTaskResolver(fetchText ?? FetchText);
        var runner = new CainiaoJobRunner(_resolver, fetchBytes ?? FetchBytes);

        _queue = new CainiaoPrintQueue(
            configuredPrinter: () => _config.PrinterName,
            installedPrinters: _installedPrinters,
            prepare: runner.Prepare,
            print: print ?? ((prepared, printer) => CainiaoImagePrinter.Print(printer, prepared, "LabelPrinter 魔方")),
            log: _log,
            reportFailure: _reportFailure,
            storePath: queueStorePath == DefaultQueueStore ? CainiaoPrintQueue.DefaultStorePath : queueStorePath,
            onFinished: OnJobFinished,
            onRestored: OnJobRestored,
            routeA4Separately: () => _config.RouteA4Separately,
            a4Printer: () => _config.A4PrinterName);
    }

    /// <summary>
    /// A job left on disk by a crash is about to print again: count it as printed now, so an
    /// operator who re-clicks the same label right after the restart doesn't get a second one.
    /// (After Save and Apply the job is already counted; this is then a no-op.)
    /// </summary>
    private void OnJobRestored(string command)
    {
        try
        {
            _history.TryRegister(CainiaoProtocol.ReadPrintTask(CainiaoProtocol.Parse(command).Root), out _);
        }
        catch
        {
            // unreadable: the worker reports it as bad_command
        }
    }

    /// <summary>
    /// The result of a queued task once its job has run: true with <paramref name="failReason"/>
    /// null when it printed, true with the reason when it failed, false while unknown/pending.
    /// </summary>
    public bool TryGetOutcome(string taskId, out string? failReason) => _history.TryGetOutcome(taskId, out failReason);

    private void OnJobFinished(string command, string? failure)
    {
        CainiaoPrintTask task;
        try
        {
            task = CainiaoProtocol.ReadPrintTask(CainiaoProtocol.Parse(command).Root);
        }
        catch
        {
            return;
        }

        // A label that did not print must never block the operator's retry. A partly printed
        // task stays registered (its first part is on paper); the failure list's retry carries
        // only the unprinted documents, which is a different label and is not held back.
        if (failure is null or CainiaoFailure.PartialPrint)
            _history.MarkPrinted(task);
        else
            _history.Forget(task);
        if (task.TaskId is { } id)
            _history.RecordOutcome(id, failure);
    }

    /// <summary>
    /// Browsers send Origin on WebSocket upgrades; only 魔方 (any *.fbdshipping.com) and this PC
    /// may drive the printer. No Origin = not a browser page (the settings Test button, failure
    /// retry). Anything else is refused so an unrelated web page can't print or make this app
    /// fetch arbitrary URLs. <paramref name="extraHosts"/> (CainiaoCompat.AllowedOrigins) adds
    /// hosts for a 魔方 reached another way, e.g. "10.0.0.5" or "*.example.com".
    /// </summary>
    internal static bool IsAllowedOrigin(string? origin, IEnumerable<string>? extraHosts = null)
    {
        if (string.IsNullOrWhiteSpace(origin))
            return true;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri))
            return false;
        var host = uri.Host.TrimEnd('.');
        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
               || host == "127.0.0.1" || host == "[::1]" || host == "::1"
               || HostMatches(host, "*.fbdshipping.com")
               || (extraHosts?.Any(h => HostMatches(host, h)) ?? false);
    }

    /// <summary>"example.com" matches only itself; "*.example.com" matches it and every subdomain.</summary>
    private static bool HostMatches(string host, string pattern)
    {
        pattern = pattern.Trim().TrimEnd('/', '.');
        // Accept a pasted address too: "http://10.0.0.5:8080/" means host 10.0.0.5.
        if (pattern.Contains("://") && Uri.TryCreate(pattern, UriKind.Absolute, out var asUri))
            pattern = asUri.Host;
        if (pattern.Length == 0)
            return false;
        if (!pattern.StartsWith("*.", StringComparison.Ordinal))
            return host.Equals(pattern, StringComparison.OrdinalIgnoreCase);
        var domain = pattern[2..];
        return domain.Length > 0
               && (host.Equals(domain, StringComparison.OrdinalIgnoreCase)
                   || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase));
    }

    public void Start()
    {
        Stop();
        BindError = null;
        PortInUse = false;
        const int maxAttempts = 4;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://localhost:{Port}/");
            try
            {
                listener.Start();
                _listener = listener;
                break;
            }
            catch (HttpListenerException ex)
            {
                listener.Close();
                if (attempt == maxAttempts)
                {
                    BindError = $"{ex.Message} (code {ex.ErrorCode})";
                    PortInUse = IsPortConflict(ex.ErrorCode);
                    _log($"魔方-compat: failed to listen on {Port}: {BindError}." + (PortInUse
                        ? " Is the Cainiao print component (菜鸟打印组件) still running? Uninstall it or stop it from auto-starting."
                        : ""));
                    return;
                }

                Thread.Sleep(300);
            }
        }

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var l = _listener!;
        _loop = Task.Run(() => AcceptLoopAsync(l, token));
        _log($"魔方-compat: listening on ws://localhost:{Port} -> {(_config.PrinterName is { Length: > 0 } p ? p : "(printer from 魔方)")}");
    }

    public void Stop()
    {
        _cts?.Cancel();
        if (_listener is { } l)
        {
            try { if (l.IsListening) l.Stop(); } catch { /* ignore */ }
            try { _loop?.Wait(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }
            l.Close();
        }

        _listener = null;
        _loop = null;
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose()
    {
        Stop();
        _queue.Dispose();
    }

    /// <summary>Handles one protocol message and returns the reply. Never throws.</summary>
    internal string HandleMessage(string message, string? origin)
    {
        CainiaoRequest request;
        try
        {
            request = CainiaoProtocol.Parse(message);
        }
        catch (FormatException ex)
        {
            _log($"魔方-compat: ignored invalid message ({ex.Message}): {Truncate(message)}");
            return CainiaoProtocol.Failed("", null, null, ex.Message);
        }

        Stats.Record(request.Cmd, origin);
        _log($"魔方-compat <- {request.Cmd}: {Truncate(message)}");

        try
        {
            return request.Cmd switch
            {
                "getPrinters" => GetPrinters(request),
                "print" => Print(request, message),
                _ => CainiaoProtocol.Ok(request.Cmd, request.RequestId)
            };
        }
        catch (Exception ex)
        {
            _log($"魔方-compat: {request.Cmd} failed: {ex.Message}");
            return CainiaoProtocol.Failed(request.Cmd, request.RequestId, null, ex.Message);
        }
    }

    private string GetPrinters(CainiaoRequest request)
    {
        var printers = _installedPrinters();
        var configured = _config.PrinterName;
        var def = !string.IsNullOrWhiteSpace(configured) ? configured : _systemDefaultPrinter() ?? printers.FirstOrDefault() ?? "";
        return CainiaoProtocol.PrintersResponse(request.RequestId, printers, def);
    }

    private string Print(CainiaoRequest request, string rawMessage)
    {
        CainiaoPrintTask task;
        try
        {
            task = CainiaoProtocol.ReadPrintTask(request.Root);
        }
        catch (CainiaoJobException ex)
        {
            _log($"魔方 FAIL [{ex.Reason}] — {ex.Message}");
            return CainiaoProtocol.Failed("print", request.RequestId, null, ex.Message);
        }

        if (task.Preview)
            return Preview(request, task, rawMessage);

        // A duplicate still answers "success": 魔方 would otherwise show an error and invite
        // another click. The operator sees the SKIP line in the run log.
        return Enqueue(task, rawMessage) == EnqueueResult.QueueFull
            ? CainiaoProtocol.Failed("print", request.RequestId, task.TaskId, "Print queue full, retry shortly.")
            : CainiaoProtocol.PrintAccepted(request.RequestId, task.TaskId);
    }

    internal enum EnqueueResult { Queued, Duplicate, QueueFull }

    /// <summary>
    /// The one way into the print queue. Skips a label already sent within
    /// <see cref="CainiaoPrintHistory.DuplicateWindow"/> (never print the same label twice);
    /// a full queue is logged and recorded as a failure.
    /// </summary>
    private EnqueueResult Enqueue(CainiaoPrintTask task, string command)
    {
        if (!_history.TryRegister(task, out var ago, out var pending))
        {
            _log(pending
                ? $"魔方 SKIP duplicate: task '{task.TaskId}' — the same label is still queued/printing (queued {ago.TotalSeconds:0}s ago); not printing it twice."
                : $"魔方 SKIP duplicate: task '{task.TaskId}' — the same label was printed {ago.TotalSeconds:0}s ago; " +
                  $"not printing it again (allowed again {CainiaoPrintHistory.DuplicateWindow.TotalSeconds:0}s after it printed).");
            return EnqueueResult.Duplicate;
        }

        if (!_queue.TryEnqueue(command, out var depth))
        {
            _history.Forget(task);
            _log($"魔方 FAIL [{CainiaoFailure.QueueFull}] task '{task.TaskId}' — max={CainiaoPrintQueue.DefaultMaxQueued}");
            _reportFailure(CainiaoFailure.QueueFull, task.Documents[0].Contents[0].TemplateUrl, null, command);
            return EnqueueResult.QueueFull;
        }

        _log($"魔方 queued: task '{task.TaskId}', {task.Documents.Count} page(s), printer '{task.Printer ?? "(default)"}' (depth {depth}).");
        return EnqueueResult.Queued;
    }

    /// <summary>
    /// Target printer(s) for a resolved task, or null when any required printer isn't installed on
    /// this PC (so previews never claim "already printed" when a label or A4 sheet would fail).
    /// </summary>
    private string? PrinterFor(CainiaoPrintTask task, IReadOnlyList<CainiaoPage> pages)
    {
        var installed = _installedPrinters();
        if (!_config.RouteA4Separately || pages.Count == 0)
        {
            var printer = CainiaoPrintQueue.ChoosePrinter(task.Printer, _config.PrinterName, installed);
            return printer is not null && installed.Any(p => string.Equals(p, printer, StringComparison.OrdinalIgnoreCase))
                ? printer
                : null;
        }

        var targets = new List<string>();
        foreach (var page in pages)
        {
            var printer = CainiaoPrintQueue.ChoosePrinterForPage(
                task.Printer, page.IsA4, _config.PrinterName, routeA4Separately: true, _config.A4PrinterName, installed);
            if (printer is null || !installed.Any(p => string.Equals(p, printer, StringComparison.OrdinalIgnoreCase)))
                return null;
            if (!targets.Any(t => string.Equals(t, printer, StringComparison.OrdinalIgnoreCase)))
                targets.Add(printer);
        }

        return targets.Count == 0 ? null : string.Join(" + ", targets);
    }

    internal const string NoPrinterText =
        "没有找到可用的打印机（没选或已拔掉/卸载），这张没有打印。请在 LabelPrinter 设置里选择魔方打印机（如开启了 A4 分流，也请检查 A4 打印机）后再点打印。" +
        " / No installed printer — not printed. Pick the 魔方 printer (and A4 printer if A4 routing is enabled) in LabelPrinter settings.";

    private string Preview(CainiaoRequest request, CainiaoPrintTask task, string rawMessage)
    {
        try
        {
            // Resolving first validates the template, so a bad one fails here, not in the queue.
            var pages = _resolver.Resolve(task);
            var realPrint = CainiaoWsClient.AsRealPrint(rawMessage);

            string? sentTo = null;
            string? warning = null;
            var duplicate = false;
            if (_config.PrintPreviews)
            {
                var printer = PrinterFor(task, pages);
                if (printer is null)
                {
                    warning = NoPrinterText;
                    _log($"魔方 FAIL [{CainiaoFailure.NoPrinter}] preview task '{task.TaskId}' not auto-printed — no printer selected or installed " +
                         $"(requested '{task.Printer}', configured '{_config.PrinterName}', routeA4={_config.RouteA4Separately}, a4='{_config.A4PrinterName}'); showing the Print button.");
                }
                else
                {
                    var result = Enqueue(task, realPrint);
                    if (result == EnqueueResult.Queued)
                        sentTo = printer;
                    duplicate = result == EnqueueResult.Duplicate;
                }
            }

            var id = _previews.Add(pages, realPrint, sentTo, duplicate, warning);
            var url = $"http://localhost:{Port}/preview/{id}";
            _log($"魔方 preview: task '{task.TaskId}', {pages.Count} page(s) -> {url}" +
                 (sentTo is not null ? $" (printing on '{sentTo}')" : duplicate ? " (duplicate, not printed)" : ""));
            return CainiaoProtocol.PrintAccepted(request.RequestId, task.TaskId, url);
        }
        catch (CainiaoJobException ex)
        {
            var target = ex.Target ?? task.Documents[0].Contents[0].TemplateUrl;
            _log($"魔方 FAIL [{ex.Reason}] preview '{target}' — {ex.Message}");
            _reportFailure(ex.Reason, target, ex.Message, rawMessage);
            return CainiaoProtocol.Failed("print", request.RequestId, task.TaskId, ex.Message);
        }
    }

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync().WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                if (!listener.IsListening)
                    break;
                _log($"魔方-compat listener error: {ex.Message}");
                continue;
            }

            _ = Task.Run(() => HandleContextAsync(ctx, token), token);
        }
    }

    private async Task HandleContextAsync(HttpListenerContext ctx, CancellationToken token)
    {
        try
        {
            if (ctx.Request.IsWebSocketRequest)
            {
                var origin = ctx.Request.Headers["Origin"];
                if (!IsAllowedOrigin(origin, _config.AllowedOrigins))
                {
                    _log($"魔方-compat: refused a WebSocket from '{origin}' (only 魔方 / this PC may print here; " +
                         "add the host to LabelPrinter:CainiaoCompat:AllowedOrigins in appsettings.json if this is 魔方).");
                    Respond(ctx, 403, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Forbidden origin"));
                    return;
                }

                await HandleWebSocketAsync(ctx, token).ConfigureAwait(false);
                return;
            }

            HandleHttp(ctx);
        }
        catch (Exception ex)
        {
            _log($"魔方-compat request failed: {ex.Message}");
            try { ctx.Response.Abort(); } catch { /* ignore */ }
        }
    }

    private async Task HandleWebSocketAsync(HttpListenerContext ctx, CancellationToken token)
    {
        var origin = ctx.Request.Headers["Origin"];
        var wsContext = await ctx.AcceptWebSocketAsync(subProtocol: null).ConfigureAwait(false);
        using var socket = wsContext.WebSocket;
        var buffer = new byte[16 * 1024];

        while (socket.State == WebSocketState.Open && !token.IsCancellationRequested)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await CloseQuietlyAsync(socket).ConfigureAwait(false);
                    return;
                }

                message.Write(buffer, 0, result.Count);
                if (message.Length > MaxMessageBytes)
                {
                    await socket.CloseAsync(WebSocketCloseStatus.MessageTooBig, "too big", CancellationToken.None).ConfigureAwait(false);
                    return;
                }
            } while (!result.EndOfMessage);

            var reply = HandleMessage(Encoding.UTF8.GetString(message.ToArray()), origin);
            await socket.SendAsync(Encoding.UTF8.GetBytes(reply), WebSocketMessageType.Text, true, token).ConfigureAwait(false);
        }
    }

    private static async Task CloseQuietlyAsync(WebSocket socket)
    {
        try
        {
            if (socket.State is WebSocketState.CloseReceived or WebSocketState.Open)
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // peer already gone
        }
    }

    private void HandleHttp(HttpListenerContext ctx)
    {
        var path = ctx.Request.Url?.AbsolutePath ?? "/";
        var get = ctx.Request.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase);

        if (get && path.StartsWith("/preview/", StringComparison.OrdinalIgnoreCase)
            && _previews.TryGetHtml(path["/preview/".Length..], out var html))
        {
            Respond(ctx, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html));
            return;
        }

        var post = ctx.Request.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase);
        if (post && path.StartsWith("/preview/", StringComparison.OrdinalIgnoreCase)
            && path.EndsWith("/print", StringComparison.OrdinalIgnoreCase))
        {
            if (!IsAllowedOrigin(ctx.Request.Headers["Origin"], _config.AllowedOrigins))
            {
                _log($"魔方-compat: refused a preview print from '{ctx.Request.Headers["Origin"]}'.");
                Respond(ctx, 403, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Forbidden origin"));
                return;
            }

            var (status, text) = PrintPreview(path["/preview/".Length..^"/print".Length]);
            Respond(ctx, status, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(text));
            return;
        }

        if (get && path.Equals("/_test/template", StringComparison.OrdinalIgnoreCase))
        {
            Respond(ctx, 200, "application/xml; charset=utf-8", Encoding.UTF8.GetBytes(TestTemplate));
            return;
        }

        if (get && path.Equals("/_test/label.png", StringComparison.OrdinalIgnoreCase))
        {
            Respond(ctx, 200, "image/png", TestLabelPng.Value);
            return;
        }

        Respond(ctx, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not Found"));
    }

    /// <summary>The preview page's Print button: queue the stored command as a real print.</summary>
    internal (int Status, string Text) PrintPreview(string id)
    {
        if (!_previews.TryGet(id, out var preview))
            return (404, "预览已过期，请在魔方重新打印 / Preview expired, print again from 魔方");

        CainiaoPrintTask task;
        try
        {
            task = CainiaoProtocol.ReadPrintTask(System.Text.Json.JsonDocument.Parse(preview.Command).RootElement);
        }
        catch (Exception ex)
        {
            return (400, ex.Message);
        }

        var printer = PrinterFor(task, preview.Pages);
        if (printer is null)
            return (409, NoPrinterText);

        return Enqueue(task, preview.Command) switch
        {
            EnqueueResult.Queued => (200, $"已发送到打印机 {printer} / Sent to {printer}"),
            EnqueueResult.Duplicate => (409, DuplicateText),
            _ => (503, "打印队列已满，请稍后再试 / Print queue full, retry shortly")
        };
    }

    private static void Respond(HttpListenerContext ctx, int status, string contentType, byte[] body)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = contentType;
        ctx.Response.ContentLength64 = body.Length;
        ctx.Response.OutputStream.Write(body, 0, body.Length);
        ctx.Response.Close();
    }

    internal static readonly string DuplicateText =
        $"这张面单正在排队打印，或 {CainiaoPrintHistory.DuplicateWindow.TotalSeconds:0} 秒内已经打印过，没有重复打印。确实要重打，请等它打完 {CainiaoPrintHistory.DuplicateWindow.TotalSeconds:0} 秒后再点。" +
        $" / Still printing or already printed within {CainiaoPrintHistory.DuplicateWindow.TotalSeconds:0} s — not printed again.";

    /// <summary>The task id inside a print command (used to look up its outcome).</summary>
    public static string TaskIdOf(string command) =>
        CainiaoProtocol.ReadPrintTask(CainiaoProtocol.Parse(command).Root).TaskId ?? "";

    /// <summary>The settings Test button sends a real print command that points here (4x6, one image).</summary>
    public static string BuildTestCommand(int port, string printer) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            cmd = "print",
            requestID = "labelprinter-test",
            version = "1.0",
            task = new
            {
                taskID = "labelprinter-test-" + Guid.NewGuid().ToString("N")[..8],
                preview = false,
                printer,
                documents = new[]
                {
                    new
                    {
                        documentID = "test",
                        contents = new[]
                        {
                            new
                            {
                                templateURL = $"http://localhost:{port}/_test/template",
                                // Same data fields 魔方 sends, so the command also fits its real template.
                                // nonce: each Test is a new label, not a duplicate of the last one.
                                data = new { imgSrc = $"http://localhost:{port}/_test/label.png", autoWidth = 100, autoHeight = 150, nonce = Guid.NewGuid().ToString("N") }
                            }
                        }
                    }
                }
            }
        });

    private const string TestTemplate = """
        <?xml version="1.0" encoding="UTF-8"?>
        <page xmlns="http://cloudprint.cainiao.com/print" width="100" height="150">
          <layout width="100" height="150" left="0" top="0"><image src="<%=_data.imgSrc%>" /></layout>
        </page>
        """;

    // The embedded MZL sample label PDF, rendered once to PNG — 魔方 sends PNG labels.
    private static readonly Lazy<byte[]> TestLabelPng = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("LabelPrinter.sample-label.pdf")
            ?? throw new InvalidOperationException("Embedded sample-label.pdf resource is missing.");
        using var pdf = new MemoryStream();
        stream.CopyTo(pdf);
        var (pages, _) = PdfPagePrinter.RenderPages(pdf.ToArray());
        try
        {
            using var png = new MemoryStream();
            pages[0].Save(png, ImageFormat.Png);
            return png.ToArray();
        }
        finally
        {
            foreach (var p in pages)
                p.Dispose();
        }
    });

    private static string Truncate(string s) => s.Length <= MaxLoggedCommandChars ? s : s[..MaxLoggedCommandChars] + "…";

    private static IReadOnlyCollection<string> InstalledPrinters()
    {
        var list = new List<string>();
        foreach (string name in PrinterSettings.InstalledPrinters)
            list.Add(name);
        return list;
    }

    private static string? SystemDefaultPrinter()
    {
        try
        {
            var name = new PrinterSettings().PrinterName;
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Templates are a few KB; refuse anything over 1 MB instead of buffering it.</summary>
    private static string FetchText(string url)
    {
        using var response = Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxTemplateBytes)
            throw new InvalidOperationException($"Template is larger than {MaxTemplateBytes / 1024} KB.");
        using var stream = response.Content.ReadAsStream();
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            ms.Write(buffer, 0, read);
            if (ms.Length > MaxTemplateBytes)
                throw new InvalidOperationException($"Template is larger than {MaxTemplateBytes / 1024} KB.");
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static byte[] FetchBytes(string url)
    {
        using var response = Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
        response.EnsureSuccessStatusCode();
        using var stream = response.Content.ReadAsStream();
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        long total = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > MaxImageBytes)
                throw new InvalidOperationException($"image exceeds {MaxImageBytes / (1024 * 1024)} MB limit");
            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }
}
