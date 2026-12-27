using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.BaseItemManager;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.Manager;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Manager;

// Albums reach the library and provider managers through statics on BaseItem: tests that set those share this
// collection, so they never run at the same time.
[Collection("LibraryManagerTests")]
public sealed class ArtistLookupQueueTests : IDisposable
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(10);

    private readonly ILibraryManager? _previousLibraryManager = BaseItem.LibraryManager;
    private readonly IProviderManager? _previousProviderManager = BaseItem.ProviderManager;
    private readonly ConcurrentDictionary<Guid, MusicArtist> _artists = new();
    private readonly Channel<ArtistLookup> _lookups = Channel.CreateUnbounded<ArtistLookup>();
    private readonly ProviderManager _providerManager;

    public ArtistLookupQueueTests()
    {
        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(i => i.GetArtist(It.IsAny<string>())).Returns((string name) => NewArtist(name));
        libraryManager.Setup(i => i.GetItemById(It.IsAny<Guid>())).Returns((Guid id) => _artists.GetValueOrDefault(id));

        var metadataService = new Mock<IMetadataService>();
        metadataService.Setup(i => i.CanRefreshPrimary(It.IsAny<Type>())).Returns(true);
        metadataService.Setup(i => i.RefreshMetadata(It.IsAny<BaseItem>(), It.IsAny<MetadataRefreshOptions>(), It.IsAny<CancellationToken>()))
            .Returns((BaseItem item, MetadataRefreshOptions options, CancellationToken token) =>
            {
                if (item is not MusicArtist artist)
                {
                    return Task.FromResult(ItemUpdateType.None);
                }

                var lookup = new ArtistLookup(artist, options, token);
                _lookups.Writer.TryWrite(lookup);
                return lookup.Answer.Task.WaitAsync(token);
            });

        _providerManager = new ProviderManager(
            Mock.Of<IHttpClientFactory>(),
            Mock.Of<ISubtitleManager>(),
            Mock.Of<IServerConfigurationManager>(),
            Mock.Of<ILibraryMonitor>(),
            NullLogger<ProviderManager>.Instance,
            Mock.Of<IFileSystem>(),
            Mock.Of<IServerApplicationPaths>(),
            libraryManager.Object,
            Mock.Of<IBaseItemManager>(),
            Mock.Of<ILyricManager>(),
            Mock.Of<IMemoryCache>(),
            Mock.Of<IMediaSegmentManager>(),
            Mock.Of<ISimilarItemsManager>());
        _providerManager.AddParts([], [metadataService.Object], [], [], [], []);

        BaseItem.LibraryManager = libraryManager.Object;
        BaseItem.ProviderManager = _providerManager;
    }

    public void Dispose()
    {
        _providerManager.Dispose();
        BaseItem.LibraryManager = _previousLibraryManager;
        BaseItem.ProviderManager = _previousProviderManager;
    }

    [Fact]
    public async Task RefreshAlbum_NewArtistsLookupStillWaiting_FinishesWithoutIt()
    {
        // An album waited for every new artist's online lookup, one at a time, so a Music scan sat at 99% long after its
        // tracks were in: 45 new artists on dev, 129 s with the sites answering and 237 s with them refusing (2026-12-26).
        var refresh = RefreshAlbum(NewScanOptions(), "New Artist");

        var lookup = await NextLookupAsync();
        await refresh.WaitAsync(_timeout, TestContext.Current.CancellationToken);

        Assert.Equal("New Artist", lookup.Artist.Name);
        Assert.False(lookup.Answer.Task.IsCompleted);
    }

    [Theory]
    [InlineData(MetadataRefreshMode.FullRefresh, MetadataRefreshMode.Default)]
    [InlineData(MetadataRefreshMode.Default, MetadataRefreshMode.FullRefresh)]
    public async Task RefreshAlbum_UserAskedForAFullRefresh_WaitsForItsNewArtist(MetadataRefreshMode metadataMode, MetadataRefreshMode imageMode)
    {
        // "Refresh metadata" / "Replace all" is a request for the lookup itself: it runs at once, with the user's options.
        var options = NewScanOptions();
        options.MetadataRefreshMode = metadataMode;
        options.ImageRefreshMode = imageMode;

        var refresh = RefreshAlbum(options, "New Artist");
        var lookup = await NextLookupAsync();

        Assert.False(refresh.IsCompleted);
        Assert.Same(options, lookup.Options);

        lookup.Answer.SetResult(ItemUpdateType.None);
        await refresh.WaitAsync(_timeout, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task RefreshAlbum_ArtistAlreadyLookedUp_IsRefreshedWithTheAlbum()
    {
        NewArtist("Known Artist").DateLastRefreshed = DateTime.UtcNow;
        var options = NewScanOptions();

        var refresh = RefreshAlbum(options, "Known Artist");
        var lookup = await NextLookupAsync();

        Assert.False(refresh.IsCompleted);
        Assert.Same(options, lookup.Options);

        lookup.Answer.SetResult(ItemUpdateType.None);
        await refresh.WaitAsync(_timeout, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task RefreshAlbums_SeveralNameTheSameNewArtist_LooksItUpOnce()
    {
        await RefreshAlbum(NewScanOptions(), "Shared Artist");
        var shared = await NextLookupAsync();

        // Named again while its lookup runs, then twice while another artist waits.
        await RefreshAlbum(NewScanOptions(), "Shared Artist", "Waiting Artist");
        await RefreshAlbum(NewScanOptions(), "Shared Artist", "Waiting Artist", "Last Artist");

        shared.Answer.SetResult(ItemUpdateType.None);
        var waiting = await NextLookupAsync();
        waiting.Answer.SetResult(ItemUpdateType.None);
        var last = await NextLookupAsync();

        Assert.Equal(["Shared Artist", "Waiting Artist", "Last Artist"], [shared.Artist.Name, waiting.Artist.Name, last.Artist.Name]);
    }

    [Fact]
    public async Task QueueArtistLookup_ArtistQueuedAgainAfterItsLookup_IsLookedUpAgain()
    {
        var artist = NewArtist("Artist");

        _providerManager.QueueArtistLookup(artist.Id);
        (await NextLookupAsync()).Answer.SetException(new HttpRequestException("service busy"));

        // Queued with a sentinel ahead of it, so the first lookup is over for certain.
        _providerManager.QueueArtistLookup(NewArtist("Sentinel").Id);
        (await NextLookupAsync()).Answer.SetResult(ItemUpdateType.None);
        _providerManager.QueueArtistLookup(artist.Id);

        Assert.Same(artist, (await NextLookupAsync()).Artist);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QueueArtistLookup_LookupFails_LooksUpTheNextArtist(bool timesOut)
    {
        // A provider's own timeout arrives as an OperationCanceledException: neither may strand the rest of the queue.
        _providerManager.QueueArtistLookup(NewArtist("Failing Artist").Id);
        var failing = await NextLookupAsync();
        _providerManager.QueueArtistLookup(NewArtist("Next Artist").Id);

        failing.Answer.SetException(timesOut ? new TaskCanceledException("timed out") : new HttpRequestException("service busy"));

        Assert.Equal("Next Artist", (await NextLookupAsync()).Artist.Name);
    }

    [Fact]
    public async Task CancelRefresh_ArtistBeingLookedUp_CancelsItAndLooksUpTheNext()
    {
        var artist = NewArtist("Artist");
        _providerManager.QueueArtistLookup(artist.Id);
        var lookup = await NextLookupAsync();
        _providerManager.QueueArtistLookup(NewArtist("Next Artist").Id);

        Assert.True(_providerManager.CancelRefresh(artist.Id));

        Assert.Equal("Next Artist", (await NextLookupAsync()).Artist.Name);
        Assert.True(lookup.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task CancelRefresh_ArtistWaitingForItsLookup_IsNotLookedUp()
    {
        _providerManager.QueueArtistLookup(NewArtist("Running Artist").Id);
        var running = await NextLookupAsync();
        var waiting = NewArtist("Waiting Artist");
        _providerManager.QueueArtistLookup(waiting.Id);
        _providerManager.QueueArtistLookup(NewArtist("Last Artist").Id);

        Assert.True(_providerManager.CancelRefresh(waiting.Id));
        running.Answer.SetResult(ItemUpdateType.None);

        Assert.Equal("Last Artist", (await NextLookupAsync()).Artist.Name);
    }

    [Fact]
    public async Task Dispose_ArtistBeingLookedUp_CancelsItAndLooksUpNoOther()
    {
        _providerManager.QueueArtistLookup(NewArtist("Artist").Id);
        var lookup = await NextLookupAsync();
        _providerManager.QueueArtistLookup(NewArtist("Next Artist").Id);

        _providerManager.Dispose();
        _providerManager.QueueArtistLookup(NewArtist("Too Late").Id);

        Assert.True(lookup.Token.IsCancellationRequested);
        await Task.Delay(TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);
        Assert.False(_lookups.Reader.TryRead(out _));
    }

    // What a library scan sends (ItemRefreshController with the Default modes).
    private static MetadataRefreshOptions NewScanOptions()
        => new(Mock.Of<IDirectoryService>()) { IsAutomated = false };

    private static Task RefreshAlbum(MetadataRefreshOptions options, params string[] artistNames)
    {
        var album = new MusicAlbum { Id = Guid.NewGuid(), Name = "Album", Artists = artistNames, Children = [] };
        return album.RefreshAllMetadata(options, new Progress<double>(), CancellationToken.None);
    }

    private MusicArtist NewArtist(string name)
    {
        // By name: no parent, as an artist that exists only in the tracks' tags.
        foreach (var known in _artists.Values)
        {
            if (known.Name == name)
            {
                return known;
            }
        }

        var artist = new MusicArtist { Id = Guid.NewGuid(), Name = name };
        _artists[artist.Id] = artist;
        return artist;
    }

    private async Task<ArtistLookup> NextLookupAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(_timeout);
        return await _lookups.Reader.ReadAsync(timeout.Token);
    }

    /// <summary>
    /// One artist lookup the test holds open until it sets <see cref="Answer"/>.
    /// </summary>
    private sealed record ArtistLookup(MusicArtist Artist, MetadataRefreshOptions Options, CancellationToken Token)
    {
        public TaskCompletionSource<ItemUpdateType> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
