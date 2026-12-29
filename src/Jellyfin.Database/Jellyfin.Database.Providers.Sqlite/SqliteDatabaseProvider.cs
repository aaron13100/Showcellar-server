// SlopTank modification notice: added or changed by SlopTank on 2026-09-24, 2026-10-06, 2026-10-14, 2026-10-31, 2026-11-04, 2026-11-15, 2026-12-05, 2026-12-24, 2026-12-27.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.DbConfiguration;
using MediaBrowser.Common.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Database.Providers.Sqlite;

/// <summary>
/// Configures jellyfin to use an SQLite database.
/// </summary>
[JellyfinDatabaseProviderKey("Jellyfin-SQLite")]
public sealed class SqliteDatabaseProvider : IJellyfinDatabaseProvider
{
    private const string BackupFolderName = "SQLiteBackups";
    private readonly IApplicationPaths _applicationPaths;
    private readonly ILogger<SqliteDatabaseProvider> _logger;
    private string? _databasePath;
    private PragmaConnectionInterceptor? _pragmaConnectionInterceptor;

    /// <summary>
    /// Initializes a new instance of the <see cref="SqliteDatabaseProvider"/> class.
    /// </summary>
    /// <param name="applicationPaths">Service to construct the fallback when the old data path configuration is used.</param>
    /// <param name="logger">A logger.</param>
    public SqliteDatabaseProvider(IApplicationPaths applicationPaths, ILogger<SqliteDatabaseProvider> logger)
    {
        _applicationPaths = applicationPaths;
        _logger = logger;
    }

    /// <inheritdoc/>
    public IDbContextFactory<JellyfinDbContext>? DbContextFactory { get; set; }

    /// <summary>
    /// Clears a migration lock left by an interrupted server, before any startup migrations run.
    /// </summary>
    /// <remarks>The caller must exclusively own the data directory for the server's entire lifetime.</remarks>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task representing the recovery.</returns>
    public async Task ClearAbandonedMigrationLockAsync(CancellationToken cancellationToken)
    {
        var databasePath = GetDatabasePath();
        if (!File.Exists(databasePath))
        {
            return;
        }

        // ReadWrite refuses to create a database. A fresh profile is initialized by the normal migration service.
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString();
        var connection = new SqliteConnection(connectionString);
        await using var connectionLifetime = connection.ConfigureAwait(false);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandLifetime = command.ConfigureAwait(false);
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsLock';";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0)
        {
            return;
        }

        command.CommandText = "DELETE FROM \"__EFMigrationsLock\";";
        var removed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (removed > 0)
        {
            _logger.LogWarning("Cleared {LockCount} abandoned EF migration lock(s) from {DatabasePath} while exclusively owning the server data directory", removed, databasePath);
        }
    }

