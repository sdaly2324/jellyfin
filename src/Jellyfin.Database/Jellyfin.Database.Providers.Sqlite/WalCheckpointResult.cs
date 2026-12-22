namespace Jellyfin.Database.Providers.Sqlite;

/// <summary>
/// What one <c>PRAGMA wal_checkpoint</c> did.
/// </summary>
/// <param name="IsBusy">Whether a lock stopped it from finishing.</param>
/// <param name="LogFrames">The frames in the write-ahead log.</param>
/// <param name="CheckpointedFrames">The frames of it now in the database file.</param>
public readonly record struct WalCheckpointResult(bool IsBusy, int LogFrames, int CheckpointedFrames);
