// SlopTank modification notice: added or changed by SlopTank on 2026-12-25.
// allow-no-test-found: private integration coverage is assigned to sloptank-tests/server/tests.
using System;
using System.Collections.Generic;
using System.Linq;

namespace Emby.Server.Implementations.PlaybackPreparation;

/// <summary>Decides when a file whose preparation failed may be tried again.</summary>
internal static class PreparationRetryPolicy
{
    /// <summary>The wait after any failure, and the whole wait after a temporary refusal.</summary>
    internal static readonly TimeSpan BaseWait = TimeSpan.FromMinutes(5);

    private const int MaximumFailedConversions = 3;
    private static readonly TimeSpan LongestWait = TimeSpan.FromDays(1);

    /// <summary>
    /// Each failure doubles the wait, up to a day. A file whose conversion failed several times is not tried again
    /// at all. A failure faster than the base wait never holds a file: retrying it daily costs almost nothing,
    /// and its cause (an unreadable drive, a worker that cannot start) may have nothing to do with the file.
    /// </summary>
    /// <param name="failures">The failures that count against this exact file under this build.</param>
    /// <param name="now">The current time.</param>
    /// <returns><c>true</c> when the file may be claimed.</returns>
    internal static bool IsDue(IReadOnlyCollection<Failure> failures, DateTime now)
    {
        if (failures.Count == 0)
        {
            return true;
        }

        if (failures.Count(failure => failure.EndedAtUtc - failure.StartedAtUtc >= BaseWait) >= MaximumFailedConversions)
        {
            return false;
        }

        var wait = BaseWait * Math.Pow(2, Math.Min(failures.Count - 1, 10));
        return failures.Max(failure => failure.EndedAtUtc) + (wait < LongestWait ? wait : LongestWait) <= now;
    }

    /// <summary>One failed attempt.</summary>
    /// <param name="StartedAtUtc">When the file was claimed.</param>
    /// <param name="EndedAtUtc">When the attempt failed.</param>
    internal readonly record struct Failure(DateTime StartedAtUtc, DateTime EndedAtUtc);
}
