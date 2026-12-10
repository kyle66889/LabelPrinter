using System.Collections.Concurrent;

namespace LabelPrinter.Services;

public sealed record CainiaoQueuedJob(string Id, string CommandJson) : IJsonListItem;

/// <summary>
/// FIFO queue for real (preview=false) print commands from 魔方. The WebSocket handler only
/// enqueues and answers "success" at once — 魔方 closes the socket on the first reply and
/// never looks at the result — and one background worker then picks the printer, downloads,
/// and prints serially. Pending commands are mirrored to disk so a crash/restart resumes them.
/// Every failure is logged and reported (with the raw command, so it can be re-sent from the
/// settings failure list) instead of disappearing silently.
/// </summary>
public sealed class CainiaoPrintQueue : IDisposable
{
    public const int DefaultMaxQueued = 2000;

    private readonly Func<string> _configuredPrinter;
    private readonly Func<bool> _routeA4Separately;
    private readonly Func<string> _a4Printer;
    private readonly Func<IReadOnlyCollection<string>> _installedPrinters;
    private readonly Func<CainiaoPrintTask, CainiaoPreparedPrint> _prepare;
    private readonly Action<CainiaoPreparedPrint, string> _print;
    private readonly Action<string> _log;
    private readonly Action<string, string, string?, string> _reportFailure;
    private readonly Func<int, bool> _beginJob;
    private readonly Action _endJob;
    private readonly int _maxQueued;
    private readonly JsonListFile<CainiaoQueuedJob>? _store;
    private readonly Action<string, string?>? _onFinished;

    private readonly ConcurrentQueue<CainiaoQueuedJob> _queue = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _worker;
    private readonly HashSet<string> _restoredIds = new(StringComparer.Ordinal);
    private int _pending;

    public int PendingCount => Volatile.Read(ref _pending);

    public static string DefaultStorePath =>
        Path.Combine(AppContext.BaseDirectory, "logs", "cainiao-print-queue.json");

    /// <param name="reportFailure">(reason, target URL, detail, raw command JSON).</param>
    /// <param name="onFinished">(raw command JSON, failure reason or null when printed), after every job.</param>
    /// <param name="onRestored">Raw command JSON of each job read back from disk, before the worker starts.</param>
    public CainiaoPrintQueue(
        Func<string> configuredPrinter,
        Func<IReadOnlyCollection<string>> installedPrinters,
        Func<CainiaoPrintTask, CainiaoPreparedPrint> prepare,
        Action<CainiaoPreparedPrint, string> print,
        Action<string> log,
        Action<string, string, string?, string>? reportFailure = null,
        Func<int, bool>? beginJob = null,
        Action? endJob = null,
        int maxQueued = DefaultMaxQueued,
        string? storePath = null,
        Action<string, string?>? onFinished = null,
        Action<string>? onRestored = null,
        Func<bool>? routeA4Separately = null,
        Func<string>? a4Printer = null)
    {
        _onFinished = onFinished;
        _configuredPrinter = configuredPrinter;
        _routeA4Separately = routeA4Separately ?? (() => false);
        _a4Printer = a4Printer ?? (() => "");
        _installedPrinters = installedPrinters;
        _prepare = prepare;
        _print = print;
        _log = log;
        _reportFailure = reportFailure ?? LodopFailureReport.RecordCainiao;
        _beginJob = beginJob ?? (timeoutMs => Printing.PrintModel.TryBeginJob(timeoutMs));
        _endJob = endJob ?? Printing.PrintModel.EndJob;
        _maxQueued = maxQueued;
        _store = storePath is null ? null : new JsonListFile<CainiaoQueuedJob>(storePath, m => _log($"魔方-compat: print queue file: {m}"));

        if (_store is not null)
        {
            foreach (var job in _store.Load())
            {
                _restoredIds.Add(job.Id);
                try { onRestored?.Invoke(job.CommandJson); } catch { /* observer only */ }
                Interlocked.Increment(ref _pending);
                _queue.Enqueue(job);
                _signal.Release();
            }

            if (_pending > 0)
                _log($"魔方-compat: restored {_pending} persisted print job(s) from disk.");
        }

        _worker = Task.Run(WorkerLoopAsync);
    }

