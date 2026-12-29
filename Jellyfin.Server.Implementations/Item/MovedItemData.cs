// SlopTank modification notice: added or changed by SlopTank on 2026-12-25, 2026-12-26.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Persistence;
using Microsoft.EntityFrameworkCore;
using DbLinkedChildType = Jellyfin.Database.Implementations.Entities.LinkedChildType;
using LinkedChildType = MediaBrowser.Controller.Entities.LinkedChildType;

namespace Jellyfin.Server.Implementations.Item;

/// <summary>
/// Carries what people did with an item to the record the same file gets after it moves.
/// A record's id follows its path, so a moved file is recognised by its kind, name and size.
/// </summary>
internal static class MovedItemData
{
    /// <summary>Marks user-data rows stored under a move key; they only exist while detached.</summary>
    public const string KeyPrefix = "moved:";

    /// <summary>
    /// Gets the key that stays the same when an item moves, or null when nothing reliable identifies it.
    /// </summary>
    /// <param name="type">The stored type name.</param>
    /// <param name="path">The item path.</param>
    /// <param name="size">The file size.</param>
    /// <param name="isFolder">Whether the item is a folder.</param>
    /// <param name="year">The production year.</param>
    /// <returns>The key or null.</returns>
    public static string? Key(string? type, string? path, long? size, bool isFolder, int? year)
    {
        var trimmed = path?.TrimEnd('/', '\\');
        var name = Path.GetFileName(trimmed);
        if (string.IsNullOrEmpty(type) || string.IsNullOrEmpty(name))
        {
            return null;
        }

        if (!isFolder)
        {
            return size > 0 ? string.Create(CultureInfo.InvariantCulture, $"{KeyPrefix}{type}:{size}:{name}") : null;
        }

        // "Season 1" and album names repeat between shows and artists, so their folder is part of the name.
        if (type == typeof(Season).FullName || type == typeof(MusicAlbum).FullName)
        {
            name = Path.GetFileName(Path.GetDirectoryName(trimmed)) + "/" + name;
        }
        else
        {
            // Remakes share a folder name; the year keeps one from inheriting the other's marks.
            name = string.Create(CultureInfo.InvariantCulture, $"{year}:{name}");
        }

        return $"{KeyPrefix}{type}:{name}";
    }

