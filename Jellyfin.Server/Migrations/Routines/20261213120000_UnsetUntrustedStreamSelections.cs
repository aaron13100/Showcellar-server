// SlopTank modification notice: added or changed by SlopTank on 2026-12-13, 2026-12-24, 2026-12-27.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.ServerSetupApp;
using MediaBrowser.Controller;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Server.Migrations.Routines;

/// <summary>
/// Unsets saved audio and subtitle positions that may no longer name the track the user picked.
/// </summary>
/// <remarks>
/// A position is renumbered whenever a sidecar is added or removed. Saving a changed stream list now keeps the
/// position on its track, but what was saved before that cannot be followed back. A position is kept only when it
/// still names a stream of its kind and neither the media file nor any external stream file changed since the play
/// that saved it. Unset means the user's language preferences apply again.
/// </remarks>
/// <param name="dbContextFactory">The database context factory.</param>
/// <param name="appHost">Resolves stored virtual paths.</param>
/// <param name="logger">The startup logger.</param>
[JellyfinMigration("2026-12-13T12:00:00", nameof(UnsetUntrustedStreamSelections))]
[JellyfinMigrationBackup(JellyfinDb = true)]
public sealed class UnsetUntrustedStreamSelections(
    IDbContextFactory<JellyfinDbContext> dbContextFactory,
    IServerApplicationHost appHost,
    IStartupLogger<UnsetUntrustedStreamSelections> logger) : IAsyncMigrationRoutine
{
    /// <inheritdoc />
    public async Task PerformAsync(CancellationToken cancellationToken)
    {
        var context = await dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            // -1 is "subtitles off", which names no position and so stays right.
            var rows = await context.UserData
                .Where(e => e.AudioStreamIndex != null || e.SubtitleStreamIndex >= 0)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            var itemIds = rows.Select(e => e.ItemId).Distinct().ToArray();
            var streams = (await context.MediaStreamInfos
                    .AsNoTracking()
                    .Where(e => itemIds.Contains(e.ItemId))
                    .Select(e => new { e.ItemId, e.StreamIndex, e.StreamType, e.IsExternal, e.Path })
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false))
                .ToLookup(e => e.ItemId);
            var mediaPaths = await context.BaseItems
                .AsNoTracking()
                .Where(e => itemIds.Contains(e.Id))
                .ToDictionaryAsync(e => e.Id, e => e.Path, cancellationToken)
                .ConfigureAwait(false);

            var changedAt = new Dictionary<Guid, DateTime>();
            var unset = 0;
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!changedAt.TryGetValue(row.ItemId, out var changed))
                {
                    changed = NewestChange(streams[row.ItemId].Where(e => e.IsExternal).Select(e => e.Path).Append(mediaPaths.GetValueOrDefault(row.ItemId)));
                    changedAt.Add(row.ItemId, changed);
                }

                var filesUnchanged = row.LastPlayedDate >= changed;
                bool StillNames(int index, MediaStreamTypeEntity type)
                    => filesUnchanged && streams[row.ItemId].Any(e => e.StreamIndex == index && e.StreamType == type);

                if (row.AudioStreamIndex is { } audio && !StillNames(audio, MediaStreamTypeEntity.Audio))
                {
                    row.AudioStreamIndex = null;
                    unset++;
                }

                if (row.SubtitleStreamIndex is { } subtitle && subtitle >= 0 && !StillNames(subtitle, MediaStreamTypeEntity.Subtitle))
                {
                    row.SubtitleStreamIndex = null;
                    unset++;
                }
            }

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Unset {Unset} saved stream positions that may name another track, out of {Rows} user data rows with a position", unset, rows.Count);
        }
    }

    // A file that cannot be read reports a date in 1601, so an unmounted library does not unset anything on its own.
    private DateTime NewestChange(IEnumerable<string?> storedPaths)
    {
        var newest = DateTime.MinValue;
        foreach (var storedPath in storedPaths)
        {
            if (string.IsNullOrEmpty(storedPath))
            {
                continue;
            }

            var path = appHost.ExpandVirtualPath(storedPath);
            var written = File.GetLastWriteTimeUtc(path);
            var created = File.GetCreationTimeUtc(path);
            var later = written > created ? written : created;
            newest = later > newest ? later : newest;
        }

        return newest;
    }
}
