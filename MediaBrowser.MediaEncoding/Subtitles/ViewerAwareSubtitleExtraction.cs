// SlopTank modification notice: added or changed by SlopTank on 2026-12-14, 2026-12-24, 2026-12-27.
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.MediaEncoding.Subtitles;

/// <summary>
/// Extracts a video's embedded subtitles ahead of playback while nobody is watching, because a
/// whole-file read competes with a viewer's playback start.
/// </summary>
internal sealed class ViewerAwareSubtitleExtraction
{
    // Matches the cadence at which bundled playback preparation rechecks for viewers.
    private static readonly TimeSpan _viewerRecheckInterval = TimeSpan.FromSeconds(30);

    // How long a viewer who starts watching can share the disk with an extraction before it stops.
    private static readonly TimeSpan _playbackStartPollInterval = TimeSpan.FromSeconds(5);

    private readonly ILogger _logger;
    private readonly IMediaSourceManager _mediaSourceManager;
    private readonly ISubtitleEncoder _subtitleEncoder;
    private readonly ISessionManager _sessionManager;
    private readonly TimeProvider _clock;

    public ViewerAwareSubtitleExtraction(
        ILogger logger,
        IMediaSourceManager mediaSourceManager,
        ISubtitleEncoder subtitleEncoder,
        ISessionManager sessionManager,
        TimeProvider clock)
    {
        _logger = logger;
        _mediaSourceManager = mediaSourceManager;
        _subtitleEncoder = subtitleEncoder;
        _sessionManager = sessionManager;
        _clock = clock;
    }

    /// <summary>
    /// Extracts one video's subtitles, starting over after each viewer who interrupts it.
    /// </summary>
    /// <param name="video">The video.</param>
    /// <param name="cancellationToken">The caller's cancellation token.</param>
    /// <returns>A task that completes once the extraction ran uninterrupted.</returns>
    public async Task ExtractAsync(Video video, CancellationToken cancellationToken)
    {
        while (!await TryExtractAsync(video, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogInformation("Playback started while precomputing subtitles for {ItemName} ({ItemId}); extracting them again once it stops", video.Name, video.Id);
        }
    }

    // False when someone started watching and the video must be extracted again.
    private async Task<bool> TryExtractAsync(Video video, CancellationToken cancellationToken)
    {
        await WaitWhileSomeoneIsWatchingAsync(cancellationToken).ConfigureAwait(false);

        using var extraction = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var watcher = CancelWhenSomeoneStartsWatchingAsync(extraction);
        Exception? failure = null;
        try
        {
            // The same sources the live subtitle request resolves, so the cache keys match;
            // no probing, because a video without known streams has no known tracks to extract.
            var mediaSources = await _mediaSourceManager.GetPlaybackMediaSources(video, null, false, false, extraction.Token).ConfigureAwait(false);
            foreach (var mediaSource in mediaSources)
            {
                await _subtitleEncoder.ExtractAllExtractableSubtitles(mediaSource, extraction.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        // The encoder swallows its own failures, cancellation included, so only the token can say
        // whether the extraction was cut short. A cut-short extraction leaves no cache entry behind.
        var cutShort = extraction.IsCancellationRequested;
        await extraction.CancelAsync().ConfigureAwait(false);
        await watcher.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (cutShort)
        {
            return false;
        }

        if (failure is not null)
        {
            _logger.LogError(failure, "Error precomputing subtitles for {ItemName} ({ItemId})", video.Name, video.Id);
        }

        return true;
    }

    private async Task CancelWhenSomeoneStartsWatchingAsync(CancellationTokenSource extraction)
    {
        while (!extraction.IsCancellationRequested)
        {
            await Task.Delay(_playbackStartPollInterval, _clock, extraction.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (!extraction.IsCancellationRequested && IsSomeoneWatching())
            {
                await extraction.CancelAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task WaitWhileSomeoneIsWatchingAsync(CancellationToken cancellationToken)
    {
        while (IsSomeoneWatching())
        {
            await Task.Delay(_viewerRecheckInterval, _clock, cancellationToken).ConfigureAwait(false);
        }
    }

    private bool IsSomeoneWatching()
        => _sessionManager.Sessions.Any(session => session.IsPlaybackActive(_clock.GetUtcNow().UtcDateTime));
}
