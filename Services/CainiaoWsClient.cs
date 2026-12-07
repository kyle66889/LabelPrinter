using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LabelPrinter.Services;

/// <summary>
/// Sends one command to ws://localhost:&lt;port&gt; the way 魔方 does (connect, send, read the
/// first reply, close). Used by the settings Test button and failure-list reprint so they
/// exercise the same path as the real page.
/// </summary>
public static class CainiaoWsClient
{
    public static async Task<string> SendAsync(int port, string message, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://localhost:{port}"), cts.Token).ConfigureAwait(false);
        await ws.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, cts.Token).ConfigureAwait(false);

        var buffer = new byte[16 * 1024];
        using var reply = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await ws.ReceiveAsync(buffer, cts.Token).ConfigureAwait(false);
            reply.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage && result.MessageType != WebSocketMessageType.Close);

        try
        {
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // server may already have closed
        }

        return Encoding.UTF8.GetString(reply.ToArray());
    }

    /// <summary>True when a reply says status "success"; <paramref name="message"/> carries "msg" otherwise.</summary>
    public static bool IsSuccess(string reply, out string message)
    {
        message = "";
        try
        {
            using var doc = JsonDocument.Parse(reply);
            var root = doc.RootElement;
            if (root.TryGetProperty("msg", out var msg) && msg.ValueKind == JsonValueKind.String)
                message = msg.GetString() ?? "";
            return root.TryGetProperty("status", out var status) && status.GetString() == "success";
        }
        catch (JsonException)
        {
            message = reply;
            return false;
        }
    }

    /// <summary>
    /// A stored failure may be a preview command (「批量打印面单」); reprinting from the failure
    /// list means "print it", so force preview=false.
    /// </summary>
    public static string AsRealPrint(string command)
    {
        var node = JsonNode.Parse(command);
        if (node?["task"] is JsonObject task)
            task["preview"] = false;
        return node?.ToJsonString() ?? command;
    }
}