    /// <summary>Returns false when the queue is full. <paramref name="depth"/> is the pending count afterwards.</summary>
    public bool TryEnqueue(string commandJson, out int depth)
    {
        var next = Interlocked.Increment(ref _pending);
        if (next > _maxQueued)
        {
            depth = Interlocked.Decrement(ref _pending);
            return false;
        }

        var job = new CainiaoQueuedJob(Guid.NewGuid().ToString("N"), commandJson);
        _store?.Add(job);
        _queue.Enqueue(job);
        _signal.Release();
        depth = next;
        return true;
    }

    /// <summary>
    /// The printer 魔方 picked in its dropdown when this PC has it; otherwise the configured
    /// fallback; null when neither is set.
    /// </summary>
    public static string? ChoosePrinter(string? requested, string? configured, IReadOnlyCollection<string> installed)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            var match = installed.FirstOrDefault(p => string.Equals(p, requested.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                return match;
        }

        return string.IsNullOrWhiteSpace(configured) ? null : configured;
    }

    /// <summary>
    /// Chooses the target printer for a single page. When <paramref name="routeA4Separately"/> is
    /// enabled and <paramref name="isA4"/> is true, the page always goes to
    /// <paramref name="configuredA4"/> (which must be installed), whatever printer 魔方 named:
    /// 魔方's printer field can't tell a thermal printer from an A4 one (it may name the label
    /// printer, a copy of it, or nothing), so trusting it could put an A4 sheet on label stock.
    /// Returns null when the A4 printer is missing, so A4 sheets never fall back to thermal.
    /// </summary>
    public static string? ChoosePrinterForPage(
        string? requested,
        bool isA4,
        string? configuredThermal,
        bool routeA4Separately,
        string? configuredA4,
        IReadOnlyCollection<string> installed)
    {
        if (!routeA4Separately || !isA4)
            return ChoosePrinter(requested, configuredThermal, installed);

        if (string.IsNullOrWhiteSpace(configuredA4))
            return null;

        return installed.FirstOrDefault(p => string.Equals(p, configuredA4.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private async Task WorkerLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await _signal.WaitAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (!_queue.TryDequeue(out var job))
                continue;

            if (_store is not null && !ClaimPersisted(job))
            {
                Interlocked.Decrement(ref _pending);
                continue;
            }

            try
            {
                string? failure;
                try
                {
                    failure = ProcessJob(job);
                }
                catch (Exception ex)
                {
                    failure = CainiaoFailure.PrintFailed;
                    try { Fail(failure, "", ex.Message, job.CommandJson); } catch { _log($"魔方 FAIL [{failure}] {ex.Message}"); }
                }

                try { _onFinished?.Invoke(job.CommandJson, failure); } catch { /* observer must not stop the queue */ }
            }
            catch (Exception ex)
            {
                // Never let one job end the worker: the queue would stop printing until restart.
                _log($"魔方-compat: unexpected error finishing job {job.Id}: {ex.Message}");
            }
            finally
            {
                // Remove from disk before releasing the claim: see QueueJobClaims.
                _store?.RemoveAll(j => j.Id == job.Id);
                if (_store is not null)
                    QueueJobClaims.Release(job.Id);
                Interlocked.Decrement(ref _pending);
            }
        }
    }

    /// <summary>
    /// False when an earlier queue instance (still finishing after Save and Apply) owns this
    /// job or has already finished it; printing it here would put the same label out twice.
    /// Only a job read back from disk, or one picked up after this queue was told to stop
    /// (a newer instance may exist), can have been finished elsewhere, so only those re-read
    /// the file; a fresh job of a running queue skips that read.
    /// </summary>
    private bool ClaimPersisted(CainiaoQueuedJob job)
    {
        if (!QueueJobClaims.TryClaim(job.Id))
        {
            _log($"魔方-compat: job {job.Id} is still being printed by the previous service instance; not printing it again.");
            return false;
        }

        // Checked after the claim: Restart cancels this queue before the next one is built.
        if (!_restoredIds.Contains(job.Id) && !_cts.IsCancellationRequested)
            return true;

        if (_store!.Contains(job.Id))
            return true;

        QueueJobClaims.Release(job.Id);
        return false;
    }

    private string Fail(string reason, string target, string? detail, string payload)
    {
        _log($"魔方 FAIL [{reason}] '{target}'" + (detail is null ? "" : $" — {detail}"));
        _reportFailure(reason, target, detail, payload);
        return reason;
    }

    /// <summary>
    /// Some batches of a split task printed, then one failed. Reports only the documents that
    /// still need printing, so a retry from the failure list never repeats the finished part.
    /// </summary>
    private string FailPartial(
        CainiaoQueuedJob job,
        CainiaoPrintTask task,
        IReadOnlyList<CainiaoPreparedPage> allPages,
        List<(string Printer, List<CainiaoPreparedPage> Pages)> printed,
        string failedPrinter,
        string error)
    {
        var done = new HashSet<CainiaoPreparedPage>(printed.SelectMany(b => b.Pages), ReferenceEqualityComparer.Instance);
        var remaining = allPages.Where(p => !done.Contains(p)).Select(p => p.DocumentIndex).ToHashSet();
        // A document whose pages went to both printers can only be retried whole.
        var mixed = remaining.Where(d => allPages.Any(p => p.DocumentIndex == d && done.Contains(p))).OrderBy(d => d).ToList();

        var detail =
            $"already printed: {string.Join("; ", printed.Select(b => $"{b.Pages.Count} page(s) on '{b.Printer}'"))}; " +
            $"failed on '{failedPrinter}': {error}. Retry prints only document(s) {string.Join(", ", remaining.OrderBy(d => d).Select(d => $"#{d + 1}"))} " +
            $"of {task.Documents.Count}" +
            (mixed.Count == 0
                ? "."
                : $"; document(s) {string.Join(", ", mixed.Select(d => $"#{d + 1}"))} had pages on both printers and will be printed again in full.");

        var target = task.Documents[remaining.Min()].Contents[0].TemplateUrl;
        Fail(CainiaoFailure.PartialPrint, target, detail, KeepDocuments(job.CommandJson, remaining));

        // The retry is the original task again (every document still has an unprinted page):
        // report it to the listener as a plain failure so the duplicate guard forgets the task.
        // Otherwise a retry within 30 s would be skipped as a duplicate — answered "success",
        // so the failure list would drop the record and the missing page would never print.
        return remaining.Count == task.Documents.Count ? CainiaoFailure.PrintFailed : CainiaoFailure.PartialPrint;
    }

    private static bool IsInstalled(string printer, IReadOnlyCollection<string> installed) =>
        installed.Any(p => string.Equals(p, printer, StringComparison.OrdinalIgnoreCase));

    /// <summary>The command with only the task documents whose 0-based index is in <paramref name="keep"/>.</summary>
    internal static string KeepDocuments(string commandJson, ISet<int> keep)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(commandJson);
        if (node?["task"]?["documents"] is System.Text.Json.Nodes.JsonArray docs)
        {
            for (var i = docs.Count - 1; i >= 0; i--)
            {
                if (!keep.Contains(i))
                    docs.RemoveAt(i);
            }
        }

        return node?.ToJsonString() ?? commandJson;
    }

    /// <returns>
    /// null when printed, otherwise the failure reason (already logged and reported). A partly
    /// printed task whose retry must repeat the whole command returns <see cref="CainiaoFailure.PrintFailed"/>.
    /// </returns>
    private string? ProcessJob(CainiaoQueuedJob job)
    {
        CainiaoPrintTask task;
        try
        {
            task = CainiaoProtocol.ReadPrintTask(CainiaoProtocol.Parse(job.CommandJson).Root);
        }
        catch (Exception ex)
        {
            return Fail(CainiaoFailure.BadCommand, "", ex.Message, job.CommandJson);
        }

        var target = task.Documents[0].Contents[0].TemplateUrl;
        var routeA4 = _routeA4Separately();
        var configuredThermal = _configuredPrinter();
        var configuredA4 = _a4Printer();
        var installed = _installedPrinters();

        // Fast-fail before network downloads when A4 routing is off and no printer is configured at all.
        string? defaultPrinter = null;
        if (!routeA4)
        {
            defaultPrinter = ChoosePrinter(task.Printer, configuredThermal, installed);
            if (defaultPrinter is null)
                return Fail(CainiaoFailure.NoPrinter, target, $"requested='{task.Printer}'", job.CommandJson);
            if (!IsInstalled(defaultPrinter, installed))
                return Fail(CainiaoFailure.NoPrinter, target, $"printer '{defaultPrinter}' is not installed (unplugged or removed); requested='{task.Printer}'", job.CommandJson);

            if (task.Printer is not null && !string.Equals(task.Printer, defaultPrinter, StringComparison.OrdinalIgnoreCase))
                _log($"魔方: printer '{task.Printer}' is not installed here, using '{defaultPrinter}'.");
        }

        // Download before taking the printer slot so a slow server never blocks other jobs.
        CainiaoPreparedPrint prepared;
        try
        {
            prepared = _prepare(task);
        }
        catch (CainiaoJobException ex)
        {
            return Fail(ex.Reason, ex.Target ?? target, ex.Message, job.CommandJson);
        }
        catch (Exception ex)
        {
            return Fail(CainiaoFailure.ImageFetchFailed, target, ex.Message, job.CommandJson);
        }

        using (prepared)
        {
            // Group contiguous pages that share a target printer (keeps single-printer jobs in one spooler job
            // while allowing mixed A4 + thermal tasks to route each page to the right physical printer).
            var batches = new List<(string Printer, List<CainiaoPreparedPage> Pages)>();
            if (!routeA4 || prepared.Pages.Count == 0)
            {
                var printer = defaultPrinter ?? ChoosePrinter(task.Printer, configuredThermal, installed);
                if (printer is null || !IsInstalled(printer, installed))
                    return Fail(CainiaoFailure.NoPrinter, target, $"requested='{task.Printer}', printer '{printer}' not installed", job.CommandJson);
                batches.Add((printer, new List<CainiaoPreparedPage>(prepared.Pages)));
            }
            else
            {
                foreach (var page in prepared.Pages)
                {
                    var printer = ChoosePrinterForPage(task.Printer, page.Layout.IsA4, configuredThermal, routeA4Separately: true, configuredA4, installed);
                    // Every target is checked before anything prints, so an unplugged thermal printer
                    // can't let the A4 sheet out first and then turn the task into a partial print.
                    if (printer is null || !IsInstalled(printer, installed))
                    {
                        var kind = page.Layout.IsA4 ? $"A4 printer '{configuredA4}'" : $"printer '{printer ?? configuredThermal}'";
                        return Fail(CainiaoFailure.NoPrinter, target, $"requested='{task.Printer}', missing {kind}", job.CommandJson);
                    }

                    if (batches.Count > 0 && string.Equals(batches[^1].Printer, printer, StringComparison.OrdinalIgnoreCase))
                        batches[^1].Pages.Add(page);
                    else
                        batches.Add((printer, new List<CainiaoPreparedPage> { page }));
                }
            }

            if (!_beginJob(60_000))
            {
                return Fail(CainiaoFailure.BusyTimeout, target, "printer slot busy 60s", job.CommandJson);
            }

            try
            {
                if (batches.Count == 1)
                {
                    _print(prepared, batches[0].Printer);
                    _log($"魔方 OK: printed {Math.Max(prepared.Pages.Count, task.Documents.Count)} page(s) of task '{task.TaskId}' to {batches[0].Printer}.");
                }
                else
                {
                    var printed = new List<(string Printer, List<CainiaoPreparedPage> Pages)>();
                    foreach (var (printer, batchPages) in batches)
                    {
                        try
                        {
                            // Outer 'using (prepared)' owns and disposes the bitmaps in batchPages.
                            _print(new CainiaoPreparedPrint(batchPages), printer);
                        }
                        catch (Exception ex) when (printed.Count > 0)
                        {
                            return FailPartial(job, task, prepared.Pages, printed, printer, ex.Message);
                        }

                        printed.Add((printer, batchPages));
                        _log($"魔方 OK: printed {batchPages.Count} page(s) of task '{task.TaskId}' to {printer}.");
                    }
                }
                return null;
            }
            catch (Exception ex)
            {
                return Fail(CainiaoFailure.PrintFailed, target, ex.Message, job.CommandJson);
            }
            finally
            {
                _endJob();
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _worker.Wait(TimeSpan.FromSeconds(3)); } catch { /* ignore */ }

        var left = Volatile.Read(ref _pending);
        if (left > 0)
            _log($"魔方-compat: stopped with {left} job(s) still persisted on disk.");

        // A worker still downloading/printing finishes its current job on its own (its claim
        // keeps the next instance off it); only dispose what it no longer uses.
        if (_worker.IsCompleted)
        {
            _cts.Dispose();
            _signal.Dispose();
        }
    }
}
