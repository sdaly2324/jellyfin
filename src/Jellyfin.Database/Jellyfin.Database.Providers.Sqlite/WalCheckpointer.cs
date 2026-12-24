using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Database.Providers.Sqlite;

/// <summary>
/// Checkpoints the write-ahead log on its own connection, every interval.
/// </summary>
/// <remarks>
/// SQLite runs an automatic checkpoint inside the commit that grows the log past <c>wal_autocheckpoint</c> pages, so
/// whichever connection commits then waits for it. A photo scan's item writer spent 26% of its time in those commits
/// (dev, 2026-12-21: 1,000 new photos 7.8-8.9 s, 6.7 s with no checkpoint during the refresh). A PASSIVE checkpoint
/// takes no write lock, so it runs beside the writer on another core. Connections keep a much higher
/// <c>wal_autocheckpoint</c> (<see cref="SqliteDatabaseProvider.CommitCheckpointPages"/>) as a backstop.
/// A copied log only starts over when a writer finds no reader on it: a scan's pauses usually allow that, its steady
/// stretches rarely. So once the log passes <c>restartFrames</c>, a RESTART checkpoint follows, which waits briefly
/// for the readers so the next commit starts the log over. It holds the writer back while it does (see
/// <see cref="DefaultRestartFrames"/>), which is why it waits for a big log. Warm on dev, 1,000 new photos: 5.0-5.1 s
/// with SQLite's own 1,000-page checkpoints, 4.3-4.9 s with this (2026-12-21). Every checkpoint opens and closes its
/// own connection: nothing is held between them.
/// Tests: WalCheckpointerTests.
/// </remarks>
public sealed class WalCheckpointer
{
    /// <summary>
    /// The log size, in frames (128 MB of 4 KB pages), past which a checkpoint also restarts the log.
    /// </summary>
    /// <remarks>
    /// A restart holds the writer back for ~150-500 ms whatever the log's size (it syncs the database file under the
    /// write lock), so the bigger the log it waits for, the fewer stalls: at 4,096 frames a scan stalled every ~1-2 s
    /// (dev, 2026-12-21).
    /// </remarks>
    public const int DefaultRestartFrames = 32768;

    // How long RESTART waits for readers, in milliseconds (50). A whole literal, not interpolated: CA2100 flags any
    // CommandText it cannot prove constant.
    private const string RestartWaitPragma = "PRAGMA busy_timeout=50";

    private readonly string _connectionString;
    private readonly TimeSpan _interval;
    private readonly ILogger _logger;
    private readonly int _restartFrames;
    private readonly Lock _lock = new();

    // Set to stop the loop; a checkpoint takes milliseconds, so the one running finishes rather than being cancelled.
    private TaskCompletionSource? _stop;
    private Task? _loop;
    private WalCheckpointResult? _lastCheckpoint;
    private int _checkpointCount;
    private int _restartCount;
    private int _failureCount;

    /// <summary>
    /// Initializes a new instance of the <see cref="WalCheckpointer"/> class.
    /// </summary>
    /// <param name="connectionString">The database's connection string.</param>
    /// <param name="interval">The time between checkpoints.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="restartFrames">The log size, in frames, past which a checkpoint also restarts the log.</param>
    public WalCheckpointer(string connectionString, TimeSpan interval, ILogger logger, int restartFrames = DefaultRestartFrames)
    {
        // Its own connection, never a pooled one: a pooled connection would keep the database open after Stop.
        _connectionString = new SqliteConnectionStringBuilder(connectionString) { Pooling = false }.ToString();
        _interval = interval;
        _logger = logger;
        _restartFrames = restartFrames;
    }

    /// <summary>
    /// Gets the result of the last checkpoint that ran, or null before the first.
    /// </summary>
    public WalCheckpointResult? LastCheckpoint
    {
        get
        {
            lock (_lock)
            {
                return _lastCheckpoint;
            }
        }
    }

    /// <summary>
    /// Gets how many checkpoints ran.
    /// </summary>
    public int CheckpointCount => Volatile.Read(ref _checkpointCount);

