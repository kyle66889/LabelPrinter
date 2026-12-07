using LabelPrinter.Services;
using Xunit;

namespace LabelPrinter.Tests;

public class CainiaoPrintQueueTests
{
    private const string PrintTo = """
        {"cmd":"print","requestID":"r","task":{"taskID":"t","preview":false,"printer":"__PRINTER__",
          "documents":[{"contents":[{"templateURL":"http://x/t","data":{}}]}]}}
        """;

    private static string Command(string? printer) =>
        printer is null ? PrintTo.Replace("\"__PRINTER__\"", "null") : PrintTo.Replace("__PRINTER__", printer);

    private sealed class Harness : IDisposable
    {
        public readonly List<string> Printed = new();
        public readonly List<(string Reason, string Target, string? Detail, string Payload)> Failures = new();
        public readonly List<string> Logs = new();
        public Func<CainiaoPrintTask, CainiaoPreparedPrint> Prepare = _ => new CainiaoPreparedPrint(Array.Empty<CainiaoPreparedPage>());
        public Action<string> OnPrint = _ => { };
        public bool SlotFree = true;
        public string Configured = "Configured Printer";
        public string[] Installed = { "BIXOLON XD3", "Configured Printer" };
        public CainiaoPrintQueue Queue = null!;

        public Harness Start(string? storePath = null)
        {
            Queue = new CainiaoPrintQueue(
                configuredPrinter: () => Configured,
                installedPrinters: () => Installed,
                prepare: t => Prepare(t),
                print: (_, printer) => { OnPrint(printer); lock (Printed) Printed.Add(printer); },
                log: m => { lock (Logs) Logs.Add(m); },
                reportFailure: (reason, target, detail, payload) => { lock (Failures) Failures.Add((reason, target, detail, payload)); },
                beginJob: _ => SlotFree,
                endJob: () => { },
                storePath: storePath);
            return this;
        }

        public bool WaitFor(Func<bool> condition) => SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(5));

