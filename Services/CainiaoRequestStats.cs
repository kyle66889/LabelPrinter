namespace LabelPrinter.Services;

public sealed record CainiaoRequestSnapshot(
    int Total, IReadOnlyDictionary<string, int> ByCommand, DateTime? LastAt, string? LastOrigin);

/// <summary>
/// Counts commands received on ws://localhost:13528, so the self-check can tell "魔方 never
/// reached LabelPrinter" (browser blocked / wrong program on the port) from "it did".
/// </summary>
public sealed class CainiaoRequestStats
{
    private readonly object _gate = new();
    private readonly Dictionary<string, int> _byCommand = new(StringComparer.OrdinalIgnoreCase);
    private int _total;
    private DateTime? _lastAt;
    private string? _lastOrigin;

    public void Record(string command, string? origin)
    {
        lock (_gate)
        {
            _total++;
            _byCommand[command] = _byCommand.TryGetValue(command, out var n) ? n + 1 : 1;
            _lastAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(origin))
                _lastOrigin = origin;
        }
    }

    public CainiaoRequestSnapshot Snapshot()
    {
        lock (_gate)
            return new CainiaoRequestSnapshot(_total, new Dictionary<string, int>(_byCommand), _lastAt, _lastOrigin);
    }
}
