using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace LabelPrinter.Services;

/// <summary>An item of a <see cref="JsonListFile{T}"/>: <see cref="Id"/> must be unique within the list.</summary>
public interface IJsonListItem
{
    string Id { get; }
}

/// <summary>
/// A small durable list: a JSON array snapshot (<c>path</c>, same format as before) plus an
/// append-only journal (<c>path.journal</c>, one JSON line per add/remove).
///
/// Add and remove only append to the journal, so a long queue costs O(1) disk work per job
/// instead of re-reading and re-writing the whole file each time. The journal is folded back
/// into the snapshot (atomic temp-file swap) when the list empties — the usual state once a
/// queue drains — or once it has grown longer than the list itself.
///
/// Crash safety: every change is written to the journal before any compaction, and the
/// journal's first line names the snapshot it continues (the snapshot file's size and write
/// time). A journal that belongs to an older snapshot — left behind when a crash or a locked
/// file stopped it from being deleted after compaction — is ignored on load, so a finished job
/// can never come back from it. A new journal is created atomically (temp file + swap).
///
/// The list is kept in memory, shared by every instance pointing at the same file under one
/// lock; it is re-read from disk only when the files changed behind its back.
///
/// Best-effort: unreadable files load as empty and failed writes never stop printing, but they
/// are reported through <c>onError</c>; a change the journal could not take is saved by
/// rewriting the snapshot instead.
/// </summary>
public sealed class JsonListFile<T> where T : class, IJsonListItem
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions LineOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Journal lines tolerated before folding them in, beyond the list's own length.</summary>
    internal const int MinJournalBeforeCompact = 200;

    private sealed class State
    {
        public readonly object Gate = new();
        public List<T>? Items;
        public int JournalLines;

        // True when path.journal exists and continues the current snapshot (appends go there);
        // false means the next change starts a fresh journal.
        public bool JournalCurrent;

        // True when a change is only in memory (a write failed): the next change must rewrite the
        // snapshot, not start a fresh journal on top of a snapshot that misses it.
        public bool Dirty;
        public (long, DateTime) SnapshotStamp;
        public (long, DateTime) JournalStamp;
    }

    // One state per file, shared by every instance pointing at it.
    private static readonly ConcurrentDictionary<string, State> States = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _path;
    private readonly string _journal;
    private readonly State _state;
    private readonly Action<string>? _onError;

    public JsonListFile(string path, Action<string>? onError = null)
    {
        _path = Path.GetFullPath(path);
        _journal = _path + ".journal";
        _state = States.GetOrAdd(_path, _ => new State());
        _onError = onError;
    }

    public IReadOnlyList<T> Load()
    {
        lock (_state.Gate)
            return Current().ToList();
    }

    public bool Contains(string id)
    {
        lock (_state.Gate)
            return Current().Any(i => i.Id == id);
    }

    public void Add(T item)
    {
        lock (_state.Gate)
        {
            var items = Current();
            if (items.Any(i => i.Id == item.Id))
                return;
            items.Add(item);
            Record(new[] { new Entry { Add = item } });
        }
    }

    public void RemoveAll(Predicate<T> match)
    {
        lock (_state.Gate)
        {
            var items = Current();
            var removed = items.Where(i => match(i)).Select(i => i.Id).ToList();
            if (removed.Count == 0)
                return;
            items.RemoveAll(match);
            Record(removed.Select(id => new Entry { Remove = id }).ToList());
        }
    }

    private sealed class Entry
    {
        /// <summary>First line only: the snapshot this journal continues (see <see cref="SnapshotId"/>).</summary>
        public string? Base { get; set; }
        public T? Add { get; set; }
        public string? Remove { get; set; }
    }

    private List<T> Current()
    {
        if (_state.Items is null || Stamp(_path) != _state.SnapshotStamp || Stamp(_journal) != _state.JournalStamp)
            Reload();
        return _state.Items!;
    }

    /// <summary>Identifies one snapshot file: its size and write time (fresh at every compaction).</summary>
    private static string SnapshotId((long Length, DateTime Written) stamp) =>
        stamp.Length < 0 ? "none" : $"{stamp.Length}:{stamp.Written.Ticks}";

    private void Reload()
    {
        var items = new List<T>();
        try
        {
            if (File.Exists(_path))
            {
                var json = File.ReadAllText(_path);
                if (!string.IsNullOrWhiteSpace(json))
                    items = JsonSerializer.Deserialize<List<T>>(json, JsonOptions) ?? new List<T>();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _onError?.Invoke($"{Path.GetFileName(_path)} could not be read ({ex.Message}); starting empty.");
            items = new List<T>();
        }

        var snapshotStamp = Stamp(_path);
        var lines = 0;
        var current = false;
        try
        {
            if (File.Exists(_journal))
            {
                var all = File.ReadAllLines(_journal);
                current = all.Length > 0 && TryParse(all[0])?.Base == SnapshotId(snapshotStamp);
                if (!current)
                {
                    _onError?.Invoke($"{Path.GetFileName(_journal)} belongs to an older {Path.GetFileName(_path)}; ignored.");
                }
                else
                {
                    foreach (var line in all.Skip(1))
                    {
                        lines++;
                        var entry = TryParse(line); // null: a line cut short by a crash
                        if (entry?.Add is { } add && !items.Any(i => i.Id == add.Id))
                            items.Add(add);
                        else if (entry?.Remove is { } id)
                            items.RemoveAll(i => i.Id == id);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _onError?.Invoke($"{Path.GetFileName(_journal)} could not be read ({ex.Message}).");
            current = false;
        }

        _state.Items = items;
        _state.JournalLines = lines;
        _state.JournalCurrent = current;
        _state.SnapshotStamp = snapshotStamp;
        _state.JournalStamp = Stamp(_journal);
    }

    private static Entry? TryParse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<Entry>(line, LineOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Saves changes already made in memory: journal first, then compaction if due.</summary>
    private void Record(IReadOnlyList<Entry> entries)
    {
        var journaled = !_state.Dirty && AppendToJournal(entries);
        var items = _state.Items!;
        if (!journaled || items.Count == 0 || _state.JournalLines > Math.Max(MinJournalBeforeCompact, items.Count))
            WriteSnapshot(items);
    }

    private bool AppendToJournal(IReadOnlyList<Entry> entries)
    {
        try
        {
            EnsureDirectory();
            var text = new StringBuilder();
            foreach (var entry in entries)
                text.Append(JsonSerializer.Serialize(entry, LineOptions)).Append('\n');

            if (_state.JournalCurrent)
            {
                WithRetry(() => File.AppendAllText(_journal, text.ToString(), Encoding.UTF8));
            }
            else
            {
                // A fresh journal is written whole and swapped in, so a crash can't leave one
                // with a torn first line (which would make its changes be ignored).
                var header = JsonSerializer.Serialize(new Entry { Base = SnapshotId(Stamp(_path)) }, LineOptions) + "\n";
                var tmp = _journal + ".tmp";
                File.WriteAllText(tmp, header + text, Encoding.UTF8);
                WithRetry(() => File.Move(tmp, _journal, overwrite: true));
                _state.JournalCurrent = true;
                _state.JournalLines = 0;
            }

            _state.JournalLines += entries.Count;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Memory stays the truth (a half-written line is skipped on replay); the snapshot
            // is rewritten right away to save the change instead.
            _state.JournalCurrent = false;
            _state.Dirty = true;
            _onError?.Invoke($"{Path.GetFileName(_journal)} write failed ({ex.Message}); saving {Path.GetFileName(_path)} instead.");
            return false;
        }
        finally
        {
            _state.JournalStamp = Stamp(_journal);
        }
    }

    private void WriteSnapshot(List<T> items)
    {
        try
        {
            EnsureDirectory();
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(items, JsonOptions));
            WithRetry(() => File.Move(tmp, _path, overwrite: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _state.Dirty = true;
            _state.SnapshotStamp = Stamp(_path);
            _onError?.Invoke($"{Path.GetFileName(_path)} write failed ({ex.Message}); will retry on the next change.");
            return;
        }

        // From here the old journal belongs to an older snapshot and is ignored on load even if
        // it can't be deleted; the next change starts a fresh one either way.
        _state.SnapshotStamp = Stamp(_path);
        _state.JournalCurrent = false;
        _state.JournalLines = 0;
        _state.Dirty = false;
        try
        {
            if (File.Exists(_journal))
                WithRetry(() => File.Delete(_journal));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _onError?.Invoke($"{Path.GetFileName(_journal)} could not be deleted ({ex.Message}); it is ignored from now on.");
        }
        finally
        {
            _state.JournalStamp = Stamp(_journal);
        }
    }

    /// <summary>Tests: forget the in-memory copy, as a restart would.</summary>
    internal static void DropCache(string path) => States.TryRemove(Path.GetFullPath(path), out _);

    private void EnsureDirectory()
    {
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
    }

    // Antivirus / backup tools can hold the file for a moment; retry briefly.
    private static void WithRetry(Action action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (IOException) when (attempt < 10)
            {
                Thread.Sleep(20 * attempt);
            }
        }
    }

    private static (long, DateTime) Stamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc) : (-1, DateTime.MinValue);
        }
        catch
        {
            return (-1, DateTime.MinValue);
        }
    }
}
