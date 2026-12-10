namespace LabelPrinter.Services;

/// <summary>Failure reason codes for 魔方/Cainiao-compat jobs (also used as i18n keys "fail.&lt;code&gt;").</summary>
public static class CainiaoFailure
{
    public const string BadCommand = "bad_command";
    public const string TemplateFetchFailed = "template_fetch_failed";
    public const string TemplateUnsupported = "template_unsupported";
    public const string ImageFetchFailed = "image_fetch_failed";
    public const string NoPrinter = "no_printer";
    public const string BusyTimeout = "busy_timeout";
    public const string PrintFailed = "print_failed";
    public const string QueueFull = "queue_full";

    /// <summary>
    /// A task split across printers (A4 routing) where some batches printed and a later one
    /// failed. The reported command holds only the documents still to print, so a retry never
    /// prints the finished part again; the original task still counts as printed.
    /// </summary>
    public const string PartialPrint = "partial_print";
}

/// <summary>
/// A job step failed for a known reason. <see cref="Target"/> is the URL (template or image)
/// the failure is about, shown in the failure list's "file" column.
/// </summary>
public sealed class CainiaoJobException : Exception
{
    public string Reason { get; }
    public string? Target { get; }

    public CainiaoJobException(string reason, string message, string? target = null, Exception? inner = null)
        : base(message, inner)
    {
        Reason = reason;
        Target = target;
    }
}