        public void Dispose() => Queue.Dispose();
    }

    [Fact]
    public void Prints_to_the_printer_named_in_the_command_when_it_is_installed()
    {
        using var h = new Harness().Start();

        Assert.True(h.Queue.TryEnqueue(Command("BIXOLON XD3"), out _));

        Assert.True(h.WaitFor(() => { lock (h.Printed) return h.Printed.Count == 1; }));
        Assert.Equal("BIXOLON XD3", h.Printed[0]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Printer On Another PC")]
    public void Falls_back_to_the_configured_printer(string? requested)
    {
        using var h = new Harness().Start();

        h.Queue.TryEnqueue(Command(requested), out _);

        Assert.True(h.WaitFor(() => { lock (h.Printed) return h.Printed.Count == 1; }));
        Assert.Equal("Configured Printer", h.Printed[0]);
    }

    [Fact]
    public void ChoosePrinter_matches_installed_names_case_insensitively()
    {
        Assert.Equal("BIXOLON XD3", CainiaoPrintQueue.ChoosePrinter("bixolon xd3", "Cfg", new[] { "BIXOLON XD3" }));
        Assert.Equal("Cfg", CainiaoPrintQueue.ChoosePrinter("", "Cfg", new[] { "BIXOLON XD3" }));
        Assert.Null(CainiaoPrintQueue.ChoosePrinter(null, " ", new[] { "BIXOLON XD3" }));
    }

    [Fact]
    public void No_printer_at_all_is_reported_and_nothing_prints()
    {
        using var h = new Harness { Configured = "" }.Start();

        h.Queue.TryEnqueue(Command(null), out _);

        Assert.True(h.WaitFor(() => { lock (h.Failures) return h.Failures.Count == 1; }));
        Assert.Equal(CainiaoFailure.NoPrinter, h.Failures[0].Reason);
        Assert.Empty(h.Printed);
    }

    [Fact]
    public void Prepare_failures_are_reported_with_their_target_and_the_raw_command_for_retry()
    {
        using var h = new Harness
        {
            Prepare = _ => throw new CainiaoJobException(CainiaoFailure.ImageFetchFailed, "timeout", "http://x/label.png")
        }.Start();
        var command = Command("BIXOLON XD3");

        h.Queue.TryEnqueue(command, out _);

        Assert.True(h.WaitFor(() => { lock (h.Failures) return h.Failures.Count == 1; }));
        var f = h.Failures[0];
        Assert.Equal(CainiaoFailure.ImageFetchFailed, f.Reason);
        Assert.Equal("http://x/label.png", f.Target);
        Assert.Equal(command, f.Payload);
        Assert.Empty(h.Printed);
    }

    [Fact]
    public void Printer_errors_are_reported_as_print_failed()
    {
        using var h = new Harness { OnPrint = _ => throw new InvalidOperationException("paper out") }.Start();

        h.Queue.TryEnqueue(Command("BIXOLON XD3"), out _);

        Assert.True(h.WaitFor(() => { lock (h.Failures) return h.Failures.Count == 1; }));
        Assert.Equal(CainiaoFailure.PrintFailed, h.Failures[0].Reason);
        Assert.Contains("paper out", h.Failures[0].Detail);
    }

    [Fact]
    public void A_busy_printer_slot_is_reported_as_busy_timeout()
    {
        using var h = new Harness { SlotFree = false }.Start();

        h.Queue.TryEnqueue(Command("BIXOLON XD3"), out _);

        Assert.True(h.WaitFor(() => { lock (h.Failures) return h.Failures.Count == 1; }));
        Assert.Equal(CainiaoFailure.BusyTimeout, h.Failures[0].Reason);
    }

    [Fact]
    public void A_corrupt_persisted_command_is_reported_as_bad_command()
    {
        using var h = new Harness().Start();

        h.Queue.TryEnqueue("""{"cmd":"print"}""", out _);

        Assert.True(h.WaitFor(() => { lock (h.Failures) return h.Failures.Count == 1; }));
        Assert.Equal(CainiaoFailure.BadCommand, h.Failures[0].Reason);
    }

    [Fact]
    public void Rejects_new_jobs_when_full()
    {
        var gate = new ManualResetEventSlim(false);
        using var h = new Harness { OnPrint = _ => gate.Wait(TimeSpan.FromSeconds(5)) };
        h.Queue = new CainiaoPrintQueue(
            () => "Configured Printer", () => h.Installed, _ => new CainiaoPreparedPrint(Array.Empty<CainiaoPreparedPage>()),
            (_, _) => gate.Wait(TimeSpan.FromSeconds(5)), _ => { }, (_, _, _, _) => { }, _ => true, () => { },
            maxQueued: 1);

        Assert.True(h.Queue.TryEnqueue(Command(null), out _));
        Assert.False(h.Queue.TryEnqueue(Command(null), out var depth));
        Assert.Equal(1, depth);
        gate.Set();
    }

    [Fact]
    public void Restarting_mid_print_does_not_print_the_in_flight_job_twice()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lp-cainiao-q-" + Guid.NewGuid().ToString("N"));
        var storePath = Path.Combine(dir, "queue.json");
        var printing = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var printed = 0;
        try
        {
            var first = new Harness();
            first.OnPrint = _ => { printing.Set(); release.Wait(TimeSpan.FromSeconds(20)); Interlocked.Increment(ref printed); };
            first.Start(storePath);
            Assert.True(first.Queue.TryEnqueue(Command("BIXOLON XD3"), out _));
            Assert.True(printing.Wait(TimeSpan.FromSeconds(5)));

            // Save && Apply: the old queue gives up waiting after 3 s while its print is still running.
            first.Dispose();
            using var second = new Harness();
            second.OnPrint = _ => Interlocked.Increment(ref printed);
            second.Start(storePath);
            Thread.Sleep(500);
            Assert.Equal(0, Volatile.Read(ref printed));

            release.Set();
            Assert.True(SpinWait.SpinUntil(() => new JsonListFile<CainiaoQueuedJob>(storePath).Load().Count == 0, TimeSpan.FromSeconds(5)));
            Thread.Sleep(300);
            Assert.Equal(1, Volatile.Read(ref printed));
            Assert.Contains(second.Logs, l => l.Contains("not printing it again"));
        }
        finally
        {
            release.Set();
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void Persisted_jobs_resume_after_restart_and_leave_the_store()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lp-cainiao-q-" + Guid.NewGuid().ToString("N"));
        var storePath = Path.Combine(dir, "queue.json");
        try
        {
            new JsonListFile<CainiaoQueuedJob>(storePath).Add(new CainiaoQueuedJob(Guid.NewGuid().ToString("N"), Command("BIXOLON XD3")));

            using var h = new Harness().Start(storePath);

            // Wait for the store to drain (not just the print) — the job is removed after printing.
            var drained = h.WaitFor(() => new JsonListFile<CainiaoQueuedJob>(storePath).Load().Count == 0);
            Assert.True(drained, $"printed=[{string.Join(",", h.Printed)}] failures=[{string.Join(";", h.Failures.Select(f => f.Reason + ":" + f.Detail))}] logs=[{string.Join(";", h.Logs)}] store={File.ReadAllText(storePath)}");
            Assert.Equal(new[] { "BIXOLON XD3" }, h.Printed);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void The_worker_keeps_going_when_reporting_a_failure_throws()
    {
        var finished = 0;
        var logs = new List<string>();
        using var queue = new CainiaoPrintQueue(
            configuredPrinter: () => "P",
            installedPrinters: () => new[] { "P" },
            prepare: _ => throw new InvalidOperationException("download broke"),
            print: (_, _) => { },
            log: l => { lock (logs) logs.Add(l); },
            reportFailure: (_, _, _, _) => throw new IOException("disk full"),
            onFinished: (_, _) => Interlocked.Increment(ref finished));
        var command = CainiaoProtocolTests.RealPrintCommand.Replace("\"preview\":true", "\"preview\":false");

        Assert.True(queue.TryEnqueue(command, out _));
        Assert.True(queue.TryEnqueue(command, out _));

        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref finished) == 2 && queue.PendingCount == 0, TimeSpan.FromSeconds(5)),
            string.Join(Environment.NewLine, logs));
    }

    [Fact]
    public void Jobs_read_back_from_disk_are_reported_before_they_print()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cainiao-restore-{Guid.NewGuid():N}.json");
        try
        {
            var command = CainiaoProtocolTests.RealPrintCommand.Replace("\"preview\":true", "\"preview\":false");
            new JsonListFile<CainiaoQueuedJob>(path).Add(new CainiaoQueuedJob(Guid.NewGuid().ToString("N"), command));
            var restored = new List<string>();

            using var queue = new CainiaoPrintQueue(
                configuredPrinter: () => "P",
                installedPrinters: () => new[] { "P" },
                prepare: _ => throw new InvalidOperationException("not needed"),
                print: (_, _) => { },
                log: _ => { },
                reportFailure: (_, _, _, _) => { },
                storePath: path,
                onRestored: restored.Add);

            Assert.Equal(new[] { command }, restored);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
