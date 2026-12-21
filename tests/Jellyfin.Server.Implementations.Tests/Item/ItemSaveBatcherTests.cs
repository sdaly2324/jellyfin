using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Server.Implementations.Item;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// A scan's refresh workers each save one item, and SQLite has one writer: one save at a time held the workers to
/// ~90 saves/s (each ~11 ms, mostly per-transaction cost), with the workers queued behind it (dev profile 2026-12-21:
/// 28 waiting vs 19 working thread snapshots, the server at 0.58 of 8 cores). The batcher writes the saves that queued
/// up meanwhile together, in one write, and keeps one writer at a time.
/// </summary>
public sealed class ItemSaveBatcherTests
{
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(10);

    [Fact]
    public void Save_Alone_WritesItsItemsOnce()
    {
        var writes = new ConcurrentQueue<int[]>();
        var batcher = new ItemSaveBatcher<int>(items => writes.Enqueue([.. items]));

        batcher.Save([1, 2], CancellationToken.None);

        Assert.Equal([[1, 2]], writes);
    }

    [Fact]
    public async Task Save_WhileAWriteRuns_QueuedSavesGoOutTogetherInTheNextWrite()
    {
        using var firstWriteMayEnd = new ManualResetEventSlim();
        var writes = new ConcurrentQueue<int[]>();
        var batcher = new ItemSaveBatcher<int>(items =>
        {
            writes.Enqueue([.. items]);
            if (items.Contains(1))
            {
                Assert.True(firstWriteMayEnd.Wait(_patience));
            }
        });

        var first = Task.Run(() => batcher.Save([1], CancellationToken.None), TestContext.Current.CancellationToken);
        await WaitUntil(() => writes.Count == 1);
        var queued = new[] { 2, 3, 4 }
            .Select(i => Task.Run(() => batcher.Save([i], CancellationToken.None), TestContext.Current.CancellationToken))
            .ToArray();
        await WaitUntil(() => batcher.QueuedSaves == 3);

        firstWriteMayEnd.Set();
        await Task.WhenAll([first, .. queued]).WaitAsync(_patience, TestContext.Current.CancellationToken);

        Assert.Equal(2, writes.Count);
        Assert.Equal([2, 3, 4], writes.Last().Order());
    }

    [Fact]
    public void Save_NeverRunsTwoWritesAtOnce()
    {
        var open = 0;
        var mostOpen = 0;
        var written = new ConcurrentBag<int>();
        var batcher = new ItemSaveBatcher<int>(items =>
        {
            var now = Interlocked.Increment(ref open);
            InterlockedMax(ref mostOpen, now);
            Thread.Sleep(5);
            foreach (var i in items)
            {
                written.Add(i);
            }

            Interlocked.Decrement(ref open);
        });

        Parallel.For(0, 40, i => batcher.Save([i], CancellationToken.None));

        Assert.Equal(1, mostOpen);
        Assert.Equal(Enumerable.Range(0, 40), written.Order());
    }

    [Fact]
    public async Task Save_CombinedWriteFails_EachSaveIsRetriedAloneAndOnlyTheBadOneThrows()
    {
        using var firstWriteMayEnd = new ManualResetEventSlim();
        var written = new ConcurrentBag<int>();
        var writeCalls = 0;
        var batcher = new ItemSaveBatcher<int>(items =>
        {
            Interlocked.Increment(ref writeCalls);
            if (items.Contains(1))
            {
                Assert.True(firstWriteMayEnd.Wait(_patience));
            }

            if (items.Contains(3))
            {
                throw new InvalidOperationException("bad item 3");
            }

            foreach (var i in items)
            {
                written.Add(i);
            }
        });

        var first = Task.Run(() => batcher.Save([1], CancellationToken.None), TestContext.Current.CancellationToken);
        await WaitUntil(() => Volatile.Read(ref writeCalls) == 1);
        var good = Task.Run(() => batcher.Save([2], CancellationToken.None), TestContext.Current.CancellationToken);
        var bad = Task.Run(() => batcher.Save([3], CancellationToken.None), TestContext.Current.CancellationToken);
        var alsoGood = Task.Run(() => batcher.Save([4], CancellationToken.None), TestContext.Current.CancellationToken);
        await WaitUntil(() => batcher.QueuedSaves == 3);

        firstWriteMayEnd.Set();
        await Task.WhenAll(first, good, alsoGood).WaitAsync(_patience, TestContext.Current.CancellationToken);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => bad.WaitAsync(_patience, TestContext.Current.CancellationToken));

        Assert.Equal("bad item 3", error.Message);
        Assert.Equal([1, 2, 4], written.Order());
    }

    [Fact]
    public void Save_AlreadyCancelled_ThrowsAndWritesNothing()
    {
        var writes = 0;
        var batcher = new ItemSaveBatcher<int>(_ => writes++);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.Throws<OperationCanceledException>(() => batcher.Save([1], cancelled.Token));

        Assert.Equal(0, writes);
        Assert.Equal(0, batcher.QueuedSaves);
    }

    [Fact]
    public void Save_AfterAFailedWrite_TheNextSaveStillWrites()
    {
        var fail = true;
        var written = new List<int>();
        var batcher = new ItemSaveBatcher<int>(items =>
        {
            if (fail)
            {
                fail = false;
                throw new InvalidOperationException("disk full");
            }

            written.AddRange(items);
        });

        Assert.Throws<InvalidOperationException>(() => batcher.Save([1], CancellationToken.None));
        batcher.Save([2], CancellationToken.None);

        Assert.Equal([2], written);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + _patience;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting for the batcher");
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }
}
