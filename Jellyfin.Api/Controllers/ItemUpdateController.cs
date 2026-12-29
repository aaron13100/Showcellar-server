// SlopTank modification notice: added or changed by SlopTank on 2026-07-29, 2026-09-09, 2026-09-23, 2026-10-04, 2026-10-14, 2026-10-31, 2026-11-04, 2026-11-15, 2026-11-29, 2026-12-10, 2026-12-23, 2026-12-24, 2026-12-27.
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Api.Constants;
using Jellyfin.Api.Extensions;
using Jellyfin.Api.Helpers;
using Jellyfin.Data.Enums;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// Item update controller.
/// </summary>
[Route("")]
[Authorize(Policy = Policies.RequiresElevation)]
public class ItemUpdateController : BaseJellyfinApiController
{
    private readonly ILibraryManager _libraryManager;
    private readonly IProviderManager _providerManager;
    private readonly ILocalizationManager _localizationManager;
    private readonly IFileSystem _fileSystem;
    private readonly IServerConfigurationManager _serverConfigurationManager;
    private readonly ILogger<ItemUpdateController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ItemUpdateController"/> class.
    /// </summary>
    /// <param name="fileSystem">Instance of the <see cref="IFileSystem"/> interface.</param>
    /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="providerManager">Instance of the <see cref="IProviderManager"/> interface.</param>
    /// <param name="localizationManager">Instance of the <see cref="ILocalizationManager"/> interface.</param>
    /// <param name="serverConfigurationManager">Instance of the <see cref="IServerConfigurationManager"/> interface.</param>
    /// <param name="logger">Instance of the <see cref="ILogger{ItemUpdateController}"/> interface.</param>
    public ItemUpdateController(
        IFileSystem fileSystem,
        ILibraryManager libraryManager,
        IProviderManager providerManager,
        ILocalizationManager localizationManager,
        IServerConfigurationManager serverConfigurationManager,
        ILogger<ItemUpdateController> logger)
    {
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _localizationManager = localizationManager;
        _fileSystem = fileSystem;
        _serverConfigurationManager = serverConfigurationManager;
        _logger = logger;
    }

