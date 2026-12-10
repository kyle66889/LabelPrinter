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

    [Theory]
    [InlineData(297, 210, true)]  // landscape A4 (distributeOrder, feiYangChuKu)
    [InlineData(210, 297, true)]  // portrait A4 (IMG_A4_27)
    [InlineData(210, 277, true)]  // A4 UPC sheet (10_upcBarcode)
    [InlineData(100, 150, false)] // 4x6 thermal (CUSTOME_IMG, chuKu)
    [InlineData(102, 152, false)] // 4x6 thermal (18_distributeOrderBoxNumber, slmQingDian)
    [InlineData(100, 152, false)] // 4x6 thermal (expressLabel)
    public void CainiaoPage_IsA4_distinguishes_full_sheet_templates_from_thermal_labels(double w, double h, bool expected)
    {
        var page = new CainiaoPage(w, h, Array.Empty<CainiaoImageBox>());
        Assert.Equal(expected, page.IsA4);
    }

    [Fact]
    public void ChoosePrinterForPage_routes_A4_when_enabled_and_never_falls_back_to_thermal()
    {
        var installed = new[] { "BIXOLON XD3", "HP LaserJet", "Canon A4" };

        // Routing OFF -> always falls back to thermal configured printer
        Assert.Equal("BIXOLON XD3",
            CainiaoPrintQueue.ChoosePrinterForPage(null, isA4: true, "BIXOLON XD3", routeA4Separately: false, "HP LaserJet", installed));

        // Routing ON + thermal page -> thermal printer
        Assert.Equal("BIXOLON XD3",
            CainiaoPrintQueue.ChoosePrinterForPage(null, isA4: false, "BIXOLON XD3", routeA4Separately: true, "HP LaserJet", installed));

        // Routing ON + A4 page + null requested -> A4 printer
        Assert.Equal("HP LaserJet",
            CainiaoPrintQueue.ChoosePrinterForPage(null, isA4: true, "BIXOLON XD3", routeA4Separately: true, "HP LaserJet", installed));

        // Routing ON + A4 page + requested equals thermal printer -> still routes to A4 printer
        Assert.Equal("HP LaserJet",
            CainiaoPrintQueue.ChoosePrinterForPage("BIXOLON XD3", isA4: true, "BIXOLON XD3", routeA4Separately: true, "HP LaserJet", installed));

        // Routing ON + A4 page + any other requested printer -> still the configured A4 printer
        Assert.Equal("HP LaserJet",
            CainiaoPrintQueue.ChoosePrinterForPage("Canon A4", isA4: true, "BIXOLON XD3", routeA4Separately: true, "HP LaserJet", installed));

        // Routing ON + no thermal printer configured, 魔方 names its label printer -> A4 printer, never thermal
        Assert.Equal("HP LaserJet",
            CainiaoPrintQueue.ChoosePrinterForPage("BIXOLON XD3", isA4: true, "", routeA4Separately: true, "HP LaserJet", installed));
        Assert.Equal("HP LaserJet",
            CainiaoPrintQueue.ChoosePrinterForPage("bixolon xd3 (copy 1)", isA4: true, "BIXOLON XD3", routeA4Separately: true, "HP LaserJet",
                new[] { "BIXOLON XD3", "bixolon xd3 (copy 1)", "HP LaserJet" }));

        // Routing ON + A4 page + missing/uninstalled A4 printer -> null (do NOT misprint on thermal)
        Assert.Null(
            CainiaoPrintQueue.ChoosePrinterForPage(null, isA4: true, "BIXOLON XD3", routeA4Separately: true, "Unplugged A4", installed));
        Assert.Null(
            CainiaoPrintQueue.ChoosePrinterForPage(null, isA4: true, "BIXOLON XD3", routeA4Separately: true, "", installed));
    }

    [Fact]
    public void Queue_splits_mixed_A4_and_thermal_pages_across_both_printers_when_routing_enabled()
    {
        var printed = new List<(string Printer, int Pages)>();
        var a4Page = new CainiaoPreparedPage(new CainiaoPage(297, 210, Array.Empty<CainiaoImageBox>()), Array.Empty<System.Drawing.Bitmap>());
        var thermalPage = new CainiaoPreparedPage(new CainiaoPage(100, 150, Array.Empty<CainiaoImageBox>()), Array.Empty<System.Drawing.Bitmap>());

        using var queue = new CainiaoPrintQueue(
            configuredPrinter: () => "BIXOLON XD3",
            installedPrinters: () => new[] { "BIXOLON XD3", "HP LaserJet" },
            prepare: _ => new CainiaoPreparedPrint(new[] { a4Page, thermalPage }),
            print: (prep, printer) => { lock (printed) printed.Add((printer, prep.Pages.Count)); },
            log: _ => { },
            reportFailure: (_, _, _, _) => { },
            beginJob: _ => true,
            endJob: () => { },
            routeA4Separately: () => true,
            a4Printer: () => "HP LaserJet");

        Assert.True(queue.TryEnqueue(Command(null), out _));

        Assert.True(SpinWait.SpinUntil(() => { lock (printed) return printed.Count == 2; }, TimeSpan.FromSeconds(5)));
        Assert.Equal(("HP LaserJet", 1), printed[0]);
        Assert.Equal(("BIXOLON XD3", 1), printed[1]);
    }

    [Fact]
    public void A_partly_printed_split_task_reports_only_the_unprinted_documents_for_retry()
    {
        const string twoDocs = """
            {"cmd":"print","requestID":"r","task":{"taskID":"t2","preview":false,"printer":null,
              "documents":[{"documentID":"label","contents":[{"templateURL":"http://x/label","data":{"n":1}}]},
                           {"documentID":"slip","contents":[{"templateURL":"http://x/slip","data":{"n":2}}]}]}}
            """;
        var thermalPage = new CainiaoPreparedPage(new CainiaoPage(100, 150, Array.Empty<CainiaoImageBox>()), Array.Empty<System.Drawing.Bitmap>(), 0);
        var a4Page = new CainiaoPreparedPage(new CainiaoPage(297, 210, Array.Empty<CainiaoImageBox>()), Array.Empty<System.Drawing.Bitmap>(), 1);
        var printed = new List<string>();
        var failures = new List<(string Reason, string Target, string? Detail, string Payload)>();
        var finished = new List<string?>();

        using var queue = new CainiaoPrintQueue(
            configuredPrinter: () => "BIXOLON XD3",
            installedPrinters: () => new[] { "BIXOLON XD3", "HP LaserJet" },
            prepare: _ => new CainiaoPreparedPrint(new[] { thermalPage, a4Page }),
            print: (_, printer) =>
            {
                if (printer == "HP LaserJet")
                    throw new IOException("HP offline");
                lock (printed) printed.Add(printer);
            },
            log: _ => { },
            reportFailure: (reason, target, detail, payload) => { lock (failures) failures.Add((reason, target, detail, payload)); },
            beginJob: _ => true,
            endJob: () => { },
            onFinished: (_, failure) => { lock (finished) finished.Add(failure); },
            routeA4Separately: () => true,
            a4Printer: () => "HP LaserJet");

        Assert.True(queue.TryEnqueue(twoDocs, out _));

        Assert.True(SpinWait.SpinUntil(() => { lock (finished) return finished.Count == 1; }, TimeSpan.FromSeconds(5)));
        Assert.Equal(new[] { "BIXOLON XD3" }, printed);
        var failure = Assert.Single(failures);
        Assert.Equal(CainiaoFailure.PartialPrint, failure.Reason);
        Assert.Equal(CainiaoFailure.PartialPrint, finished[0]);
        Assert.Equal("http://x/slip", failure.Target);
        Assert.Contains("BIXOLON XD3", failure.Detail);

        // The retry command keeps only the A4 slip, so it never prints the label a second time.
        var retry = CainiaoProtocol.ReadPrintTask(CainiaoProtocol.Parse(failure.Payload).Root);
        Assert.Equal("slip", Assert.Single(retry.Documents).DocumentId);
    }

    [Fact]
    public void A_partly_printed_single_document_is_reported_as_partial_but_finishes_as_a_plain_failure()
    {
        // One document whose label and A4 slip go to different printers: the retry can only be
        // the whole command, so the listener must forget it (else a retry is skipped as a duplicate).
        var thermalPage = new CainiaoPreparedPage(new CainiaoPage(100, 150, Array.Empty<CainiaoImageBox>()), Array.Empty<System.Drawing.Bitmap>(), 0);
        var a4Page = new CainiaoPreparedPage(new CainiaoPage(297, 210, Array.Empty<CainiaoImageBox>()), Array.Empty<System.Drawing.Bitmap>(), 0);
        var failures = new List<(string Reason, string Payload)>();
        var finished = new List<string?>();

        using var queue = new CainiaoPrintQueue(
            configuredPrinter: () => "BIXOLON XD3",
            installedPrinters: () => new[] { "BIXOLON XD3", "HP LaserJet" },
            prepare: _ => new CainiaoPreparedPrint(new[] { thermalPage, a4Page }),
            print: (_, printer) => { if (printer == "HP LaserJet") throw new IOException("HP offline"); },
            log: _ => { },
            reportFailure: (reason, _, _, payload) => { lock (failures) failures.Add((reason, payload)); },
            beginJob: _ => true,
            endJob: () => { },
            onFinished: (_, failure) => { lock (finished) finished.Add(failure); },
            routeA4Separately: () => true,
            a4Printer: () => "HP LaserJet");

        Assert.True(queue.TryEnqueue(Command(null), out _));

        Assert.True(SpinWait.SpinUntil(() => { lock (finished) return finished.Count == 1; }, TimeSpan.FromSeconds(5)));
        Assert.Equal(CainiaoFailure.PartialPrint, Assert.Single(failures).Reason);
        Assert.Equal(CainiaoFailure.PrintFailed, finished[0]);
    }

    [Fact]
    public void An_unplugged_thermal_printer_stops_a_split_task_before_the_A4_sheet_prints()
    {
        var a4Page = new CainiaoPreparedPage(new CainiaoPage(297, 210, Array.Empty<CainiaoImageBox>()), Array.Empty<System.Drawing.Bitmap>(), 0);
        var thermalPage = new CainiaoPreparedPage(new CainiaoPage(100, 150, Array.Empty<CainiaoImageBox>()), Array.Empty<System.Drawing.Bitmap>(), 1);
        var printed = new List<string>();
        var failures = new List<string>();

        using var queue = new CainiaoPrintQueue(
            configuredPrinter: () => "BIXOLON XD3",
            installedPrinters: () => new[] { "HP LaserJet" },
            prepare: _ => new CainiaoPreparedPrint(new[] { a4Page, thermalPage }),
            print: (_, printer) => { lock (printed) printed.Add(printer); },
            log: _ => { },
            reportFailure: (reason, _, _, _) => { lock (failures) failures.Add(reason); },
            beginJob: _ => true,
            endJob: () => { },
            routeA4Separately: () => true,
            a4Printer: () => "HP LaserJet");

        Assert.True(queue.TryEnqueue(Command(null), out _));

        Assert.True(SpinWait.SpinUntil(() => { lock (failures) return failures.Count == 1; }, TimeSpan.FromSeconds(5)));
        Assert.Equal(CainiaoFailure.NoPrinter, failures[0]);
        Assert.Empty(printed);
    }

    [Fact]
    public void An_unplugged_configured_printer_fails_as_NoPrinter_before_downloading()
    {
        var prepared = 0;
        using var h = new Harness { Configured = "Unplugged Printer", Installed = new[] { "BIXOLON XD3" } };
        h.Prepare = _ => { Interlocked.Increment(ref prepared); return new CainiaoPreparedPrint(Array.Empty<CainiaoPreparedPage>()); };
        h.Start();

        h.Queue.TryEnqueue(Command(null), out _);

        Assert.True(h.WaitFor(() => { lock (h.Failures) return h.Failures.Count == 1; }));
        Assert.Equal(CainiaoFailure.NoPrinter, h.Failures[0].Reason);
        Assert.Contains("not installed", h.Failures[0].Detail);
        Assert.Equal(0, prepared);
        Assert.Empty(h.Printed);
    }

    [Fact]
    public void A_split_task_whose_first_batch_fails_reports_the_whole_command()
    {
        var thermalPage = new CainiaoPreparedPage(new CainiaoPage(100, 150, Array.Empty<CainiaoImageBox>()), Array.Empty<System.Drawing.Bitmap>(), 0);
        var a4Page = new CainiaoPreparedPage(new CainiaoPage(297, 210, Array.Empty<CainiaoImageBox>()), Array.Empty<System.Drawing.Bitmap>(), 0);
        var failures = new List<(string Reason, string Payload)>();

        using var queue = new CainiaoPrintQueue(
            configuredPrinter: () => "BIXOLON XD3",
            installedPrinters: () => new[] { "BIXOLON XD3", "HP LaserJet" },
            prepare: _ => new CainiaoPreparedPrint(new[] { thermalPage, a4Page }),
            print: (_, _) => throw new IOException("paper jam"),
            log: _ => { },
            reportFailure: (reason, _, _, payload) => { lock (failures) failures.Add((reason, payload)); },
            beginJob: _ => true,
            endJob: () => { },
            routeA4Separately: () => true,
            a4Printer: () => "HP LaserJet");

        var command = Command(null);
        Assert.True(queue.TryEnqueue(command, out _));

        Assert.True(SpinWait.SpinUntil(() => { lock (failures) return failures.Count == 1; }, TimeSpan.FromSeconds(5)));
        Assert.Equal(CainiaoFailure.PrintFailed, failures[0].Reason);
        Assert.Equal(command, failures[0].Payload);
    }

    [Fact]
    public void Queue_fails_with_NoPrinter_instead_of_misprinting_A4_to_thermal_when_A4_printer_missing()
    {
        var printed = new List<string>();
        var failures = new List<string>();
        var a4Page = new CainiaoPreparedPage(new CainiaoPage(297, 210, Array.Empty<CainiaoImageBox>()), Array.Empty<System.Drawing.Bitmap>());

        using var queue = new CainiaoPrintQueue(
            configuredPrinter: () => "BIXOLON XD3",
            installedPrinters: () => new[] { "BIXOLON XD3" },
            prepare: _ => new CainiaoPreparedPrint(new[] { a4Page }),
            print: (_, printer) => { lock (printed) printed.Add(printer); },
            log: _ => { },
            reportFailure: (reason, _, _, _) => { lock (failures) failures.Add(reason); },
            beginJob: _ => true,
            endJob: () => { },
            routeA4Separately: () => true,
            a4Printer: () => "Missing LaserJet");

        Assert.True(queue.TryEnqueue(Command(null), out _));

        Assert.True(SpinWait.SpinUntil(() => { lock (failures) return failures.Count == 1; }, TimeSpan.FromSeconds(5)));
        Assert.Equal(CainiaoFailure.NoPrinter, failures[0]);
        Assert.Empty(printed);
    }

    [Fact]
    public void Listener_preview_routes_A4_to_A4_printer_and_refuses_when_A4_printer_is_missing()
    {
        const string a4Template = """
            <page width="297" height="210">
              <layout left="5" top="5" width="287" height="200">
                <text>Pick List</text>
              </layout>
            </page>
            """;
        const string cmd = """
            {"cmd":"print","requestID":"r1","task":{"taskID":"t-a4","preview":true,"printer":null,
              "documents":[{"contents":[{"templateURL":"http://x/a4.template","data":{}}]}]}}
            """;

        var printed = new List<string>();
        using var okListener = new CainiaoCompatListener(
            new CainiaoCompatConfig
            {
                Enabled = true,
                PrinterName = "BIXOLON XD3",
                PrintPreviews = true,
                RouteA4Separately = true,
                A4PrinterName = "HP LaserJet"
            },
            log: _ => { },
            installedPrinters: () => new[] { "BIXOLON XD3", "HP LaserJet" },
            fetchText: _ => a4Template,
            fetchBytes: _ => Array.Empty<byte>(),
            print: (_, printer) => { lock (printed) printed.Add(printer); },
            reportFailure: (_, _, _, _) => { },
            queueStorePath: null);

        var okResp = okListener.HandleMessage(cmd, origin: null);
        Assert.Contains("\"status\":\"success\"", okResp);
        Assert.True(SpinWait.SpinUntil(() => { lock (printed) return printed.Count == 1; }, TimeSpan.FromSeconds(5)));
        Assert.Equal("HP LaserJet", printed[0]);

        // Now with A4 printer unplugged: preview must NOT auto-print to the thermal printer
        var badPrinted = new List<string>();
        using var missingA4Listener = new CainiaoCompatListener(
            new CainiaoCompatConfig
            {
                Enabled = true,
                PrinterName = "BIXOLON XD3",
                PrintPreviews = true,
                RouteA4Separately = true,
                A4PrinterName = "Unplugged HP"
            },
            log: _ => { },
            installedPrinters: () => new[] { "BIXOLON XD3" },
            fetchText: _ => a4Template,
            fetchBytes: _ => Array.Empty<byte>(),
            print: (_, printer) => { lock (badPrinted) badPrinted.Add(printer); },
            reportFailure: (_, _, _, _) => { },
            queueStorePath: null);

        var missingResp = missingA4Listener.HandleMessage(cmd, origin: null);
        Assert.Contains("\"status\":\"success\"", missingResp);
        Assert.Equal(0, missingA4Listener.PendingJobs);
        Assert.Empty(badPrinted);
    }
}
