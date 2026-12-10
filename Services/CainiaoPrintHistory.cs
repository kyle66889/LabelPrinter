namespace LabelPrinter.Services;

/// <summary>
/// What 魔方 printed recently, owned by PrintHostService so it survives Save and Apply (which
/// rebuilds the listener).
///
/// Duplicate guard: the same label (same template + data) is sent to the printer at most once
/// while it is queued or printing and for <see cref="DuplicateWindow"/> after it printed (not after
/// it was queued: a long queue must not let a re-click through), whichever way it arrives — a real print, a preview that is
/// auto-printed, the preview page's Print button, a repeat click. Printing one label too few is
/// recoverable (the operator sees "already printed" and can print again after the window);
/// printing it twice puts a second shipping label into circulation. A print that FAILS is
/// forgotten at once, so the operator's retry is never blocked.
///
/// Also keeps the outcome of recent tasks so the settings Test button can report the real result.
/// </summary>
public sealed class CainiaoPrintHistory
{
    public static readonly TimeSpan DuplicateWindow = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Safety net for a queued label whose job never reports back (it should always do so):
    /// after this long it stops blocking re-prints.
    /// </summary>
    public static readonly TimeSpan MaxPending = TimeSpan.FromMinutes(30);

    private const int MaxOutcomes = 500;

    private readonly Func<DateTime> _now;
    private readonly object _gate = new();

    // Pending = queued or printing: always a duplicate, however long the queue takes. Once it
    // printed, At is the print time and the window runs from there.
    private readonly Dictionary<string, (DateTime At, bool Pending)> _recent = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _outcomes = new(StringComparer.Ordinal);
    private readonly Queue<string> _outcomeOrder = new();

    public CainiaoPrintHistory(Func<DateTime>? now = null) => _now = now ?? (() => DateTime.UtcNow);

    /// <summary>
    /// What a task prints: every content's template + data, in order. The data is compared by
    /// value, not as raw text: the same command reaches the queue re-serialized (a preview turned
    /// into a real print, a failure-list retry), which escapes "&amp;" or Chinese differently and
    /// adds or drops whitespace — it must still be the same label.
    /// </summary>
    public static string Signature(CainiaoPrintTask task) =>
        string.Join("\n", task.Documents.SelectMany(d => d.Contents)
            .Select(c => c.TemplateUrl + "\u0001" + (c.Data is { } data ? Canonical(data) : "")));

    private static readonly System.Text.Json.JsonWriterOptions CanonicalWriter = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false
    };

    /// <summary>The JSON value written one fixed way: strings by value, numbers as sent, properties in order.</summary>
    internal static string Canonical(System.Text.Json.JsonElement element)
    {
        using var buffer = new MemoryStream();
        using (var writer = new System.Text.Json.Utf8JsonWriter(buffer, CanonicalWriter))
            Write(writer, element);
        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());

        static void Write(System.Text.Json.Utf8JsonWriter w, System.Text.Json.JsonElement e)
        {
            switch (e.ValueKind)
            {
                case System.Text.Json.JsonValueKind.Object:
                    w.WriteStartObject();
                    foreach (var p in e.EnumerateObject())
                    {
                        w.WritePropertyName(p.Name);
                        Write(w, p.Value);
                    }
                    w.WriteEndObject();
                    break;
                case System.Text.Json.JsonValueKind.Array:
                    w.WriteStartArray();
                    foreach (var item in e.EnumerateArray())
                        Write(w, item);
                    w.WriteEndArray();
                    break;
                case System.Text.Json.JsonValueKind.String:
                    w.WriteStringValue(e.GetString());
                    break;
                case System.Text.Json.JsonValueKind.Number:
                    w.WriteRawValue(e.GetRawText(), skipInputValidation: true);
                    break;
                case System.Text.Json.JsonValueKind.True:
                    w.WriteBooleanValue(true);
                    break;
                case System.Text.Json.JsonValueKind.False:
                    w.WriteBooleanValue(false);
                    break;
                default:
                    w.WriteNullValue();
                    break;
            }
        }
    }

    /// <summary>
    /// Records that this label is queued to print. False when the same label is still queued or
    /// printing, or printed within the window; <paramref name="ago"/> then says how long ago it
    /// was queued (<paramref name="pending"/> true) or printed.
    /// </summary>
    public bool TryRegister(CainiaoPrintTask task, out TimeSpan ago, out bool pending)
    {
        var key = Signature(task);
        var now = _now();
        lock (_gate)
        {
            foreach (var old in _recent.Where(kv => now - kv.Value.At > (kv.Value.Pending ? MaxPending : DuplicateWindow))
                         .Select(kv => kv.Key).ToList())
                _recent.Remove(old);

            if (_recent.TryGetValue(key, out var entry))
            {
                ago = now - entry.At;
                pending = entry.Pending;
                return false;
            }

            _recent[key] = (now, true);
            ago = TimeSpan.Zero;
            pending = false;
            return true;
        }
    }

    public bool TryRegister(CainiaoPrintTask task, out TimeSpan ago) => TryRegister(task, out ago, out _);

    /// <summary>The label went to the printer: the duplicate window starts now.</summary>
    public void MarkPrinted(CainiaoPrintTask task)
    {
        var key = Signature(task);
        var now = _now();
        lock (_gate)
            _recent[key] = (now, false);
    }

    /// <summary>Undoes <see cref="TryRegister"/> for a label that did not print (failed / not queued).</summary>
    public void Forget(CainiaoPrintTask task)
    {
        var key = Signature(task);
        lock (_gate)
            _recent.Remove(key);
    }

    public void RecordOutcome(string taskId, string? failReason)
    {
        lock (_gate)
        {
            if (!_outcomes.ContainsKey(taskId))
                _outcomeOrder.Enqueue(taskId);
            _outcomes[taskId] = failReason;
            while (_outcomeOrder.Count > MaxOutcomes)
                _outcomes.Remove(_outcomeOrder.Dequeue());
        }
    }

    /// <summary>True once the task's job ran: <paramref name="failReason"/> null = printed.</summary>
    public bool TryGetOutcome(string taskId, out string? failReason)
    {
        lock (_gate)
            return _outcomes.TryGetValue(taskId, out failReason);
    }
}
