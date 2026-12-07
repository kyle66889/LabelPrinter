using System.Text.Json;
using System.Text.Json.Nodes;

namespace LabelPrinter.Services;

public sealed record CainiaoRequest(string Cmd, string? RequestId, JsonElement Root);

public sealed record CainiaoContent(string TemplateUrl, JsonElement? Data);

public sealed record CainiaoDocument(string? DocumentId, IReadOnlyList<CainiaoContent> Contents);

public sealed record CainiaoPrintTask(string? TaskId, bool Preview, string? Printer, IReadOnlyList<CainiaoDocument> Documents);

/// <summary>
/// JSON messages of the Cainiao print component's WebSocket protocol (ws://localhost:13528),
/// limited to what 魔方 sends: getPrinters and print. Pure functions — no I/O.
/// Field names follow the original component (requestID, taskID, previewURL…), which
/// 魔方's foreign.js reads verbatim.
/// </summary>
public static class CainiaoProtocol
{
    public static CainiaoRequest Parse(string message)
    {
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(message);
            root = doc.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Not JSON: {ex.Message}", ex);
        }

        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("cmd", out var cmd)
            || cmd.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(cmd.GetString()))
        {
            throw new FormatException("Message has no \"cmd\".");
        }

        return new CainiaoRequest(cmd.GetString()!, ReadString(root, "requestID"), root);
    }

    public static CainiaoPrintTask ReadPrintTask(JsonElement root)
    {
        if (!root.TryGetProperty("task", out var task) || task.ValueKind != JsonValueKind.Object)
            throw BadCommand("print command has no \"task\"");

        var documents = new List<CainiaoDocument>();
        if (task.TryGetProperty("documents", out var docs) && docs.ValueKind == JsonValueKind.Array)
        {
            foreach (var doc in docs.EnumerateArray())
            {
                var contents = new List<CainiaoContent>();
                if (doc.TryGetProperty("contents", out var items) && items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in items.EnumerateArray())
                    {
                        var url = ReadString(item, "templateURL");
                        if (string.IsNullOrWhiteSpace(url))
                            throw BadCommand("a content has no \"templateURL\"");
                        JsonElement? data = item.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object
                            ? d.Clone()
                            : null;
                        contents.Add(new CainiaoContent(url, data));
                    }
                }

                if (contents.Count == 0)
                    throw BadCommand("a document has no contents");
                documents.Add(new CainiaoDocument(ReadString(doc, "documentID"), contents));
            }
        }

        if (documents.Count == 0)
            throw BadCommand("print task has no documents");

        var preview = task.TryGetProperty("preview", out var p) && p.ValueKind == JsonValueKind.True;
        var printer = ReadString(task, "printer");
        return new CainiaoPrintTask(
            ReadString(task, "taskID"),
            preview,
            string.IsNullOrWhiteSpace(printer) ? null : printer.Trim(),
            documents);
    }

    public static string PrintersResponse(string? requestId, IEnumerable<string> printers, string defaultPrinter)
    {
        var list = new JsonArray();
        foreach (var name in printers)
            list.Add(new JsonObject { ["name"] = name, ["status"] = "enable" });

        var obj = Base("getPrinters", requestId, "success");
        obj["defaultPrinter"] = defaultPrinter;
        obj["printers"] = list;
        return obj.ToJsonString();
    }

    public static string PrintAccepted(string? requestId, string? taskId, string? previewUrl = null)
    {
        var obj = Base("print", requestId, "success");
        obj["taskID"] = taskId;
        if (previewUrl is not null)
            obj["previewURL"] = previewUrl;
        return obj.ToJsonString();
    }

    public static string Failed(string cmd, string? requestId, string? taskId, string message)
    {
        var obj = Base(cmd, requestId, "failed", message);
        if (taskId is not null)
            obj["taskID"] = taskId;
        return obj.ToJsonString();
    }

    /// <summary>Generic success for commands 魔方 might send but LabelPrinter has nothing to do for.</summary>
    public static string Ok(string cmd, string? requestId) => Base(cmd, requestId, "success").ToJsonString();

    private static JsonObject Base(string cmd, string? requestId, string status, string msg = "") => new()
    {
        ["cmd"] = cmd,
        ["requestID"] = requestId,
        ["status"] = status,
        ["msg"] = msg
    };

    private static string? ReadString(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object
        && obj.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static CainiaoJobException BadCommand(string message) => new(CainiaoFailure.BadCommand, message);
}
