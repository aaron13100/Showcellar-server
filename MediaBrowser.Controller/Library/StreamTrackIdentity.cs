// SlopTank modification notice: added or changed by SlopTank on 2026-12-13, 2026-12-24, 2026-12-27.
using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Controller.Library;

/// <summary>
/// Follows a track from one stream list of a title to another. A stream is numbered by its position, and adding or
/// removing a sidecar renumbers the streams after it, so a number alone does not say which track was meant.
/// </summary>
public static class StreamTrackIdentity
{
    /// <summary>
    /// Finds the number a track has in a newer stream list.
    /// </summary>
    /// <param name="before">The stream list the number belongs to.</param>
    /// <param name="after">The newer stream list.</param>
    /// <param name="type">The type of the track.</param>
    /// <param name="index">The number of the track in <paramref name="before"/>. A negative number means "none selected".</param>
    /// <returns>The number of the same track in <paramref name="after"/>, a negative <paramref name="index"/> unchanged,
    /// or null when the track cannot be identified there.</returns>
    public static int? FindSameTrack(IReadOnlyList<MediaStream> before, IReadOnlyList<MediaStream> after, MediaStreamType type, int index)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        if (index < 0)
        {
            return index;
        }

        var track = before.FirstOrDefault(stream => stream.Type == type && stream.Index == index);
        if (track is null)
        {
            return null;
        }

        // Tracks nothing tells apart are followed by their order, which only holds while their number is unchanged.
        var identity = Identify(track);
        var alike = before.Where(stream => Identify(stream) == identity).OrderBy(stream => stream.Index).ToList();
        var candidates = after.Where(stream => Identify(stream) == identity).OrderBy(stream => stream.Index).ToList();
        return alike.Count == candidates.Count ? candidates[alike.IndexOf(track)].Index : null;
    }

    private static (MediaStreamType Type, bool IsExternal, string? Path, string? Language, string? Codec, string? Title, bool IsForced, bool IsHearingImpaired, int? Channels) Identify(MediaStream stream)
        => (
            stream.Type,
            stream.IsExternal,
            stream.IsExternal ? stream.Path : null,
            stream.Language,
            stream.Codec,
            stream.Title,
            stream.IsForced,
            stream.IsHearingImpaired,
            stream.Channels);
}
