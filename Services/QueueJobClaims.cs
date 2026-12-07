using System.Collections.Concurrent;

namespace LabelPrinter.Services;

/// <summary>
/// Process-wide record of which persisted print jobs a queue worker is processing right now.
///
/// Save and Apply rebuilds the listeners: the old queue's Dispose waits only briefly, and the
/// new queue reloads the queue file — which still holds the job the old worker is printing
/// (a job leaves the file only once it is done). Without this, the new queue would print that
/// job a second time. A worker therefore claims a job before processing it, skips jobs another
/// worker holds, and re-checks the file after claiming (the other worker may just have finished
/// it). The finishing worker removes the job from the file BEFORE releasing its claim.
/// Job ids are GUIDs, so one set serves every queue file.
/// </summary>
public static class QueueJobClaims
{
    private static readonly ConcurrentDictionary<string, byte> InFlight = new(StringComparer.Ordinal);

    public static bool TryClaim(string jobId) => InFlight.TryAdd(jobId, 0);

    public static void Release(string jobId) => InFlight.TryRemove(jobId, out _);

    public static bool IsClaimed(string jobId) => InFlight.ContainsKey(jobId);
}
