using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.DbConfiguration;
using Jellyfin.Database.Providers.Sqlite;
using MediaBrowser.Common.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Data;

/// <summary>
/// A checkpoint that runs inside a commit holds up SQLite's one writer: a photo scan's item writer spent 26% of its time
/// in commits that checkpointed (dev, 2026-12-21). The checkpointer runs them on its own connection instead.
/// </summary>
public sealed class WalCheckpointerTests : IDisposable
{
    private static readonly TimeSpan _waitLimit = TimeSpan.FromSeconds(10);

    private readonly string _directory;
    private readonly string _path;
    private readonly List<WalCheckpointer> _checkpointers = [];

    // One writer per database, open for the whole test as the server's pool keeps it: when the last connection
    // closes, SQLite checkpoints and deletes the write-ahead log by itself.
    private readonly Dictionary<string, SqliteConnection> _writers = [];

    public WalCheckpointerTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "jellyfin-wal-checkpointer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _path = Path.Combine(_directory, "test.db");
    }

    private string ConnectionString => new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false }.ToString();

    public void Dispose()
    {
        // A test that failed before its StopAsync must not leave a loop checkpointing a deleted folder.
        foreach (var checkpointer in _checkpointers)
        {
            checkpointer.StopAsync().GetAwaiter().GetResult();
        }

        CloseWriters();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, true);
    }

    [Fact]
    public async Task CheckpointAsync_AfterWrites_BackfillsEveryFrame()
    {
        WriteRows(50);
        var checkpointer = NewCheckpointer(ConnectionString, TimeSpan.FromMinutes(1));

        var result = await checkpointer.CheckpointAsync(TestContext.Current.CancellationToken);

        Assert.False(result.IsBusy);
        Assert.True(result.LogFrames > 0);
        Assert.Equal(result.LogFrames, result.CheckpointedFrames);
    }

    [Fact]
    public async Task Start_WritesLater_CheckpointsThemUnasked()
    {
        WriteRows(1);
        var checkpointer = NewCheckpointer(ConnectionString, TimeSpan.FromMilliseconds(20));
        checkpointer.Start();
        await WaitFor(() => checkpointer.LastCheckpoint is not null);

        WriteRows(50);
        var framesAfterWrites = ReadLogFramesWithoutCheckpointing();

        await WaitFor(() => checkpointer.LastCheckpoint is { } last && last.CheckpointedFrames >= framesAfterWrites);
        await checkpointer.StopAsync();
    }

    [Fact]
    public async Task Start_LogPastRestartSize_RestartsTheLog()
    {
        WriteRows(200);
        var checkpointer = NewCheckpointer(ConnectionString, TimeSpan.FromMilliseconds(20), restartFrames: 50);

        checkpointer.Start();

        await WaitFor(() => checkpointer.RestartCount > 0);
        await checkpointer.StopAsync();
    }

    [Fact]
    public async Task Start_NoWritesAfterARestart_RestartsOnce()
    {
        WriteRows(200);
        var checkpointer = NewCheckpointer(ConnectionString, TimeSpan.FromMilliseconds(20), restartFrames: 50);

        checkpointer.Start();
        await WaitFor(() => checkpointer.RestartCount > 0);
        var checkpoints = checkpointer.CheckpointCount;
        await WaitFor(() => checkpointer.CheckpointCount >= checkpoints + 5);
        await checkpointer.StopAsync();

        // Until a writer starts the log over, it still reports the frames the restart left: restarting it again
        // only holds the writer back.
        Assert.Equal(1, checkpointer.RestartCount);
    }

    [Fact]
    public async Task Start_LogUnderRestartSize_OnlyCheckpoints()
    {
        WriteRows(20);
        var checkpointer = NewCheckpointer(ConnectionString, TimeSpan.FromMilliseconds(20), restartFrames: 10_000);

        checkpointer.Start();
        await WaitFor(() => checkpointer.CheckpointCount >= 3);
        await checkpointer.StopAsync();

        Assert.Equal(0, checkpointer.RestartCount);
    }

    [Fact]
    public async Task Start_Twice_RunsOneLoop()
    {
        WriteRows(1);
        var checkpointer = NewCheckpointer(ConnectionString, TimeSpan.FromMilliseconds(20));

        checkpointer.Start();
        checkpointer.Start();
        await WaitFor(() => checkpointer.LastCheckpoint is not null);

        // A second loop would not be the one StopAsync stops: it would keep counting.
        await checkpointer.StopAsync();
        var count = checkpointer.CheckpointCount;
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(count, checkpointer.CheckpointCount);
    }

    [Fact]
    public async Task StopAsync_ReleasesTheDatabaseAndStopsCheckpointing()
    {
        WriteRows(10);
        var checkpointer = NewCheckpointer(ConnectionString, TimeSpan.FromMilliseconds(20));
        checkpointer.Start();
        await WaitFor(() => checkpointer.LastCheckpoint is not null);

        await checkpointer.StopAsync();
        var count = checkpointer.CheckpointCount;
        await Task.Delay(200, TestContext.Current.CancellationToken);

        Assert.Equal(count, checkpointer.CheckpointCount);
        // No handle is left open on the database: Windows refuses to delete an open file.
        CloseWriters();
        File.Delete(_path + "-wal");
        File.Delete(_path);
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public async Task StopAsync_NeverStarted_Returns()
    {
        var checkpointer = NewCheckpointer(ConnectionString, TimeSpan.FromMilliseconds(20));

        await checkpointer.StopAsync();

        Assert.Equal(0, checkpointer.CheckpointCount);
    }

    [Fact]
    public async Task Start_CheckpointFails_KeepsCheckpointing()
    {
        // A database in a folder that is not there yet: every checkpoint fails to open it until the folder appears.
        var missingDirectory = Path.Combine(_directory, "later");
        var path = Path.Combine(missingDirectory, "test.db");
        var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, Mode = SqliteOpenMode.ReadWrite }.ToString();
        var checkpointer = NewCheckpointer(connectionString, TimeSpan.FromMilliseconds(20));
        checkpointer.Start();
        await WaitFor(() => checkpointer.FailureCount >= 2);

        Directory.CreateDirectory(missingDirectory);
        WriteRows(5, path);

        await WaitFor(() => checkpointer.LastCheckpoint is { LogFrames: > 0 });
        await checkpointer.StopAsync();
    }

    [Fact]
    public void Initialise_NoCustomSetting_CommitsLeaveCheckpointsToTheCheckpointer()
    {
        using var context = CreateContext([]);

        Assert.Equal(SqliteDatabaseProvider.CommitCheckpointPages, ReadAutoCheckpointPages(context));
    }

    [Fact]
    public void Initialise_CustomAutoCheckpoint_Wins()
    {
        using var context = CreateContext([new CustomDatabaseOption { Key = "#PRAGMA:wal_autocheckpoint", Value = "500" }]);

        Assert.Equal(500, ReadAutoCheckpointPages(context));
    }

    [Fact]
    public async Task RunShutdownTask_CheckpointerRunning_StopsIt()
    {
        var provider = new SqliteDatabaseProvider(Mock.Of<IApplicationPaths>(), NullLogger<SqliteDatabaseProvider>.Instance);
        using (CreateContext([], provider))
        {
        }

        WriteRows(1);
        provider.StartBackgroundCheckpoints();
        await WaitFor(() => provider.BackgroundCheckpointCount > 0);

        await provider.RunShutdownTask(CancellationToken.None);
        var count = provider.BackgroundCheckpointCount;
        await Task.Delay(1200, TestContext.Current.CancellationToken);

        Assert.Equal(count, provider.BackgroundCheckpointCount);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < _waitLimit, "timed out waiting");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    private static long ReadAutoCheckpointPages(JellyfinDbContext context)
    {
        var connection = context.Database.GetDbConnection();
        context.Database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA wal_autocheckpoint";
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private WalCheckpointer NewCheckpointer(string connectionString, TimeSpan interval, int restartFrames = WalCheckpointer.DefaultRestartFrames)
    {
        var checkpointer = new WalCheckpointer(connectionString, interval, NullLogger.Instance, restartFrames);
        _checkpointers.Add(checkpointer);
        return checkpointer;
    }

    private JellyfinDbContext CreateContext(Collection<CustomDatabaseOption> customOptions, SqliteDatabaseProvider? provider = null)
    {
        provider ??= new SqliteDatabaseProvider(Mock.Of<IApplicationPaths>(), NullLogger<SqliteDatabaseProvider>.Instance);
        customOptions.Add(new CustomDatabaseOption { Key = "path", Value = _path });
        customOptions.Add(new CustomDatabaseOption { Key = "pooling", Value = "false" });
        var configuration = new DatabaseConfigurationOptions
        {
            DatabaseType = "Jellyfin-SQLite",
            CustomProviderOptions = new CustomDatabaseOptions
            {
                PluginName = string.Empty,
                PluginAssembly = string.Empty,
                ConnectionString = string.Empty,
                Options = customOptions
            }
        };
        var builder = new DbContextOptionsBuilder<JellyfinDbContext>();
        provider.Initialise(builder, configuration);
        return new JellyfinDbContext(
            builder.Options,
            NullLogger<JellyfinDbContext>.Instance,
            provider,
            new Mock<Jellyfin.Database.Implementations.Locking.IEntityFrameworkCoreLockingBehavior>().Object);
    }

    private void CloseWriters()
    {
        foreach (var writer in _writers.Values)
        {
            writer.Dispose();
        }

        _writers.Clear();
    }

    private void WriteRows(int count, string? path = null)
    {
        path ??= _path;
        if (!_writers.TryGetValue(path, out var connection))
        {
            connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            connection.Open();
            using var setup = connection.CreateCommand();
            // The writer leaves every checkpoint to the checkpointer, as the server's connections do during a scan.
            setup.CommandText = "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; CREATE TABLE IF NOT EXISTS t (v TEXT);";
            setup.ExecuteNonQuery();
            _writers.Add(path, connection);
        }

        using var command = connection.CreateCommand();
        for (var i = 0; i < count; i++)
        {
            command.CommandText = "INSERT INTO t (v) VALUES (randomblob(2000));";
            command.ExecuteNonQuery();
        }
    }

    private int ReadLogFramesWithoutCheckpointing()
    {
        // The -wal file's size counts its frames (32-byte header, then 24 + page size bytes a frame).
        var pageSize = 4096;
        return (int)((new FileInfo(_path + "-wal").Length - 32) / (24 + pageSize));
    }
}
