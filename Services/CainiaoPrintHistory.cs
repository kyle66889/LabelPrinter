namespace LabelPrinter.Services;

/// <summary>
/// What 魔方 printed recently, owned by PrintHostService so it survives Save and Apply (which
/// rebuilds the listener).
///
/// Duplicate guard: the same label (same template + data) is sent to the printer at most once
/// per <see cref="DuplicateWindow"/>, whichever way it arrives — a real print, a preview that is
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
    private const int MaxOutcomes = 500;

    private readonly Func<DateTime> _now;
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTime> _recent = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _outcomes = new(StringComparer.Ordinal);
    private readonly Queue<string> _outcomeOrder = new();

    public CainiaoPrintHistory(Func<DateTime>? now = null) => _now = now ?? (() => DateTime.UtcNow);

    /// <summary>What a task prints: every content's template + data, in order.</summary>
    public static string Signature(CainiaoPrintTask task) =>
        string.Join("\n", task.Documents.SelectMany(d => d.Contents)
            .Select(c => c.TemplateUrl + "\u0001" + (c.Data?.GetRawText() ?? "")));

    /// <summary>
    /// Records that this label is about to be printed. False when the same label was already
    /// sent within the window; <paramref name="ago"/> then says how long ago.
    /// </summary>
    public bool TryRegister(CainiaoPrintTask task, out TimeSpan ago)
    {
        var key = Signature(task);
        var now = _now();
        lock (_gate)
        {
            foreach (var old in _recent.Where(kv => now - kv.Value > DuplicateWindow).Select(kv => kv.Key).ToList())
                _recent.Remove(old);

            if (_recent.TryGetValue(key, out var at))
            {
                ago = now - at;
                return false;
            }

            _recent[key] = now;
            ago = TimeSpan.Zero;
            return true;
        }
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