    /// <summary>
    /// Updates an item.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <param name="request">The new item properties.</param>
    /// <response code="204">Item updated.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>An <see cref="NoContentResult"/> on success, or a <see cref="NotFoundResult"/> if the item could not be found.</returns>
    [HttpPost("Items/{itemId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> UpdateItem([FromRoute, Required] Guid itemId, [FromBody, Required] BaseItemDto request)
    {
        var item = _libraryManager.GetItemById<BaseItem>(itemId, User.GetUserId());
        if (item is null)
        {
            return NotFound();
        }

        var updatedPath = GetValidatedVideoPathUpdate(item, request, out var pathError);
        if (pathError is not null)
        {
            return BadRequest(pathError);
        }

        var newLockData = request.LockData ?? false;
        var isLockedChanged = item.IsLocked != newLockData;
        await ApplyItemUpdateAsync(item, request, isLockedChanged, updatedPath).ConfigureAwait(false);
        if (updatedPath is not null)
        {
            _providerManager.QueueRefresh(
                item.Id,
                new MetadataRefreshOptions(new DirectoryService(_fileSystem))
                {
                    MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
                    ReplaceAllMetadata = false
                },
                RefreshPriority.High);
        }

        return NoContent();
    }

    private string? GetValidatedVideoPathUpdate(BaseItem item, BaseItemDto request, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(request.Path)
            || string.Equals(request.Path, item.Path, StringComparison.Ordinal))
        {
            return null;
        }

        if (item is not Video)
        {
            error = "Only a video library record can be moved to another media path.";
            return null;
        }

        if (!Path.IsPathFullyQualified(request.Path)
            || (Uri.TryCreate(request.Path, UriKind.Absolute, out var uri) && (!uri.IsFile || uri.IsUnc)))
        {
            error = "The new media path must be a fully qualified local file path.";
            return null;
        }

        string destination;
        try
        {
            destination = Path.GetFullPath(request.Path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"The new media path is invalid: {exception.Message}";
            return null;
        }

        var pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (item.Path is not null && string.Equals(Path.GetFullPath(item.Path), destination, pathComparison))
        {
            return null;
        }

        var isInsideLibrary = _libraryManager.GetVirtualFolders()
            .SelectMany(folder => folder.Locations)
            .Where(location => Path.IsPathFullyQualified(location))
            .Select(Path.GetFullPath)
            .Any(location =>
            {
                var relative = Path.GetRelativePath(location, destination);
                return !Path.IsPathRooted(relative)
                    && !string.Equals(relative, "..", pathComparison)
                    && !relative.StartsWith(".." + Path.DirectorySeparatorChar, pathComparison)
                    && !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, pathComparison);
            });
        if (!isInsideLibrary)
        {
            error = "The new media path must be inside an existing library location.";
            return null;
        }

        if (!_fileSystem.FileExists(destination))
        {
            error = "The new media file does not exist.";
            return null;
        }

        var occupiedItems = _libraryManager.GetItemList(new InternalItemsQuery
        {
            Path = destination,
            Recursive = true,
            IncludeOwnedItems = true,
            GroupByPresentationUniqueKey = false,
            EnableTotalRecordCount = false
        });
        if (occupiedItems.Any(existing => !existing.Id.Equals(item.Id)))
        {
            error = "The new media path is already assigned to another library record.";
            return null;
        }

        return destination;
    }

    private async Task ApplyItemUpdateAsync(BaseItem item, BaseItemDto request, bool isLockedChanged, string? updatedPath)
    {
        var newLockData = request.LockData ?? false;
        var series = item as Series;
        var displayOrderChanged = series is not null && !string.Equals(
            series.DisplayOrder ?? string.Empty,
            request.DisplayOrder ?? string.Empty,
            StringComparison.OrdinalIgnoreCase);

        // Debug-only phase boundaries (c266): a start line precedes every await so a
        // request stuck in one phase is still attributable when no completion line follows.
        var requestStart = Stopwatch.GetTimestamp();
        var phaseStart = requestStart;
        _logger.LogDebug(
            "Item update phase people start: item={ItemId} kind={Kind} hasPeople={HasPeople}",
            item.Id,
            item.GetType().Name,
            request.People is not null);
        if (request.People is not null)
        {
            _libraryManager.UpdatePeople(
                item,
                request.People.Select(x => new PersonInfo
                {
                    Name = x.Name,
                    Role = x.Role,
                    Type = x.Type
                }).ToList());
        }

        _logger.LogDebug(
            "Item update phase people done: item={ItemId} phaseMs={PhaseMs} totalMs={TotalMs}",
            item.Id,
            Stopwatch.GetElapsedTime(phaseStart).TotalMilliseconds,
            Stopwatch.GetElapsedTime(requestStart).TotalMilliseconds);

        phaseStart = Stopwatch.GetTimestamp();
        _logger.LogDebug("Item update phase descendants start: item={ItemId}", item.Id);
        await UpdateItem(request, item).ConfigureAwait(false);
        _logger.LogDebug(
            "Item update phase descendants done: item={ItemId} phaseMs={PhaseMs} totalMs={TotalMs}",
            item.Id,
            Stopwatch.GetElapsedTime(phaseStart).TotalMilliseconds,
            Stopwatch.GetElapsedTime(requestStart).TotalMilliseconds);
        if (updatedPath is not null && item is Video video)
        {
            video.Path = updatedPath;
            video.IngestState = Jellyfin.Database.Implementations.Enums.IngestState.Pending;
            video.PlaybackReadiness = Jellyfin.Database.Implementations.Enums.PlaybackReadiness.Pending;
            video.PlaybackReadyObjectIdentity = null;
            video.PlaybackReadyAlgorithmVersion = null;
        }

        item.OnMetadataChanged();
        phaseStart = Stopwatch.GetTimestamp();
        _logger.LogDebug("Item update phase root repository start: item={ItemId}", item.Id);
        await item.UpdateToRepositoryAsync(
            updatedPath is null ? ItemUpdateType.MetadataEdit : ItemUpdateType.MetadataImport,
            CancellationToken.None).ConfigureAwait(false);
        _logger.LogDebug(
            "Item update phase root repository done: item={ItemId} phaseMs={PhaseMs} totalMs={TotalMs}",
            item.Id,
            Stopwatch.GetElapsedTime(phaseStart).TotalMilliseconds,
            Stopwatch.GetElapsedTime(requestStart).TotalMilliseconds);

        if (isLockedChanged && item is Folder folder)
        {
            foreach (var siblings in folder.GetRecursiveChildren().GroupBy(child => child.GetParent()))
            {
                var children = siblings.ToArray();
                foreach (var child in children)
                {
                    child.IsLocked = newLockData;
                }

                await _libraryManager.UpdateItemsAsync(children, siblings.Key, ItemUpdateType.MetadataEdit, CancellationToken.None).ConfigureAwait(false);
            }
        }

        if (displayOrderChanged)
        {
            _providerManager.QueueRefresh(
                series!.Id,
                new MetadataRefreshOptions(new DirectoryService(_fileSystem))
                {
                    MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
                    ImageRefreshMode = MetadataRefreshMode.FullRefresh,
                    ReplaceAllMetadata = true
                },
                RefreshPriority.High);
        }
    }

    /// <summary>
    /// Gets metadata editor info for an item.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <response code="200">Item metadata editor returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>An <see cref="OkResult"/> on success containing the metadata editor, or a <see cref="NotFoundResult"/> if the item could not be found.</returns>
    [HttpGet("Items/{itemId}/MetadataEditor")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<MetadataEditorInfo> GetMetadataEditorInfo([FromRoute, Required] Guid itemId)
    {
        var item = _libraryManager.GetItemById<BaseItem>(itemId, User.GetUserId());
        if (item is null)
        {
            return NotFound();
        }

        var info = new MetadataEditorInfo
        {
            ParentalRatingOptions = _localizationManager.GetParentalRatings().ToList(),
            ExternalIdInfos = _providerManager.GetExternalIdInfos(item).ToArray(),
            Countries = _localizationManager.GetCountries().ToArray(),
            Cultures = _localizationManager.GetCultures()
                .DistinctBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c.DisplayName)
                .ToArray()
        };

        if (!item.IsVirtualItem
            && item is not ICollectionFolder
            && item is not UserView
            && item is not AggregateFolder
            && item is not LiveTvChannel
            && item is not IItemByName
            && item.SourceType == SourceType.Library)
        {
            var inheritedContentType = _libraryManager.GetInheritedContentType(item);
            var configuredContentType = _libraryManager.GetConfiguredContentType(item);

            if (inheritedContentType is null || configuredContentType is not null)
            {
                info.ContentTypeOptions = GetContentTypeOptions(true).ToArray();
                info.ContentType = configuredContentType;

                if (inheritedContentType is null
                    || inheritedContentType == CollectionType.tvshows
                    || inheritedContentType == CollectionType.movies)
                {
                    info.ContentTypeOptions = info.ContentTypeOptions
                        .Where(i => string.IsNullOrWhiteSpace(i.Value)
                                    || string.Equals(i.Value, "TvShows", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(i.Value, "Movies", StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                }
            }
        }

        return info;
    }

    /// <summary>
    /// Updates an item's content type.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <param name="contentType">The content type of the item.</param>
    /// <response code="204">Item content type updated.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>An <see cref="NoContentResult"/> on success, or a <see cref="NotFoundResult"/> if the item could not be found.</returns>
    [HttpPost("Items/{itemId}/ContentType")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult UpdateItemContentType([FromRoute, Required] Guid itemId, [FromQuery] string? contentType)
    {
        var item = _libraryManager.GetItemById<BaseItem>(itemId, User.GetUserId());
        if (item is null)
        {
            return NotFound();
        }

        var path = item.ContainingFolderPath;

        var types = _serverConfigurationManager.Configuration.ContentTypes
            .Where(i => !string.IsNullOrWhiteSpace(i.Name))
            .Where(i => !string.Equals(i.Name, path, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (!string.IsNullOrWhiteSpace(contentType))
        {
            types.Add(new NameValuePair
            {
                Name = path,
                Value = contentType
            });
        }

        _serverConfigurationManager.Configuration.ContentTypes = types.ToArray();
        _serverConfigurationManager.SaveConfiguration();
        return NoContent();
    }

    private async Task UpdateItem(BaseItemDto request, BaseItem item)
    {
        item.Name = request.Name;
        item.ForcedSortName = request.ForcedSortName;

        item.OriginalTitle = string.IsNullOrWhiteSpace(request.OriginalTitle) ? null : request.OriginalTitle;
        item.OriginalLanguage = string.IsNullOrWhiteSpace(request.OriginalLanguage) ? null : request.OriginalLanguage;

        item.CriticRating = request.CriticRating;

        item.CommunityRating = request.CommunityRating;
        item.IndexNumber = request.IndexNumber;
        item.ParentIndexNumber = request.ParentIndexNumber;
        item.Overview = request.Overview;
        item.Genres = request.Genres.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        if (item is Episode episode)
        {
            episode.AirsAfterSeasonNumber = request.AirsAfterSeasonNumber;
            episode.AirsBeforeEpisodeNumber = request.AirsBeforeEpisodeNumber;
            episode.AirsBeforeSeasonNumber = request.AirsBeforeSeasonNumber;
        }

        if (request.Height is not null && item is LiveTvChannel channel)
        {
            channel.Height = request.Height.Value;
        }

        if (request.Taglines is not null)
        {
            item.Tagline = request.Taglines.FirstOrDefault();
        }

        if (request.Studios is not null)
        {
            item.Studios = Array.ConvertAll(request.Studios, x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        if (request.DateCreated.HasValue)
        {
            item.DateCreated = NormalizeDateTime(request.DateCreated.Value);
        }

        if (request.SeriesName is not null && item is IHasSeries hasSeries)
        {
            hasSeries.SeriesName = request.SeriesName;
        }

        item.EndDate = request.EndDate.HasValue ? NormalizeDateTime(request.EndDate.Value) : null;
        item.PremiereDate = request.PremiereDate.HasValue ? NormalizeDateTime(request.PremiereDate.Value) : null;
        item.ProductionYear = request.ProductionYear;

        // The stored row and the cached item differ after a save that failed part way, and
        // descendants may hold either, so rating and tag changes are measured against both.
        var storedItem = _libraryManager.RetrieveItem(item.Id) ?? item;
        string?[] previousOfficialRatings = [item.OfficialRating, storedItem.OfficialRating];
        string?[] previousCustomRatings = [item.CustomRating, storedItem.CustomRating];
        request.OfficialRating = string.IsNullOrWhiteSpace(request.OfficialRating) ? null : request.OfficialRating;
        item.OfficialRating = request.OfficialRating;
        item.CustomRating = request.CustomRating;

        var cachedTags = item.Tags;
        var storedTags = storedItem.Tags;
        var newTags = request.Tags.Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var removedTags = storedTags.Union(cachedTags).Except(newTags).ToList();
        var addedTags = newTags.Except(storedTags.Intersect(cachedTags)).ToList();
        item.Tags = newTags;

        if (item is Series rseries)
        {
            foreach (var season in rseries.Children.OfType<Season>())
            {
                if (Inherit(season, item))
                {
                    await season.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None).ConfigureAwait(false);
                }

                await InheritAllAsync(season.Children.OfType<Episode>(), season).ConfigureAwait(false);
            }
        }
        else if (item is Season season)
        {
            await InheritAllAsync(season.Children.OfType<Episode>(), season).ConfigureAwait(false);
        }
        else if (item is MusicAlbum album)
        {
            await InheritAllAsync(album.Children, album).ConfigureAwait(false);
        }

        if (request.ProductionLocations is not null)
        {
            item.ProductionLocations = request.ProductionLocations.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        item.PreferredMetadataCountryCode = request.PreferredMetadataCountryCode;
        item.PreferredMetadataLanguage = request.PreferredMetadataLanguage;

        if (item is IHasDisplayOrder hasDisplayOrder)
        {
            hasDisplayOrder.DisplayOrder = request.DisplayOrder;
        }

        if (item is IHasAspectRatio hasAspectRatio)
        {
            hasAspectRatio.AspectRatio = request.AspectRatio;
        }

        item.IsLocked = request.LockData ?? false;

        if (request.LockedFields is not null)
        {
            item.LockedFields = request.LockedFields;
        }

        // Only allow this for series. Runtimes for media comes from ffprobe.
        if (item is Series)
        {
            item.RunTimeTicks = request.RunTimeTicks;
        }

        foreach (var pair in request.ProviderIds.ToList())
        {
            if (string.IsNullOrEmpty(pair.Value))
            {
                request.ProviderIds.Remove(pair.Key);
            }
        }

        item.ProviderIds = request.ProviderIds;

        if (item is Video video)
        {
            video.Video3DFormat = request.Video3DFormat;
        }

        if (request.AlbumArtists is not null)
        {
            if (item is IHasAlbumArtist hasAlbumArtists)
            {
                hasAlbumArtists.AlbumArtists = Array.ConvertAll(request.AlbumArtists, i => i.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }

        if (request.ArtistItems is not null)
        {
            if (item is IHasArtist hasArtists)
            {
                hasArtists.Artists = Array.ConvertAll(request.ArtistItems, i => i.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }

        switch (item)
        {
            case Audio song:
                song.Album = request.Album;
                break;
            case MusicVideo musicVideo:
                musicVideo.Album = request.Album;
                break;
            case Series series:
                {
                    series.Status = GetSeriesStatus(request);

                    if (request.AirDays is not null)
                    {
                        series.AirDays = request.AirDays;
                        series.AirTime = request.AirTime;
                    }

                    break;
                }
        }

        // The values an edit passes down to descendants, comparable as one value.
        static (string OfficialRating, string CustomRating, string SeriesName, string Tags, int? Rating, int? SubRating) InheritedState(BaseItem entry)
            => (
                entry.OfficialRating ?? string.Empty,
                entry.CustomRating ?? string.Empty,
                (entry as IHasSeries)?.SeriesName ?? string.Empty,
                string.Join('|', entry.Tags),
                entry.InheritedParentalRatingValue,
                entry.InheritedParentalRatingSubValue);

        // Applies the edited item's inherited fields to a descendant and reports whether it
        // has to be written. Writing costs a metadata file and a database save each, so a
        // descendant is skipped when the cached item and its stored row both already hold
        // the result. Either one alone can be stale after a save that failed.
        bool Inherit(BaseItem child, BaseItem parent)
        {
            var before = InheritedState(child);

            if (item is Series && child is IHasSeries inSeries)
            {
                inSeries.SeriesName = item.Name;
            }

            if (!child.LockedFields.Contains(MetadataField.OfficialRating))
            {
                child.OfficialRating = GetPropagatedRating(child.OfficialRating, parent.OfficialRating, previousOfficialRatings, request.OfficialRating);
            }

            child.CustomRating = GetPropagatedRating(child.CustomRating, parent.CustomRating, previousCustomRatings, request.CustomRating);

            if (!child.LockedFields.Contains(MetadataField.Tags))
            {
                child.Tags = child.Tags.Concat(addedTags).Except(removedTags).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }

            child.OnMetadataChanged();

            var wanted = InheritedState(child);
            return before != wanted
                || _libraryManager.RetrieveItem(child.Id) is not { } stored
                || InheritedState(stored) != wanted;
        }

        async Task InheritAllAsync(IEnumerable<BaseItem> children, BaseItem parent)
        {
            var changed = children.Where(child => Inherit(child, parent)).ToArray();
            if (changed.Length > 0)
            {
                await _libraryManager.UpdateItemsAsync(changed, parent, ItemUpdateType.MetadataEdit, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Gets the rating a descendant should carry after the edited item's rating changed. A descendant with no rating,
    /// or with one of the edited item's previous ratings, follows the change when its parent has the new rating.
    /// A descendant with a rating of its own, or any descendant when the rating did not change, keeps its rating.
    /// </summary>
    private static string? GetPropagatedRating(string? childRating, string? parentRating, string?[] previousRatings, string? newRating)
    {
        var ratingChanged = Array.Exists(previousRatings, previous => !SameRating(previous, newRating));
        var parentFollows = SameRating(parentRating, newRating);
        var childFollows = string.IsNullOrEmpty(childRating) || Array.Exists(previousRatings, previous => SameRating(previous, childRating));

        return ratingChanged && parentFollows && childFollows ? newRating : childRating;
    }

    private static bool SameRating(string? first, string? second)
        => string.Equals(first ?? string.Empty, second ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    private SeriesStatus? GetSeriesStatus(BaseItemDto item)
    {
        if (string.IsNullOrEmpty(item.Status))
        {
            return null;
        }

        return Enum.Parse<SeriesStatus>(item.Status, true);
    }

    private DateTime NormalizeDateTime(DateTime val)
    {
        return DateTime.SpecifyKind(val, DateTimeKind.Utc);
    }

    private List<NameValuePair> GetContentTypeOptions(bool isForItem)
    {
        var list = new List<NameValuePair>();

        if (isForItem)
        {
            list.Add(new NameValuePair
            {
                Name = "Inherit",
                Value = string.Empty
            });
        }

        list.Add(new NameValuePair
        {
            Name = "Movies",
            Value = "movies"
        });
        list.Add(new NameValuePair
        {
            Name = "Music",
            Value = "music"
        });
        list.Add(new NameValuePair
        {
            Name = "Shows",
            Value = "tvshows"
        });

        if (!isForItem)
        {
            list.Add(new NameValuePair
            {
                Name = "Books",
                Value = "books"
            });
        }

        list.Add(new NameValuePair
        {
            Name = "HomeVideos",
            Value = "homevideos"
        });
        list.Add(new NameValuePair
        {
            Name = "MusicVideos",
            Value = "musicvideos"
        });
        list.Add(new NameValuePair
        {
            Name = "Photos",
            Value = "photos"
        });

        if (!isForItem)
        {
            list.Add(new NameValuePair
            {
                Name = "MixedContent",
                Value = string.Empty
            });
        }

        foreach (var val in list)
        {
            val.Name = _localizationManager.GetLocalizedString(val.Name);
        }

        return list;
    }
}