    /// <inheritdoc/>
    public void Initialise(DbContextOptionsBuilder options, DatabaseConfigurationOptions databaseConfiguration)
    {
        static T? GetOption<T>(ICollection<CustomDatabaseOption>? options, string key, Func<string, T> converter, Func<T>? defaultValue = null)
        {
            if (options is null)
            {
                return defaultValue is not null ? defaultValue() : default;
            }

            var value = options.FirstOrDefault(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (value is null)
            {
                return defaultValue is not null ? defaultValue() : default;
            }

            return converter(value.Value);
        }

        var customOptions = databaseConfiguration.CustomProviderOptions?.Options;

        var sqliteConnectionBuilder = new SqliteConnectionStringBuilder
        {
            DataSource = GetOption(customOptions, "path", e => e, () => Path.Combine(_applicationPaths.DataPath, "jellyfin.db")),
            Cache = GetOption(customOptions, "cache", Enum.Parse<SqliteCacheMode>, () => SqliteCacheMode.Default),
            Pooling = GetOption(customOptions, "pooling", e => e.Equals(bool.TrueString, StringComparison.OrdinalIgnoreCase), () => true),
            DefaultTimeout = GetOption(customOptions, "command-timeout", int.Parse, () => 60)
        };

        _databasePath = Path.GetFullPath(sqliteConnectionBuilder.DataSource!);

        var connectionString = sqliteConnectionBuilder.ToString();

        // Log SQLite connection parameters
        _logger.LogInformation("SQLite connection string: {ConnectionString}", connectionString);

        var pragmaConnectionInterceptor = new PragmaConnectionInterceptor(
            _logger,
            GetOption<int?>(customOptions, "cacheSize", e => int.Parse(e, CultureInfo.InvariantCulture)),
            GetOption(customOptions, "lockingmode", e => e, () => "NORMAL")!,
            GetOption(customOptions, "journalsizelimit", int.Parse, () => 134_217_728),
            GetOption(customOptions, "tempstoremode", int.Parse, () => 2),
            GetOption(customOptions, "syncmode", int.Parse, () => 1),
            customOptions?.Where(e => e.Key.StartsWith("#PRAGMA:", StringComparison.OrdinalIgnoreCase)).ToDictionary(e => e.Key["#PRAGMA:".Length..], e => e.Value) ?? []);
        _pragmaConnectionInterceptor = pragmaConnectionInterceptor;

        options
            .UseSqlite(
                connectionString,
                sqLiteOptions => sqLiteOptions.MigrationsAssembly(GetType().Assembly))
            // TODO: Remove when https://github.com/dotnet/efcore/pull/35873 is merged & released
            .ConfigureWarnings(warnings =>
                warnings.Ignore(RelationalEventId.NonTransactionalMigrationOperationWarning)
                    .Ignore(RelationalEventId.MultipleCollectionIncludeWarning))
            .AddInterceptors(
                pragmaConnectionInterceptor,
                new SqlitePooledHandleGuardInterceptor(_logger));

        var enableSensitiveDataLogging = GetOption(customOptions, "EnableSensitiveDataLogging", e => e.Equals(bool.TrueString, StringComparison.OrdinalIgnoreCase), () => false);
        if (enableSensitiveDataLogging)
        {
            options.EnableSensitiveDataLogging(enableSensitiveDataLogging);
            _logger.LogInformation("EnableSensitiveDataLogging is enabled on SQLite connection");
        }
    }

    /// <summary>
    /// Checkpoints the write-ahead log on its own connection for the running host.
    /// </summary>
    /// <param name="contextFactory">The configured database context factory.</param>
    /// <param name="stoppingToken">A token that ends checkpointing when the host stops.</param>
    /// <returns>A task representing the lifetime of the checkpointer.</returns>
    public async Task RunPassiveWalCheckpointsAsync(IDbContextFactory<JellyfinDbContext> contextFactory, CancellationToken stoppingToken)
    {
        if (_pragmaConnectionInterceptor is not { SupportsBackgroundCheckpointing: true } pragmaInterceptor)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        do
        {
            try
            {
                await CheckpointUntilStoppedAsync(contextFactory, pragmaInterceptor, timer, stoppingToken).ConfigureAwait(false);
                return;
            }
            catch (SqliteException ex)
            {
                _logger.LogWarning(ex, "SQLite background WAL checkpoint failed. New SQLite checkouts will use automatic checkpoints until the next attempt");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private static async Task CheckpointUntilStoppedAsync(
        IDbContextFactory<JellyfinDbContext> contextFactory,
        PragmaConnectionInterceptor pragmaInterceptor,
        PeriodicTimer timer,
        CancellationToken stoppingToken)
    {
        var context = await contextFactory.CreateDbContextAsync(stoppingToken).ConfigureAwait(false);
        await using var contextLifetime = context.ConfigureAwait(false);
        await context.Database.OpenConnectionAsync(stoppingToken).ConfigureAwait(false);
        var command = context.Database.GetDbConnection().CreateCommand();
        await using var commandLifetime = command.ConfigureAwait(false);

        command.CommandText = "PRAGMA main.journal_mode;";
        if (!string.Equals(await command.ExecuteScalarAsync(stoppingToken).ConfigureAwait(false) as string, "wal", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        command.CommandText = "PRAGMA main.locking_mode;";
        if (!string.Equals(await command.ExecuteScalarAsync(stoppingToken).ConfigureAwait(false) as string, "normal", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // Take over only after a configured connection can run a checkpoint.
        // PASSIVE leaves frames needed by current readers for a later tick.
        command.CommandText = "PRAGMA main.wal_checkpoint(PASSIVE);";
        await command.ExecuteNonQueryAsync(stoppingToken).ConfigureAwait(false);
        pragmaInterceptor.SetBackgroundCheckpointing(true);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await command.ExecuteNonQueryAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        finally
        {
            pragmaInterceptor.SetBackgroundCheckpointing(false);
        }
    }

    /// <inheritdoc/>
    public async Task RunScheduledOptimisation(CancellationToken cancellationToken)
    {
        var context = await DbContextFactory!.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            // VACUUM is deliberately not run: it rewrites the whole file under the exclusive write lock, which took
            // 8 to 36 minutes on busy nights while every other write waited out the 60 second busy timeout and
            // failed with "database is locked". Freed pages are reused by later writes; the file just stops shrinking.
            await context.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE)", cancellationToken).ConfigureAwait(false);
            await context.Database.ExecuteSqlRawAsync("PRAGMA optimize", cancellationToken).ConfigureAwait(false);
            await context.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE)", cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("jellyfin.db checkpointed and optimized successfully");
        }
    }

    /// <inheritdoc/>
    public void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.SetDefaultDateTimeKind(DateTimeKind.Utc);
    }

    /// <inheritdoc/>
    public async Task RunShutdownTask(CancellationToken cancellationToken)
    {
        if (DbContextFactory is null)
        {
            return;
        }

        // Run before disposing the application
        var context = await DbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            await context.Database.ExecuteSqlRawAsync("PRAGMA optimize", cancellationToken).ConfigureAwait(false);
        }

        SqliteConnection.ClearAllPools();
    }

    /// <inheritdoc/>
    public void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Conventions.Add(_ => new DoNotUseReturningClauseConvention());
    }

    /// <inheritdoc />
    public Task<string> MigrationBackupFast(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var key = DateTime.UtcNow.ToString("yyyyMMddHHmmssfffffff", CultureInfo.InvariantCulture);
        var path = GetDatabasePath();
        var backupDirectory = GetBackupDirectory(path);
        Directory.CreateDirectory(backupDirectory);

        var backupFile = GetBackupPath(backupDirectory, key);
        ValidatedSqliteFileTransfer.WriteSnapshot(path, backupFile, cancellationToken);
        return Task.FromResult(key);
    }

    /// <inheritdoc />
    public Task RestoreBackupFast(string key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var path = GetDatabasePath();
        var backupFile = GetBackupPath(GetBackupDirectory(path), key);

        if (!File.Exists(backupFile))
        {
            _logger.LogCritical("Tried to restore a backup that does not exist: {Key}", key);
            throw new FileNotFoundException("The SQLite migration backup does not exist.", backupFile);
        }

        ValidatedSqliteFileTransfer.RestoreOver(backupFile, path, cancellationToken);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeleteBackup(string key)
    {
        var path = GetDatabasePath();
        var backupFile = GetBackupPath(GetBackupDirectory(path), key);

        if (!File.Exists(backupFile))
        {
            _logger.LogCritical("Tried to delete a backup that does not exist: {Key}", key);
            return Task.CompletedTask;
        }

        File.Delete(backupFile);
        return Task.CompletedTask;
    }

    private static string GetBackupDirectory(string databasePath)
    {
        var directory = Path.GetDirectoryName(databasePath)
            ?? throw new InvalidOperationException("The SQLite database path has no parent directory.");
        return Path.Combine(directory, BackupFolderName);
    }

    private static string GetBackupPath(string backupDirectory, string key)
    {
        if (string.IsNullOrWhiteSpace(key)
            || key.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || key.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || key.Contains(Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException("The SQLite backup key is not a valid file name.", nameof(key));
        }

        return Path.Combine(backupDirectory, $"{key}_jellyfin.db");
    }

    private string GetDatabasePath()
        => _databasePath ?? Path.GetFullPath(Path.Combine(_applicationPaths.DataPath, "jellyfin.db"));

    /// <inheritdoc/>
    public async Task PurgeDatabase(JellyfinDbContext dbContext, IEnumerable<string>? tableNames)
    {
        ArgumentNullException.ThrowIfNull(tableNames);

        var deleteQueries = new List<string>();
        foreach (var tableName in tableNames)
        {
            deleteQueries.Add($"DELETE FROM \"{tableName}\";");
        }

        var deleteAllQuery =
        $"""
        PRAGMA foreign_keys = OFF;
        {string.Join('\n', deleteQueries)}
        PRAGMA foreign_keys = ON;
        """;

        await dbContext.Database.ExecuteSqlRawAsync(deleteAllQuery).ConfigureAwait(false);
    }
}
