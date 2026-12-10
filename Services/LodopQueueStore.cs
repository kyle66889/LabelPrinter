namespace LabelPrinter.Services;

public sealed record LodopQueuedJob(string Id, string PdfUrl, int Port) : IJsonListItem;

/// <summary>
/// Durable FIFO list of Lodop print jobs under logs/lodop-print-queue.json so a
/// restart/crash can resume work that already returned 200 Queued to the browser.
/// Backed by <see cref="JsonListFile{T}"/> (same JSON array format as before): one lock per
/// file shared by every instance, and a retried File.Move, so a concurrent reader can no
/// longer make a "remove" silently fail and leave a printed job on disk to print again.
/// </summary>
public sealed class LodopQueueStore
{
    private readonly JsonListFile<LodopQueuedJob> _file;

    public LodopQueueStore(string path) => _file = new JsonListFile<LodopQueuedJob>(path);

    public static string DefaultPath =>
        Path.Combine(AppContext.BaseDirectory, "logs", "lodop-print-queue.json");

    public IReadOnlyList<LodopQueuedJob> Load() => _file.Load();

    public void Add(LodopQueuedJob job) => _file.Add(job);

    public void Remove(string id) => _file.RemoveAll(j => j.Id == id);
}
