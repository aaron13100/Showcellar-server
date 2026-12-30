// SlopTank modification notice: added or changed by SlopTank on 2026-12-04, 2026-12-14, 2026-12-24, 2026-12-27.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.MediaEncoding.Subtitles;

/// <summary>
/// Extracts every embedded subtitle track of every library video into the subtitle cache ahead of
/// playback, so turning subtitles on reads a small cached file instead of waiting for ffmpeg to read
/// the whole video. Live requests still extract only the track they ask for; this task is what makes
/// that path a cache hit. Fresh cache entries are skipped, so a run after the first one only touches
/// new or replaced files. The media files themselves are never changed.
/// </summary>
public class PrecomputeSubtitlesTask : IScheduledTask
{
    private const int QueryPageLimit = 100;

    private readonly ILibraryManager _libraryManager;
    private readonly ILocalizationManager _localization;
    private readonly ViewerAwareSubtitleExtraction _extraction;

    /// <summary>
    /// Initializes a new instance of the <see cref="PrecomputeSubtitlesTask"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="mediaSourceManager">The media source manager.</param>
    /// <param name="subtitleEncoder">The subtitle encoder that owns the extraction cache.</param>
    /// <param name="sessionManager">The session manager, used to stay out of the way of viewers.</param>
    /// <param name="localization">The localization manager.</param>
    /// <param name="clock">The clock.</param>
    public PrecomputeSubtitlesTask(
        ILogger<PrecomputeSubtitlesTask> logger,
        ILibraryManager libraryManager,
        IMediaSourceManager mediaSourceManager,
        ISubtitleEncoder subtitleEncoder,
        ISessionManager sessionManager,
        ILocalizationManager localization,
        TimeProvider clock)
    {
        _libraryManager = libraryManager;
        _localization = localization;
        _extraction = new ViewerAwareSubtitleExtraction(logger, mediaSourceManager, subtitleEncoder, sessionManager, clock);
    }

    /// <inheritdoc />
    public string Name => _localization.GetLocalizedString("TaskPrecomputeSubtitles");

    /// <inheritdoc />
    public string Description => _localization.GetLocalizedString("TaskPrecomputeSubtitlesDescription");

    /// <inheritdoc />
    public string Key => "PrecomputeSubtitles";

    /// <inheritdoc />
    public string Category => _localization.GetLocalizedString("TasksLibraryCategory");

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return
        [
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.DailyTrigger,
                TimeOfDayTicks = TimeSpan.FromHours(4).Ticks
            }
        ];
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var query = new InternalItemsQuery
        {
            MediaTypes = [MediaType.Video],
            SourceTypes = [SourceType.Library],
            IsVirtualItem = false,
            IsFolder = false,
            Recursive = true,
            IncludeOwnedItems = true,
            Limit = QueryPageLimit
        };

        var numberOfVideos = _libraryManager.GetCount(query);
        var numComplete = 0;

        for (var startIndex = 0; startIndex < numberOfVideos; startIndex += QueryPageLimit)
        {
            query.StartIndex = startIndex;
            foreach (var video in _libraryManager.GetItemList(query).OfType<Video>())
            {
                await _extraction.ExtractAsync(video, cancellationToken).ConfigureAwait(false);
                numComplete++;
                progress.Report(100d * numComplete / numberOfVideos);
            }
        }

        progress.Report(100);
    }
}
