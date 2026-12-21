using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace Jellyfin.Server.Implementations.Item;

/// <summary>
/// Runs saves one write at a time, and writes the saves that queued up meanwhile together, in the next write.
/// </summary>
/// <remarks>
/// SQLite has one writer, and a scan's refresh workers each save one item. One write per item held a scan to ~90
/// saves/s with the workers queued behind it (dev profile 2026-12-21: 28 waiting vs 19 working thread snapshots, the
/// server at 0.58 of 8 cores). Nothing here depends on the core count: a batch holds whatever queued while the previous
/// write ran, so it grows with the number of workers (LibraryScanFanoutConcurrency, by default ProcessorCount - 3) and
/// a lone save is written at once, alone. When a combined write fails, each of its saves is written again alone, so
/// only the bad one throws.
/// </remarks>
/// <typeparam name="T">The saved item type.</typeparam>
internal sealed class ItemSaveBatcher<T>
{
    private readonly Action<IReadOnlyList<T>> _write;
    private readonly object _sync = new();
    private readonly List<PendingSave> _queue = [];
    private bool _writing;

    /// <summary>
    /// Initializes a new instance of the <see cref="ItemSaveBatcher{T}"/> class.
    /// </summary>
    /// <param name="write">Writes a list of items in one transaction. Called by one thread at a time.</param>
    public ItemSaveBatcher(Action<IReadOnlyList<T>> write) => _write = write;

    /// <summary>
    /// Gets how many saves are waiting for the next write.
    /// </summary>
    public int QueuedSaves
    {
        get
        {
            lock (_sync)
            {
                return _queue.Count;
            }
        }
    }

    /// <summary>
    /// Saves the items: returns once they are written, or throws what writing them alone threw.
    /// </summary>
    /// <param name="items">The items.</param>
    /// <param name="cancellationToken">Checked before the save queues; once queued, it is written.</param>
    public void Save(IReadOnlyList<T> items, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var mine = new PendingSave(items);
        List<PendingSave>? batch = null;

        lock (_sync)
        {
            _queue.Add(mine);
            while (!mine.Done)
            {
                if (!_writing)
                {
                    // Our save is still queued, so the batch we take includes it.
                    _writing = true;
                    batch = [.. _queue];
                    _queue.Clear();
                    break;
                }

                Monitor.Wait(_sync);
            }
        }

        if (batch is not null)
        {
            try
            {
                Write(batch);
            }
            finally
            {
                lock (_sync)
                {
                    foreach (var save in batch)
                    {
                        save.Done = true;
                    }

                    _writing = false;
                    Monitor.PulseAll(_sync);
                }
            }
        }

        if (mine.Error is not null)
        {
            ExceptionDispatchInfo.Throw(mine.Error);
        }
    }

    private void Write(List<PendingSave> batch)
    {
        if (batch.Count > 1)
        {
            try
            {
                _write(batch.SelectMany(s => s.Items).ToList());
                return;
            }
            catch (Exception)
            {
                // One bad save must not fail the others: write each alone below.
            }
        }

        foreach (var save in batch)
        {
            try
            {
                _write(save.Items);
            }
            catch (Exception ex)
            {
                save.Error = ex;
            }
        }
    }

    private sealed class PendingSave(IReadOnlyList<T> items)
    {
        public IReadOnlyList<T> Items { get; } = items;

        public bool Done { get; set; }

        public Exception? Error { get; set; }
    }
}
