// SlopTank modification notice: added or changed by SlopTank on 2026-09-07, 2026-09-08, 2026-09-09, 2026-10-14, 2026-10-31, 2026-11-15, 2026-12-24.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.System;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Controller.Health;

/// <summary>
/// Evaluates cheap subsystem probes without starting processes or scanning media.
/// </summary>
public sealed class DeepHealthService : IDeepHealthService
{
    /// <summary>
    /// A transcode that has reported no progress for this long is stalled.
    /// Five minutes avoids treating cold external-volume startup as a failure.
    /// </summary>
    public static readonly TimeSpan TranscodeStallThreshold = TimeSpan.FromMinutes(5);

    private readonly IDeepHealthProbe _probe;
    private readonly ILogger<DeepHealthService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="DeepHealthService"/> class.
    /// </summary>
    /// <param name="probe">The narrow production probe boundary.</param>
    public DeepHealthService(IDeepHealthProbe probe)
        : this(probe, new ConsoleErrorLogger())
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DeepHealthService"/> class.
    /// </summary>
    /// <param name="probe">The narrow production probe boundary.</param>
    /// <param name="logger">Logger for internal probe failures.</param>
    public DeepHealthService(IDeepHealthProbe probe, ILogger<DeepHealthService> logger)
    {
        _probe = probe;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<DeepHealthReport> CheckAsync(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var databaseCheck = await CheckDatabaseAsync(cancellationToken).ConfigureAwait(false);
        var rootChecks = CheckLibraryRoots();
        var checks = new List<DeepHealthCheck>(rootChecks.Count + 4)
        {
            databaseCheck,
            rootChecks[0],
            CheckFfmpeg(),
            CheckTranscodeProgress(now)
        };
        checks.AddRange(rootChecks.Skip(1));
        checks.Add(CheckRemoteAccess());

        return new DeepHealthReport
        {
            SchemaVersion = 1,
            CheckedAtUtc = now,
            State = AggregateState(checks),
            Checks = checks
        };
    }

    private async Task<DeepHealthCheck> CheckDatabaseAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _probe.QueryDatabaseAsync(cancellationToken).ConfigureAwait(false);
            return Result("database", "ok", "ok");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogFailure(exception, "database");
            return Result("database", "unavailable", "internal_error");
        }
    }

    private IReadOnlyList<DeepHealthCheck> CheckLibraryRoots()
    {
        IReadOnlyList<string> roots;
        try
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            roots = _probe.GetLibraryRoots()
                .Where(path => !string.IsNullOrWhiteSpace(path) && seen.Add(path))
                .ToArray();
        }
        catch (Exception exception)
        {
            LogFailure(exception, "library_roots");
            return [Result("library_roots", "unknown", "internal_error")];
        }

        var observations = new List<DeepHealthCheck>(roots.Count + 1);
        for (var index = 0; index < roots.Count; index++)
        {
            observations.Add(CheckLibraryRoot(roots[index], index + 1));
        }

        var affected = observations.Count(check => check.State != "ok");
        var hasUnexpectedFailure = observations.Any(check => check.State == "unknown");
        var summary = hasUnexpectedFailure
            ? Result("library_roots", "unknown", "internal_error", roots.Count, affected)
            : affected == 0
                ? Result("library_roots", "ok", "ok", roots.Count, 0)
                : Result("library_roots", "degraded", "unreachable", roots.Count, affected);
        observations.Insert(0, summary);
        return observations;
    }

    private DeepHealthCheck CheckLibraryRoot(string path, int slot)
    {
        try
        {
            // A single MoveNext checks access and lets an empty readable root pass.
            using var entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
            _ = entries.MoveNext();
            return Result("library_root_readability", "ok", "ok", libraryRootSlot: slot);
        }
        catch (IOException exception)
        {
            LogFailure(exception, "library_root_readability", slot);
            return Result("library_root_readability", "degraded", "unreachable", libraryRootSlot: slot);
        }
        catch (UnauthorizedAccessException exception)
        {
            LogFailure(exception, "library_root_readability", slot);
            return Result("library_root_readability", "degraded", "unreachable", libraryRootSlot: slot);
        }
        catch (SecurityException exception)
        {
            LogFailure(exception, "library_root_readability", slot);
            return Result("library_root_readability", "degraded", "unreachable", libraryRootSlot: slot);
        }
        catch (Exception exception)
        {
            LogFailure(exception, "library_root_readability", slot);
            return Result("library_root_readability", "unknown", "internal_error", libraryRootSlot: slot);
        }
    }

    private DeepHealthCheck CheckFfmpeg()
    {
        try
        {
            var path = _probe.GetFfmpegPath();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return Result("ffmpeg", "degraded", "unreachable");
            }

            if (!OperatingSystem.IsWindows())
            {
                var mode = File.GetUnixFileMode(path);
                const UnixFileMode executable = UnixFileMode.UserExecute
                                                | UnixFileMode.GroupExecute
                                                | UnixFileMode.OtherExecute;
                if ((mode & executable) == 0)
                {
                    return Result("ffmpeg", "degraded", "not_executable");
                }
            }

            return Result("ffmpeg", "ok", "ok");
        }
        catch (IOException exception)
        {
            LogFailure(exception, "ffmpeg");
            return Result("ffmpeg", "degraded", "unreachable");
        }
        catch (UnauthorizedAccessException exception)
        {
            LogFailure(exception, "ffmpeg");
            return Result("ffmpeg", "degraded", "not_executable");
        }
        catch (Exception exception)
        {
            LogFailure(exception, "ffmpeg");
            return Result("ffmpeg", "unknown", "internal_error");
        }
    }

    private DeepHealthCheck CheckTranscodeProgress(DateTime now)
    {
        try
        {
            return _probe.HasStalledTranscode(now - TranscodeStallThreshold)
                ? Result("transcode_progress", "degraded", "stalled")
                : Result("transcode_progress", "ok", "ok");
        }
        catch (Exception exception)
        {
            LogFailure(exception, "transcode_progress");
            return Result("transcode_progress", "unknown", "internal_error");
        }
    }

    private DeepHealthCheck CheckRemoteAccess()
    {
        try
        {
            return _probe.GetRemoteAccessEnabled() switch
            {
                true => Result("remote_playback_path", "ok", "remote_access_enabled"),
                false => Result("remote_playback_path", "degraded", "remote_access_disabled"),
                null => Result("remote_playback_path", "unknown", "probe_unavailable")
            };
        }
        catch (Exception exception)
        {
            LogFailure(exception, "remote_playback_path");
            return Result("remote_playback_path", "unknown", "internal_error");
        }
    }

    private void LogFailure(Exception exception, string probe, int? libraryRootSlot = null)
    {
        if (libraryRootSlot.HasValue)
        {
            _logger.LogError(
                exception,
                "Deep health probe {Probe} failed for library root slot {LibraryRootSlot}",
                probe,
                libraryRootSlot.Value);
            return;
        }

        _logger.LogError(exception, "Deep health probe {Probe} failed", probe);
    }

    private static DeepHealthCheck Result(
        string name,
        string state,
        string code,
        int? observedCount = null,
        int? affectedCount = null,
        int? libraryRootSlot = null)
        => new()
        {
            Name = name,
            State = state,
            Code = code,
            ObservedCount = observedCount,
            AffectedCount = affectedCount,
            LibraryRootSlot = libraryRootSlot
        };

    private static string AggregateState(IEnumerable<DeepHealthCheck> checks)
    {
        var states = checks.Select(check => check.State).ToHashSet(StringComparer.Ordinal);
        if (states.Contains("unavailable"))
        {
            return "unavailable";
        }

        if (states.Contains("degraded"))
        {
            return "degraded";
        }

        return states.Contains("unknown") ? "unknown" : "ok";
    }

    private sealed class ConsoleErrorLogger : ILogger<DeepHealthService>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            Console.Error.WriteLine(formatter(state, exception));
            if (exception is not null)
            {
                Console.Error.WriteLine(exception);
            }
        }
    }
}
