// SlopTank modification notice: added or changed by SlopTank on 2026-12-14, 2026-12-24, 2026-12-27.
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.MediaEncoding.Subtitles;

/// <summary>
/// Precomputes a video's embedded subtitles as soon as the library adds or changes it, so that
/// something imported or rewritten during the day does not wait for the nightly task.
/// </summary>
public sealed class ImportSubtitlePrecomputeService : BackgroundService
{
    private readonly ILogger<ImportSubtitlePrecomputeService> _logger;
    private readonly ILibraryManager _libraryManager;
    private readonly ViewerAwareSubtitleExtraction _extraction;
    private readonly Channel<Video> _changed = Channel.CreateUnbounded<Video>();

    // One library refresh reports the same video several times; it needs one turn in the queue.
    private readonly ConcurrentDictionary<Guid, bool> _waiting = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="ImportSubtitlePrecomputeService"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="libraryManager">The library manager that reports added and changed items.</param>
    /// <param name="mediaSourceManager">The media source manager.</param>
    /// <param name="subtitleEncoder">The subtitle encoder that owns the extraction cache.</param>
    /// <param name="sessionManager">The session manager, used to stay out of the way of viewers.</param>
    /// <param name="clock">The clock.</param>
    public ImportSubtitlePrecomputeService(
        ILogger<ImportSubtitlePrecomputeService> logger,
        ILibraryManager libraryManager,
        IMediaSourceManager mediaSourceManager,
        ISubtitleEncoder subtitleEncoder,
        ISessionManager sessionManager,
        TimeProvider clock)
    {
        _logger = logger;
        _libraryManager = libraryManager;
        _extraction = new ViewerAwareSubtitleExtraction(logger, mediaSourceManager, subtitleEncoder, sessionManager, clock);
    }

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded += OnItemChanged;
        _libraryManager.ItemUpdated += OnItemChanged;
        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded -= OnItemChanged;
        _libraryManager.ItemUpdated -= OnItemChanged;
        return base.StopAsync(cancellationToken);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var video in _changed.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            // Released before extracting, so a change that lands meanwhile queues the video again.
            _waiting.TryRemove(video.Id, out _);
            try
            {
                await _extraction.ExtractAsync(video, stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // An exception that leaves a background service stops the whole server.
                _logger.LogError(ex, "Error precomputing subtitles for {ItemName} ({ItemId})", video.Name, video.Id);
            }
        }
    }

    // Raised from inside library refreshes, so it only queues.
    private void OnItemChanged(object? sender, ItemChangeEventArgs e)
    {
        if (e.Item is Video { IsVirtualItem: false, SourceType: SourceType.Library } video && _waiting.TryAdd(video.Id, true))
        {
            _changed.Writer.TryWrite(video);
        }
    }
}
