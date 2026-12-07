using System.Text.Json;

namespace LabelPrinter.Services;

/// <summary>
/// A small durable list stored as one JSON array file (atomic temp-file swap on every write).
/// Best-effort: unreadable files load as empty and failed writes are ignored, so persistence
/// problems never stop printing. Same behaviour as LodopQueueStore, but generic.
/// </summary>
public sealed class JsonListFile<T>
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    // One lock per file, shared by every instance pointing at it: a reader holding the file
    // open makes File.Move fail with a sharing violation, and a swallowed failed write would
    // leave a finished job on disk to be printed again after the next restart.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> Gates =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly string _path;
    private readonly object _gate;

    public JsonListFile(string path)
    {
        _path = path;
        _gate = Gates.GetOrAdd(Path.GetFullPath(path), _ => new object());
    }

    public IReadOnlyList<T> Load()
    {
        lock (_gate)
            return ReadUnlocked();
    }

    public void Add(T item)
    {
        lock (_gate)
        {
            var list = ReadUnlocked();
            list.Add(item);
            WriteUnlocked(list);
        }
    }

    public void RemoveAll(Predicate<T> match)
    {
        lock (_gate)
        {
            var list = ReadUnlocked();
            if (list.RemoveAll(match) > 0)
                WriteUnlocked(list);
        }
    }

    private List<T> ReadUnlocked()
    {
        try
        {
            if (!File.Exists(_path))
                return new List<T>();
            var json = File.ReadAllText(_path);
            return string.IsNullOrWhiteSpace(json)
                ? new List<T>()
                : JsonSerializer.Deserialize<List<T>>(json, JsonOptions) ?? new List<T>();
        }
        catch
        {
            return new List<T>();
        }
    }

    private void WriteUnlocked(List<T> items)
    {
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(items, JsonOptions));
            // Antivirus / backup tools can hold the file for a moment; retry briefly.
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tmp, _path, overwrite: true);
                    return;
                }
                catch (IOException) when (attempt < 10)
                {
                    Thread.Sleep(20 * attempt);
                }
            }
        }
        catch
        {
            // best-effort
        }
    }
}
