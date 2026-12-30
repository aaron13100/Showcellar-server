// SlopTank modification notice: added or changed by SlopTank on 2026-12-05, 2026-12-24, 2026-12-27.
// Module: runs a bookkeeping database write off the request path, at most one per key at a time.
// Owners create one instance per kind of save; there is no static state, timer or hosted service.
using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Common
{
    /// <summary>
    /// Persists a bookkeeping write (a last-activity date, for example) without making the request that found it due
    /// wait for the database. The single SQLite write lock can be held for minutes by a scan or a maintenance run,
    /// and a request that awaited the write would queue behind it for up to the busy timeout.
    /// At most one save per key runs at a time: a caller that finds one running does nothing, because the running
    /// save already carries the change and the owner's own "is it due" rule starts the next save once the
    /// persisted value is stale again. A failed save is logged at Warning with its exception, and the key is
    /// always released so the next caller that finds the write due retries it.
    /// </summary>
    /// <typeparam name="TKey">The type that identifies what is saved, for example a row id.</typeparam>
    public sealed class BackgroundSaveCoalescer<TKey>
        where TKey : notnull
    {
        private readonly ConcurrentDictionary<TKey, byte> _inFlight = new();
        private readonly ILogger _logger;
        private readonly string _description;

        /// <summary>
        /// Initializes a new instance of the <see cref="BackgroundSaveCoalescer{TKey}"/> class.
        /// </summary>
        /// <param name="logger">The logger that receives the Warning for a failed save.</param>
        /// <param name="description">What is saved, as it reads in "Could not save the {description} {key}", for example "last activity of user".</param>
        public BackgroundSaveCoalescer(ILogger logger, string description)
        {
            ArgumentNullException.ThrowIfNull(logger);
            ArgumentException.ThrowIfNullOrEmpty(description);

            _logger = logger;
            _description = description;
        }

        /// <summary>
        /// Starts <paramref name="save"/> in the background unless a save for <paramref name="key"/> is already running,
        /// in which case nothing happens. Returns at once and never throws for a failed save.
        /// </summary>
        /// <param name="key">Identifies what is saved; one save per key runs at a time.</param>
        /// <param name="save">The write itself. Exceptions it expects (a concurrency conflict, say) are handled inside it; any other exception is logged at Warning.</param>
        public void Start(TKey key, Func<Task> save)
        {
            ArgumentNullException.ThrowIfNull(save);

            if (!_inFlight.TryAdd(key, 0))
            {
                return;
            }

            // Microsoft.Data.Sqlite runs its "async" calls synchronously, so the wait for the write lock would block
            // this caller's thread even without an await. Task.Run moves the whole save, wait included, onto a pool thread.
            _ = Task.Run(() => RunAsync(key, save));
        }

        private async Task RunAsync(TKey key, Func<Task> save)
        {
            try
            {
                await save().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Could not save the {Description} {Key}; the next request that finds it due starts the save again",
                    _description,
                    key);
            }
            finally
            {
                _inFlight.TryRemove(key, out _);
            }
        }
    }
}
