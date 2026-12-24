// SlopTank modification notice: added or changed by SlopTank on 2026-09-07, 2026-09-09, 2026-09-14, 2026-10-14, 2026-10-31, 2026-11-15, 2026-12-24, 2026-12-25.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Health;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Session;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Server.Implementations.Health;

/// <summary>
/// Connects the bounded evaluator to the server's existing tracked state.
/// </summary>
public sealed class SystemDeepHealthProbe : IDeepHealthProbe
{
    private readonly IDbContextFactory<JellyfinDbContext> _database;
    private readonly ILibraryManager _libraryManager;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly ISessionManager _sessionManager;
    private readonly IServerConfigurationManager? _configurationManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemDeepHealthProbe"/> class.
    /// </summary>
    /// <param name="database">Factory for the configured application database.</param>
    /// <param name="libraryManager">Configured library metadata source.</param>
    /// <param name="mediaEncoder">Configured media encoder.</param>
    /// <param name="sessionManager">Tracked session and transcode state.</param>
    public SystemDeepHealthProbe(
        IDbContextFactory<JellyfinDbContext> database,
        ILibraryManager libraryManager,
        IMediaEncoder mediaEncoder,
        ISessionManager sessionManager)
    {
        _database = database;
        _libraryManager = libraryManager;
        _mediaEncoder = mediaEncoder;
        _sessionManager = sessionManager;
        _configurationManager = null;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemDeepHealthProbe"/> class with remote-access configuration.
    /// </summary>
    /// <param name="database">Factory for the configured application database.</param>
    /// <param name="libraryManager">Configured library metadata source.</param>
    /// <param name="mediaEncoder">Configured media encoder.</param>
    /// <param name="sessionManager">Tracked session and transcode state.</param>
    /// <param name="configurationManager">Configured server settings.</param>
    public SystemDeepHealthProbe(
        IDbContextFactory<JellyfinDbContext> database,
        ILibraryManager libraryManager,
        IMediaEncoder mediaEncoder,
        ISessionManager sessionManager,
        IServerConfigurationManager configurationManager)
        : this(database, libraryManager, mediaEncoder, sessionManager)
    {
        _configurationManager = configurationManager;
    }

    /// <inheritdoc />
    public async ValueTask QueryDatabaseAsync(CancellationToken cancellationToken)
    {
        var context = await _database.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            _ = await context.Users
                .AsNoTracking()
                .Select(user => user.Id)
                .Take(1)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GetLibraryRoots()
        => _libraryManager.GetVirtualFolders()
            .SelectMany(folder => folder.Locations)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .ToArray();

    /// <inheritdoc />
    public string GetFfmpegPath()
    {
        var encoderPath = _mediaEncoder.EncoderPath;
        if (string.IsNullOrWhiteSpace(encoderPath))
        {
            return encoderPath ?? string.Empty;
        }

        var context = FfmpegExecutableSearchContext.Capture();
        return FfmpegExecutableResolver.Resolve(encoderPath, context) ?? string.Empty;
    }

    /// <inheritdoc />
    public bool HasStalledTranscode(DateTime thresholdUtc)
        => _sessionManager.HasTranscodeAtZeroProgressSince(thresholdUtc);

    /// <inheritdoc />
    public bool? GetRemoteAccessEnabled()
        => _configurationManager?.GetNetworkConfiguration().EnableRemoteAccess;

    internal readonly record struct FfmpegUnixIdentity(
        uint RealUserId,
        uint EffectiveUserId,
        uint RealGroupId,
        uint EffectiveGroupId);

    internal readonly record struct FfmpegExecutableSearchContext(
        bool IsWindows,
        string? ApplicationDirectory,
        string CurrentDirectory,
        string? Path,
        string? SystemDirectory,
        string? WindowsDirectory,
        FfmpegUnixIdentity? UnixIdentity)
    {
        internal static FfmpegExecutableSearchContext Capture()
        {
            var currentDirectory = Directory.GetCurrentDirectory();
            var processPath = Environment.ProcessPath;
            var applicationDirectory = string.IsNullOrEmpty(processPath)
                ? null
                : System.IO.Path.GetDirectoryName(processPath);
            var path = Environment.GetEnvironmentVariable("PATH");
            var isWindows = OperatingSystem.IsWindows();
            if (isWindows)
            {
                return new FfmpegExecutableSearchContext(
                    true,
                    applicationDirectory,
                    currentDirectory,
                    path,
                    Environment.SystemDirectory,
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    null);
            }

            return new FfmpegExecutableSearchContext(
                false,
                applicationDirectory,
                currentDirectory,
                path,
                null,
                null,
                FfmpegExecutableResolver.GetCurrentUnixIdentity());
        }
    }

    internal static class FfmpegExecutableResolver
    {
        private const int ExecuteAccess = 1;

        internal static string? Resolve(string? value, FfmpegExecutableSearchContext context)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return value;
            }

            return context.IsWindows
                ? ResolveWindows(value, context)
                : ResolveUnix(value, context);
        }

        internal static FfmpegUnixIdentity GetCurrentUnixIdentity()
            => new(GetUserId(), GetEffectiveUserId(), GetGroupId(), GetEffectiveGroupId());

        internal static bool IsWindowsDirectPath(string value)
            => System.IO.Path.IsPathRooted(value)
                || value.Contains('/', StringComparison.Ordinal)
                || value.Contains('\\', StringComparison.Ordinal)
                || IsWindowsDriveRelativePath(value);

        internal static bool IsWindowsDriveRelativePath(string value)
            => value.Length >= 2
                && ((value[0] >= 'A' && value[0] <= 'Z') || (value[0] >= 'a' && value[0] <= 'z'))
                && value[1] == ':'
                && (value.Length == 2 || (value[2] != '/' && value[2] != '\\'));

        internal static string GetWindowsSearchName(string value)
        {
            if (IsWindowsDirectPath(value)
                || value.EndsWith('.')
                || System.IO.Path.HasExtension(value))
            {
                return value;
            }

            return value + ".exe";
        }

        internal static IEnumerable<string> GetNonEmptyPathEntries(string? path, char separator)
            => string.IsNullOrEmpty(path)
                ? Array.Empty<string>()
                : path.Split(separator).Where(entry => entry.Length > 0);

        internal static string NormalizeWindowsCandidate(string directory, string value, string currentDirectory)
        {
            string combined;
            if (IsWindowsDriveRelativePath(directory))
            {
                var separator = directory.Length == 2 || directory.EndsWith('/') || directory.EndsWith('\\')
                    ? string.Empty
                    : "\\";
                combined = directory + separator + value;
            }
            else
            {
                combined = System.IO.Path.Combine(directory, value);
            }

            return IsWindowsDriveRelativePath(combined)
                ? combined
                : System.IO.Path.GetFullPath(combined, currentDirectory);
        }

        private static string ResolveUnix(string value, FfmpegExecutableSearchContext context)
        {
            if (System.IO.Path.IsPathRooted(value))
            {
                return value;
            }

            var applicationCandidate = string.IsNullOrEmpty(context.ApplicationDirectory)
                ? null
                : NormalizeCandidate(context.ApplicationDirectory, value, context.CurrentDirectory);

            if (applicationCandidate is not null && File.Exists(applicationCandidate))
            {
                return applicationCandidate;
            }

            var currentCandidate = NormalizeCandidate(context.CurrentDirectory, value, context.CurrentDirectory);
            if (File.Exists(currentCandidate))
            {
                return currentCandidate;
            }

            EnsureMatchingUnixIdentity(context.UnixIdentity);
            foreach (var directory in GetNonEmptyPathEntries(context.Path, context.IsWindows ? ';' : ':'))
            {
                var candidate = NormalizeCandidate(directory, value, context.CurrentDirectory);
                if (File.Exists(candidate) && HasExecuteAccess(candidate))
                {
                    return candidate;
                }
            }

            return currentCandidate;
        }

        private static string ResolveWindows(string value, FfmpegExecutableSearchContext context)
        {
            if (IsWindowsDirectPath(value))
            {
                return IsWindowsDriveRelativePath(value)
                    ? value
                    : System.IO.Path.GetFullPath(value, context.CurrentDirectory);
            }

            var fileName = GetWindowsSearchName(value);
            foreach (var directory in GetWindowsSearchDirectories(context))
            {
                var candidate = NormalizeWindowsCandidate(directory, fileName, context.CurrentDirectory);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return NormalizeWindowsCandidate(context.CurrentDirectory, fileName, context.CurrentDirectory);
        }

        private static IEnumerable<string> GetWindowsSearchDirectories(FfmpegExecutableSearchContext context)
        {
            if (!string.IsNullOrEmpty(context.ApplicationDirectory))
            {
                yield return context.ApplicationDirectory;
            }

            yield return context.CurrentDirectory;

            if (!string.IsNullOrEmpty(context.SystemDirectory))
            {
                yield return context.SystemDirectory;
            }

            if (!string.IsNullOrEmpty(context.WindowsDirectory))
            {
                yield return System.IO.Path.Combine(context.WindowsDirectory, "System");
                yield return context.WindowsDirectory;
            }

            foreach (var directory in GetNonEmptyPathEntries(context.Path, context.IsWindows ? ';' : ':'))
            {
                yield return directory;
            }
        }

        private static string NormalizeCandidate(string directory, string value, string currentDirectory)
            => System.IO.Path.GetFullPath(System.IO.Path.Combine(directory, value), currentDirectory);

        private static void EnsureMatchingUnixIdentity(FfmpegUnixIdentity? identity)
        {
            if (identity is not { } current
                || current.RealUserId != current.EffectiveUserId
                || current.RealGroupId != current.EffectiveGroupId)
            {
                throw new InvalidOperationException(
                    "FFmpeg PATH resolution requires matching real and effective Unix identities.");
            }
        }

        private static bool HasExecuteAccess(string path)
            => Access(path, ExecuteAccess) == 0;

        [DllImport("libc", EntryPoint = "access", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int Access(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
            int mode);

        [DllImport("libc", EntryPoint = "getuid")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint GetUserId();

        [DllImport("libc", EntryPoint = "geteuid")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint GetEffectiveUserId();

        [DllImport("libc", EntryPoint = "getgid")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint GetGroupId();

        [DllImport("libc", EntryPoint = "getegid")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint GetEffectiveGroupId();
    }
}
