// SlopTank modification notice: added or changed by SlopTank on 2026-11-29, 2026-12-12, 2026-12-24, 2026-12-27.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Emby.Server.Implementations.ScheduledTasks.Tasks;

/// <summary>
/// Pre-generates common library image sizes through the request image cache.
/// </summary>
public sealed class WarmImageCacheTask : IScheduledTask
{
    // Keep in sync with IMAGE_QUALITY in the web client's itemImageUrl.ts.
    private const int ImageQuality = 82;

    // Estimated from 20 live library items and the home tiles (t_261128_115355_475).
    private static readonly TimeSpan _expectedFirstRun = TimeSpan.FromSeconds(8288);

    // Chromium advertises WebP, which the image processor prefers when available.
    private static readonly ImageFormat[] _outputFormats = [ImageFormat.Webp, ImageFormat.Jpg, ImageFormat.Png];

    private static readonly (ImageType Type, int Width)[] _variants =
    [
        (ImageType.Primary, 240),
        (ImageType.Primary, 320),
        (ImageType.Primary, 480),
        (ImageType.Thumb, 480),
        (ImageType.Backdrop, 1920),
        (ImageType.Logo, 480),
        (ImageType.Logo, 640)
    ];

    private static readonly (ImageType Type, int Width)[] _episodeVariants =
    [
        (ImageType.Primary, 640),
        (ImageType.Thumb, 640)
    ];

    private static readonly (ImageType Type, int Width)[] _libraryTileVariants = [(ImageType.Primary, 480)];

    private static readonly (ImageType Type, int Width)[] _personVariants = [(ImageType.Primary, 240)];

    private readonly ILibraryManager _libraryManager;
    private readonly IImageProcessor _imageProcessor;
    private readonly ISessionManager _sessionManager;
    private readonly ILocalizationManager _localization;
    private readonly ILogger<WarmImageCacheTask> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="WarmImageCacheTask"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="imageProcessor">The request image processor.</param>
    /// <param name="sessionManager">The session manager.</param>
    /// <param name="localization">The localization manager.</param>
    /// <param name="logger">The task logger.</param>
    public WarmImageCacheTask(
        ILibraryManager libraryManager,
        IImageProcessor imageProcessor,
        ISessionManager sessionManager,
        ILocalizationManager localization,
        ILogger<WarmImageCacheTask> logger)
    {
        _libraryManager = libraryManager;
        _imageProcessor = imageProcessor;
        _sessionManager = sessionManager;
        _localization = localization;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Warm image cache";

    /// <inheritdoc />
    public string Description => "Pre-generate frequently requested library images.";

    /// <inheritdoc />
    public string Category => _localization.GetLocalizedString("TasksLibraryCategory");

    /// <inheritdoc />
    public string Key => nameof(WarmImageCacheTask);

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.FromHours(4).Ticks
        };
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        progress.Report(0);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var timeout = 2 * _expectedFirstRun;
        deadline.CancelAfter(timeout);
        var token = deadline.Token;

        var items = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes =
            [
                BaseItemKind.Movie,
                BaseItemKind.Series,
                BaseItemKind.Season,
                BaseItemKind.Episode,
                BaseItemKind.CollectionFolder,
                BaseItemKind.Person
            ],
            SourceTypes = [SourceType.Library],
            IsVirtualItem = false,
            Recursive = true,
            DtoOptions = new DtoOptions(true)
        });

        var completed = 0;
        try
        {
            foreach (var item in items)
            {
                token.ThrowIfCancellationRequested();
                while (_sessionManager.Sessions.Any(session => session.NowPlayingItem is not null && !session.PlayState.IsPaused))
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
                }

                await WarmItemAsync(item, token).ConfigureAwait(false);
                progress.Report(100.0 * ++completed / items.Count);
            }

            token.ThrowIfCancellationRequested();
            progress.Report(100);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Warm image cache timed out after {Timeout}, processing {Completed} of {Total} items", timeout, completed, items.Count);
            throw;
        }
    }

    private async Task WarmItemAsync(BaseItem item, CancellationToken cancellationToken)
    {
        var variants = item switch
        {
            CollectionFolder => _libraryTileVariants,
            Person => _personVariants,
            Episode => _variants.Concat(_episodeVariants),
            _ => _variants
        };
        foreach (var (type, width) in variants)
        {
            var index = 0;
            foreach (var image in item.GetImages(type))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var imageIndex = index++;
                if (!image.IsLocalFile)
                {
                    continue;
                }

                var options = new ImageProcessingOptions
                {
                    Item = item,
                    Image = image,
                    ItemId = item.Id,
                    ImageIndex = imageIndex,
                    MaxWidth = width,
                    Quality = ImageQuality,
                    SupportedOutputFormats = _outputFormats
                };
                await _imageProcessor.WarmImage(options, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
