// SlopTank modification notice: added or changed by SlopTank on 2026-10-04, 2026-10-14, 2026-10-31, 2026-11-11, 2026-11-15, 2026-12-06, 2026-12-20, 2026-12-21, 2026-12-24, 2026-12-25.
#pragma warning disable CS1591
using System;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.PlaybackPreparation;

namespace MediaBrowser.Controller.PlaybackPreparation;

/// <summary>Server-owned admission and result boundary for the worker.</summary>
public interface IPlaybackPreparationService
{
    /// <summary>Gets a value indicating whether playback requires attestation by the configured or bundled worker.</summary>
    bool RequiresVerifiedPlayback { get; }

    /// <summary>Claims the next item the given lane may work on.</summary>
    /// <param name="lane">The kind of work the claimant takes: everything, or verification only.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The claimed request, or <c>null</c> when nothing is waiting for that lane.</returns>
    Task<PlaybackPreparationRequest?> ClaimAsync(PlaybackPreparationLane lane, CancellationToken cancellationToken);

    /// <summary>
    /// Releases a claim whose verification found the file needs conversion, so the <see cref="PlaybackPreparationLane.Any"/>
    /// lane can take it. The classification already submitted stays on the attempt.
    /// </summary>
    /// <param name="requestId">The claim being released.</param>
    /// <param name="request">The request as the claimant holds it.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the claim is released.</returns>
    Task DeferConversionAsync(Guid requestId, PlaybackPreparationRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Ends the lease of a job that stopped without a final result, so the item is tried again after the
    /// usual failure cool-down instead of staying held until the lease runs out. A finished attempt is unchanged.
    /// </summary>
    /// <param name="requestId">The claim whose job ended.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the lease is ended.</returns>
    Task AbandonAsync(Guid requestId, CancellationToken cancellationToken);

    /// <summary>
    /// Forgets the failures of a title and of everything beneath it, so files that are waiting or held after
    /// failing are tried again at the next claim.
    /// </summary>
    /// <param name="itemId">The title, season, show or library.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the failures no longer count.</returns>
    Task RetryFailedAsync(Guid itemId, CancellationToken cancellationToken);

    Task SubmitResultAsync(Guid requestId, PlaybackPreparationResult result, CancellationToken cancellationToken);

    Task RenewAsync(Guid requestId, PlaybackPreparationRequest request, CancellationToken cancellationToken);

    Task<PlaybackPreparationRequest> RecheckAsync(Guid requestId, PlaybackPreparationRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Verifies that a Ready item still describes the file under its path. When it does not,
    /// the persisted row and <paramref name="item"/> itself return to Pending.
    /// </summary>
    /// <param name="item">The item about to be played.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns><c>true</c> when playback may proceed.</returns>
    Task<bool> VerifyPlaybackReadinessAsync(BaseItem item, CancellationToken cancellationToken);

    /// <summary>
    /// Finds the items whose persisted Ready row no longer describes the file under the item's
    /// current path, so the caller can return them to Pending before saving.
    /// </summary>
    /// <param name="items">The items about to be saved.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The ids of the items whose readiness must be invalidated.</returns>
    Task<System.Collections.Generic.IReadOnlyCollection<Guid>> FindChangedReadinessAsync(
        System.Collections.Generic.IReadOnlyCollection<BaseItem> items,
        CancellationToken cancellationToken);
}

public sealed class PlaybackPreparationException : Exception
{
    public PlaybackPreparationException(int statusCode, string code, string message)
        : base(message)
    {
        StatusCode = statusCode;
        Code = code;
    }

    public int StatusCode { get; }

    public string Code { get; }
}
