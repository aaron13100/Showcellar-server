// SlopTank modification notice: added or changed by SlopTank on 2026-12-27.
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Providers.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Jellyfin.Server;

/// <summary>
/// Runs SQLite WAL checkpoints after the host has successfully started.
/// </summary>
/// <param name="databaseProvider">The active database provider.</param>
/// <param name="contextFactory">The configured database context factory.</param>
/// <param name="applicationLifetime">The host startup signal.</param>
internal sealed class SqliteWalCheckpointService(
    IJellyfinDatabaseProvider databaseProvider,
    IDbContextFactory<JellyfinDbContext> contextFactory,
    IHostApplicationLifetime applicationLifetime) : BackgroundService
{
    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (databaseProvider is not SqliteDatabaseProvider sqliteProvider)
        {
            return;
        }

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (applicationLifetime.ApplicationStarted.Register(() => started.SetResult()))
        {
            await started.Task.WaitAsync(stoppingToken).ConfigureAwait(false);
        }

        await sqliteProvider.RunPassiveWalCheckpointsAsync(contextFactory, stoppingToken).ConfigureAwait(false);
    }
}