    /// <summary>Finds the live items that each of the keys could belong to.</summary>
    /// <param name="context">The database context.</param>
    /// <param name="wanted">The keys with what narrows the search.</param>
    /// <returns>The live item ids by key.</returns>
    public static Dictionary<string, List<Guid>> FindLive(JellyfinDbContext context, IReadOnlyCollection<Candidate> wanted)
    {
        var keys = wanted.Select(value => value.Key).ToHashSet(StringComparer.Ordinal);
        var types = wanted.Select(value => value.Type).Distinct().ToArray();
        var sizes = wanted.Where(value => !value.IsFolder).Select(value => value.Size).Distinct().ToArray();
        var folders = wanted.Any(value => value.IsFolder);
        return context.BaseItems.AsNoTracking()
            .Where(item => types.Contains(item.Type) && item.Path != null && ((folders && item.IsFolder) || sizes.Contains(item.Size)))
            .Select(item => new { item.Id, item.Type, item.Path, item.Size, item.IsFolder, item.ProductionYear })
            .AsEnumerable()
            .Select(item => (item.Id, Key: Key(item.Type, item.Path, item.Size, item.IsFolder, item.ProductionYear)))
            .Where(item => item.Key is not null && keys.Contains(item.Key))
            .GroupBy(item => item.Key!, item => item.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
    }

    /// <summary>
    /// Sets aside, before the records are deleted, what would otherwise be lost with them.
    /// </summary>
    /// <param name="context">The database context.</param>
    /// <param name="removedIds">The records about to be deleted.</param>
    /// <param name="now">The removal time.</param>
    /// <returns>The keys that now have something waiting.</returns>
    public static IReadOnlyList<Candidate> Park(JellyfinDbContext context, Guid[] removedIds, DateTime now)
    {
        var removed = context.BaseItems.AsNoTracking()
            .WhereOneOrMany(removedIds, item => item.Id)
            .Select(item => new { item.Id, item.Type, item.Path, item.Size, item.IsFolder, item.ProductionYear })
            .AsEnumerable()
            .Select(item => (item.Id, Key: Key(item.Type, item.Path, item.Size, item.IsFolder, item.ProductionYear), item.Type, item.Size, item.IsFolder))
            .Where(item => item.Key is not null)
            .GroupBy(item => item.Key!, StringComparer.Ordinal)
            // Two records leaving together under one key cannot be told apart afterwards.
            .Where(group => group.Count() == 1)
            .Select(group => group.First())
            .ToDictionary(item => item.Id, item => new Candidate(item.Key!, item.Type, item.Size, item.IsFolder));
        if (removed.Count == 0)
        {
            return [];
        }

        var userRows = context.UserData.AsNoTracking().WhereOneOrMany(removedIds, row => row.ItemId).ToList()
            .Where(row => removed.ContainsKey(row.ItemId))
            .GroupBy(row => (row.UserId, removed[row.ItemId].Key))
            .Select(group => (group.Key.UserId, MoveKey: group.Key.Key, Winner: group
                .OrderByDescending(row => row.LastPlayedDate)
                .ThenByDescending(row => row.PlayCount)
                .ThenByDescending(row => row.PlaybackPositionTicks)
                .First()))
            .ToList();

        // Alternate versions are rebuilt from the files by the scan; playlists and collections are not.
        var links = context.LinkedChildren.AsNoTracking()
            .WhereOneOrMany(removedIds, link => link.ChildId)
            .Where(link => link.ChildType == DbLinkedChildType.Manual || link.ChildType == DbLinkedChildType.Shortcut)
            .ToList()
            .Where(link => !removedIds.Contains(link.ParentId) && removed.ContainsKey(link.ChildId))
            .ToList();

        foreach (var (userId, moveKey, winner) in userRows)
        {
            context.UserData
                .Where(row => row.ItemId.Equals(BaseItemRepository.PlaceholderId) && row.UserId.Equals(userId) && row.CustomDataKey == moveKey)
                .ExecuteDelete();
            context.UserData.Add(new UserData
            {
                ItemId = BaseItemRepository.PlaceholderId,
                Item = null,
                UserId = userId,
                User = null,
                CustomDataKey = moveKey,
                RetentionDate = now,
                IsFavorite = winner.IsFavorite,
                LastPlayedDate = winner.LastPlayedDate,
                Likes = winner.Likes,
                PlaybackPositionTicks = winner.PlaybackPositionTicks,
                PlayCount = winner.PlayCount,
                Played = winner.Played,
                Rating = winner.Rating,
                SubtitleStreamIndex = winner.SubtitleStreamIndex == -1 ? -1 : null
            });
        }

        foreach (var link in links)
        {
            var moveKey = removed[link.ChildId].Key;
            context.DetachedLinkedChildren
                .Where(row => row.ParentId.Equals(link.ParentId) && row.SortOrder == link.SortOrder && row.MoveKey == moveKey)
                .ExecuteDelete();
            context.DetachedLinkedChildren.Add(new DetachedLinkedChild
            {
                ParentId = link.ParentId,
                SortOrder = link.SortOrder,
                MoveKey = moveKey,
                ChildType = link.ChildType,
                DateCreated = now
            });
        }

        var parked = userRows.Select(row => row.MoveKey).Concat(links.Select(link => removed[link.ChildId].Key)).ToHashSet(StringComparer.Ordinal);
        return removed.Values.Where(item => parked.Contains(item.Key)).Distinct().ToList();
    }

    /// <summary>Drops playlist entries still waiting for files that are now deleted on request.</summary>
    /// <param name="context">The database context.</param>
    /// <param name="removedIds">The records about to be deleted.</param>
    public static void Forget(JellyfinDbContext context, Guid[] removedIds)
    {
        var keys = context.BaseItems.AsNoTracking()
            .WhereOneOrMany(removedIds, item => item.Id)
            .Select(item => new { item.Type, item.Path, item.Size, item.IsFolder, item.ProductionYear })
            .AsEnumerable()
            .Select(item => Key(item.Type, item.Path, item.Size, item.IsFolder, item.ProductionYear))
            .OfType<string>()
            .ToArray();
        context.DetachedLinkedChildren.WhereOneOrMany(keys, row => row.MoveKey).ExecuteDelete();
    }

    /// <summary>Tells whether anything waits under a key, which is cheap to ask.</summary>
    /// <param name="context">The database context.</param>
    /// <param name="key">The move key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Whether user data or playlist entries wait.</returns>
    public static async Task<bool> IsWaitingAsync(JellyfinDbContext context, string key, CancellationToken cancellationToken)
        => await context.DetachedLinkedChildren.AnyAsync(row => row.MoveKey == key, cancellationToken).ConfigureAwait(false)
            || await context.UserData
                .AnyAsync(row => row.ItemId.Equals(BaseItemRepository.PlaceholderId) && row.CustomDataKey == key, cancellationToken)
                .ConfigureAwait(false);

    /// <summary>Puts the waiting playlist and collection entries of one key on an item.</summary>
    /// <param name="context">The database context, inside a transaction.</param>
    /// <param name="itemId">The item that receives the entries.</param>
    /// <param name="key">The item's move key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The playlists and collections that changed.</returns>
    public static async Task<RelinkedParent[]> RelinkAsync(JellyfinDbContext context, Guid itemId, string key, CancellationToken cancellationToken)
    {
        var waiting = await context.DetachedLinkedChildren.Where(row => row.MoveKey == key)
            .OrderBy(row => row.SortOrder)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var result = new List<RelinkedParent>();
        foreach (var group in waiting.GroupBy(row => row.ParentId))
        {
            var links = await context.LinkedChildren.Where(link => link.ParentId.Equals(group.Key))
                .OrderBy(link => link.SortOrder)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            if (links.Any(link => link.ChildId.Equals(itemId)))
            {
                continue;
            }

            var entries = links.Select(link => (link.ChildId, link.ChildType, link.SortOrder)).ToList();
            foreach (var row in group)
            {
                // Back to the position it held; entries that took it since move up.
                var at = entries.FindIndex(entry => entry.SortOrder >= row.SortOrder);
                at = at < 0 ? entries.Count : at;
                entries.Insert(at, (itemId, row.ChildType, row.SortOrder));
                for (var next = at + 1; next < entries.Count && entries[next].SortOrder <= entries[next - 1].SortOrder; next++)
                {
                    entries[next] = (entries[next].ChildId, entries[next].ChildType, entries[next - 1].SortOrder + 1);
                }
            }

            // The position is part of the key, so the rows are removed before the new list is written.
            context.LinkedChildren.RemoveRange(links);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            context.LinkedChildren.AddRange(entries.Select(entry => new LinkedChildEntity
            {
                ParentId = group.Key,
                ChildId = entry.ChildId,
                ChildType = entry.ChildType,
                SortOrder = entry.SortOrder
            }));
            result.Add(new RelinkedParent(group.Key, entries.Select(entry => (entry.ChildId, (LinkedChildType)entry.ChildType)).ToList()));
        }

        context.DetachedLinkedChildren.RemoveRange(waiting);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return result.ToArray();
    }

    /// <summary>A move key with what narrows the search for its item.</summary>
    /// <param name="Key">The move key.</param>
    /// <param name="Type">The stored type name.</param>
    /// <param name="Size">The file size.</param>
    /// <param name="IsFolder">Whether it is a folder.</param>
    public sealed record Candidate(string Key, string Type, long? Size, bool IsFolder);
}
