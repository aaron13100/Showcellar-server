// SlopTank modification notice: added or changed by SlopTank on 2026-12-13, 2026-12-24, 2026-12-27.
#nullable disable

#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using System.Threading;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Controller.Persistence;

/// <summary>
/// Provides methods for accessing MediaStreams.
/// </summary>
public interface IMediaStreamRepository
{
    /// <summary>
    /// Gets the media streams.
    /// </summary>
    /// <param name="filter">The query.</param>
    /// <returns>IEnumerable{MediaStream}.</returns>
    IReadOnlyList<MediaStream> GetMediaStreams(MediaStreamQuery filter);

    /// <summary>
    /// Gets all language codes of the provided stream type.
    /// </summary>
    /// <param name="mediaStreamType">The type of the media stream.</param>
    /// <returns>IEnumerable{string}.</returns>
    IReadOnlyList<string> GetMediaStreamLanguages(MediaStreamType mediaStreamType);

    /// <summary>
    /// Saves the media streams. Each user's remembered audio and subtitle choice on the item follows its track to
    /// the new numbering, or is dropped when that track is gone.
    /// </summary>
    /// <param name="item">The item the streams belong to. Its user data is reloaded when a choice moves.</param>
    /// <param name="streams">The streams.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    void SaveMediaStreams(BaseItem item, IReadOnlyList<MediaStream> streams, CancellationToken cancellationToken);
}
