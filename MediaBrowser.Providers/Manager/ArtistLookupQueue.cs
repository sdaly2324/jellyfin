using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Manager;

/// <summary>
/// Looks up new artists online in the background, one at a time, so that the scan which found them doesn't wait.
/// </summary>
/// <remarks>
/// Separate from the refresh queue on purpose: that one re-walks an artist's album folders, and a lookup waiting in it
/// would hold up the next scan. One at a time because MusicBrainz allows one request a second.
/// Nothing is stored: an artist left over at a restart was never stamped as refreshed, so the next scan queues it again.
/// </remarks>
internal sealed class ArtistLookupQueue
{
    private readonly ILibraryManager _libraryManager;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger _logger;
    private readonly CancellationToken _shutdownToken;

    // Guards everything below.
    private readonly Lock _lock = new();

    // The lookup order. An id that is no longer in _waitingIds was cancelled, and is skipped when its turn comes.
    private readonly Queue<Guid> _order = new();
    private readonly HashSet<Guid> _waitingIds = [];
    private (Guid ArtistId, CancellationTokenSource Cancellation)? _currentLookup;
    private bool _isRunning;

    public ArtistLookupQueue(ILibraryManager libraryManager, IFileSystem fileSystem, ILogger logger, CancellationToken shutdownToken)
    {
        _libraryManager = libraryManager;
        _fileSystem = fileSystem;
        _logger = logger;
        _shutdownToken = shutdownToken;
    }

    /// <summary>
    /// Queues an artist's lookup, unless it is already waiting or running: many albums name the same artist.
    /// </summary>
    /// <param name="artistId">The id of the artist.</param>
    public void Enqueue(Guid artistId)
    {
        lock (_lock)
        {
            if (_shutdownToken.IsCancellationRequested || IsLookingUp(artistId) || !_waitingIds.Add(artistId))
            {
                return;
            }

            _order.Enqueue(artistId);
            if (_isRunning)
            {
                return;
            }

            _isRunning = true;
        }

        _ = Task.Run(LookUpWaitingArtistsAsync, CancellationToken.None);
    }

    /// <summary>
    /// Cancels an artist's lookup, waiting or running. The queue carries on with the next artist.
    /// </summary>
    /// <param name="artistId">The id of the artist.</param>
    /// <returns><c>true</c> if there was a lookup to cancel.</returns>
    public bool Cancel(Guid artistId)
    {
        lock (_lock)
        {
            if (!IsLookingUp(artistId))
            {
                return _waitingIds.Remove(artistId);
            }

            // CancelAsync, so the lookup unwinds on the thread pool and not on the caller's thread inside this lock.
            _ = _currentLookup!.Value.Cancellation.CancelAsync();
            return true;
        }
    }

    private bool IsLookingUp(Guid artistId) => _currentLookup is { } current && current.ArtistId.Equals(artistId);

    private async Task LookUpWaitingArtistsAsync()
    {
        while (TryStartNext(out var artistId, out var cancellation))
        {
            try
            {
                var artist = _libraryManager.GetItemById(artistId);
                if (artist is not null)
                {
                    await artist.RefreshMetadata(new MetadataRefreshOptions(new DirectoryService(_fileSystem)), cancellation.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                _logger.LogDebug("Lookup of artist {ArtistId:N} stopped after its cancel", artistId);
            }
            catch (Exception ex)
            {
                // Includes a provider's own timeout. The artist stays unstamped, so a later scan queues it again.
                _logger.LogError(ex, "Error looking up artist {ArtistId:N}", artistId);
            }
            finally
            {
                lock (_lock)
                {
                    _currentLookup = null;
                }

                cancellation.Dispose();
            }
        }
    }

    // Taking the next artist and standing down happen under one lock, or an artist queued in between would wait for a
    // loop that has already ended.
    private bool TryStartNext(out Guid artistId, out CancellationTokenSource cancellation)
    {
        lock (_lock)
        {
            while (!_shutdownToken.IsCancellationRequested && _order.TryDequeue(out artistId))
            {
                if (_waitingIds.Remove(artistId))
                {
                    cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdownToken);
                    _currentLookup = (artistId, cancellation);
                    return true;
                }
            }

            _isRunning = false;
            artistId = default;
            cancellation = null!;
            return false;
        }
    }
}