    /// <summary>
    /// Gets how many checkpoints restarted the log.
    /// </summary>
    public int RestartCount => Volatile.Read(ref _restartCount);

    /// <summary>
    /// Gets how many checkpoints failed.
    /// </summary>
    public int FailureCount => Volatile.Read(ref _failureCount);

    /// <summary>
    /// Runs one PASSIVE checkpoint: it copies what it can to the database file without waiting for any lock.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>What the checkpoint did.</returns>
    public Task<WalCheckpointResult> CheckpointAsync(CancellationToken cancellationToken)
        => RunCheckpointAsync(false, cancellationToken);

    /// <summary>
    /// Starts checkpointing every interval, the first one at once. Starting it again while it runs does nothing.
    /// </summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_loop is not null)
            {
                return;
            }

            var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _stop = stop;
            _loop = Task.Run(() => RunLoopAsync(stop.Task), CancellationToken.None);
        }
    }

    /// <summary>
    /// Stops checkpointing.
    /// </summary>
    /// <returns>A task that ends once the last checkpoint ended.</returns>
    public async Task StopAsync()
    {
        TaskCompletionSource? stop;
        Task? loop;
        lock (_lock)
        {
            stop = _stop;
            loop = _loop;
            _stop = null;
            _loop = null;
        }

        if (stop is null || loop is null)
        {
            return;
        }

        stop.TrySetResult();
        await loop.ConfigureAwait(false);
    }

    private async Task<WalCheckpointResult> RunCheckpointAsync(bool restart, CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            if (restart)
            {
                // RESTART waits for the readers still on the log and holds the writer back meanwhile: never long.
                var timeout = connection.CreateCommand();
                await using (timeout.ConfigureAwait(false))
                {
                    timeout.CommandText = RestartWaitPragma;
                    await timeout.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                // if/else, not a ternary: CA2100 flags a ternary even when both sides are literals.
                if (restart)
                {
                    command.CommandText = "PRAGMA wal_checkpoint(RESTART)";
                }
                else
                {
                    command.CommandText = "PRAGMA wal_checkpoint(PASSIVE)";
                }

                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                    var result = new WalCheckpointResult(reader.GetInt32(0) != 0, reader.GetInt32(1), reader.GetInt32(2));
                    lock (_lock)
                    {
                        _lastCheckpoint = result;
                    }

                    Interlocked.Increment(ref _checkpointCount);
                    if (restart && !result.IsBusy)
                    {
                        Interlocked.Increment(ref _restartCount);
                    }

                    return result;
                }
            }
        }
    }

    private async Task RunLoopAsync(Task stopped)
    {
        var failuresInARow = 0;

        // The log keeps reporting the frames a restart left until a writer starts it over: restarting it again before
        // then would only hold the writer back.
        var restartedLogFrames = -1;
        while (!stopped.IsCompleted)
        {
            try
            {
                var result = await RunCheckpointAsync(false, CancellationToken.None).ConfigureAwait(false);
                if (!result.IsBusy && result.LogFrames >= _restartFrames && result.LogFrames != restartedLogFrames)
                {
                    result = await RunCheckpointAsync(true, CancellationToken.None).ConfigureAwait(false);
                    restartedLogFrames = result.IsBusy ? -1 : result.LogFrames;
                }

                failuresInARow = 0;
            }
            catch (Exception ex)
            {
                // A missed checkpoint only leaves the next one more to copy (and the backstop in every commit), so
                // the loop never ends over one. Warned once per run of failures: it runs every second.
                Interlocked.Increment(ref _failureCount);
                if (failuresInARow++ == 0)
                {
                    _logger.LogWarning(ex, "Background checkpoint of the write-ahead log failed");
                }
                else
                {
                    _logger.LogDebug(ex, "Background checkpoint of the write-ahead log failed again ({Failures} in a row)", failuresInARow);
                }
            }

            await Task.WhenAny(Task.Delay(_interval, CancellationToken.None), stopped).ConfigureAwait(false);
        }
    }
}
