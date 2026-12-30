// SlopTank modification notice: added or changed by SlopTank on 2026-12-20, 2026-12-23, 2026-12-24, 2026-12-27.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Server;

/// <summary>
/// Asks the server to stop once the app that started it has gone away.
/// </summary>
/// <remarks>
/// The SlopTank Mac launcher starts the server as its child. A force-quit launcher cannot stop that child, and the
/// orphaned server would keep the data folder lock, so the next launch could not start its own server. The launcher
/// therefore sets <see cref="EnvironmentKey"/> to "1" on every server it starts. The program runs this service only
/// then (see <see cref="IsRequested"/>), from before the first library upgrade step. On macOS, it records the parent
/// process id when it starts and requests a stop as soon as that id changes, because an orphan is adopted by launchd
/// (process id 1). On Windows, the launcher holds standard input open and the service requests a stop at end of input.
/// A server started by launchd, such as the production one, never has the variable, so this service does not run there.
/// </remarks>
public sealed partial class ParentLifelineService : BackgroundService
{
    /// <summary>
    /// Name of the environment variable the launcher sets to "1" to switch this service on.
    /// </summary>
    public const string EnvironmentKey = "SLOPTANK_EXIT_WITH_PARENT";

    /// <summary>
    /// The process id launchd has; a process whose parent has exited is re-parented to it.
    /// </summary>
    private const int InitProcessId = 1;

    private static readonly TimeSpan _defaultPollInterval = TimeSpan.FromSeconds(2);

    private readonly ILogger<ParentLifelineService> _logger;
    private readonly Action _requestStop;
    private readonly Func<int> _parentProcessId;
    private readonly TimeSpan _pollInterval;

    /// <summary>
    /// Initializes a new instance of the <see cref="ParentLifelineService"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="requestStop">Asks the server to stop; called when the parent is gone.</param>
    public ParentLifelineService(ILogger<ParentLifelineService> logger, Action requestStop)
        : this(logger, requestStop, GetParentProcessId, _defaultPollInterval)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ParentLifelineService"/> class with its own parent lookup and poll interval.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="requestStop">Asks the server to stop; called when the parent is gone.</param>
    /// <param name="parentProcessId">Returns the current parent process id of this process.</param>
    /// <param name="pollInterval">How often the parent is checked.</param>
    internal ParentLifelineService(
        ILogger<ParentLifelineService> logger,
        Action requestStop,
        Func<int> parentProcessId,
        TimeSpan pollInterval)
    {
        _logger = logger;
        _requestStop = requestStop;
        _parentProcessId = parentProcessId;
        _pollInterval = pollInterval;
    }

    /// <summary>
    /// Whether the server was started by an app that wants it to exit with that app.
    /// </summary>
    /// <param name="configuration">The application configuration, which includes the process environment.</param>
    /// <returns><c>true</c> when <see cref="EnvironmentKey"/> is "1".</returns>
    public static bool IsRequested(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return string.Equals(configuration[EnvironmentKey], "1", StringComparison.Ordinal);
    }

    /// <summary>
    /// Gets the id of the process that started this one, or of launchd when that process has exited.
    /// </summary>
    /// <returns>The parent process id.</returns>
    [LibraryImport("libc", EntryPoint = "getppid")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int GetParentProcessId();

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (OperatingSystem.IsWindows())
        {
            await WatchLauncherInputAsync(stoppingToken).ConfigureAwait(false);
            return;
        }

        var launcherProcessId = _parentProcessId();
        if (launcherProcessId == InitProcessId)
        {
            // The launcher died while this server was still starting, before this service could watch it.
            _logger.LogWarning("The app that started this server has already exited, stopping the server");
            _requestStop();
            return;
        }

        _logger.LogInformation("Stopping this server when its parent process {ParentProcessId} exits", launcherProcessId);
        using var timer = new PeriodicTimer(_pollInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            var currentParent = _parentProcessId();
            if (currentParent != launcherProcessId)
            {
                _logger.LogWarning(
                    "Parent process {ParentProcessId} has exited (this server is now a child of process {CurrentParentProcessId}), stopping the server",
                    launcherProcessId,
                    currentParent);
                _requestStop();
                return;
            }
        }
    }

    private async Task WatchLauncherInputAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var input = Console.OpenStandardInput();
            await input.CopyToAsync(Stream.Null, stoppingToken).ConfigureAwait(false);
            stoppingToken.ThrowIfCancellationRequested();
            _logger.LogInformation("Launcher standard input was closed, stopping the server");
        }
        catch (IOException exception)
        {
            stoppingToken.ThrowIfCancellationRequested();
            _logger.LogWarning(exception, "Could not read launcher standard input, stopping the server");
        }

        _requestStop();
    }
}
