using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using Moq;
using Xunit;
using TestItem = Jellyfin.Providers.Tests.Manager.MetadataServiceRefreshTests.TestItem;

namespace Jellyfin.Providers.Tests.Manager;

// A first refresh's final save reattaches user data through the static BaseItem.LibraryManager:
// put tests that mock the static LibraryManager in the same collection to avoid test interference.
[Collection("LibraryManagerTests")]
public sealed class MetadataServiceFailedLookupBackoffTests : IDisposable
{
    private readonly ILibraryManager? _previousLibraryManager;

    public MetadataServiceFailedLookupBackoffTests()
    {
        _previousLibraryManager = BaseItem.LibraryManager;
        BaseItem.LibraryManager = Mock.Of<ILibraryManager>();
    }

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager;
    }

    [Theory]
    [InlineData(MetadataRefreshMode.Default, 1)]
    [InlineData(MetadataRefreshMode.FullRefresh, 2)]
    public async Task RefreshMetadata_NeverStampedItemWhoseLookupFailed_IsNotLookedUpAgainOnTheNextDefaultRefresh(MetadataRefreshMode mode, int expectedLookups)
    {
        // A failed lookup never stamps DateLastRefreshed, so the item stays a "first refresh" and every Default refresh
        // ran all its providers again: on live, 72 artists went back to MusicBrainz after every scan of any library
        // (2026-12-24). A refresh the user asks for (FullRefresh, Replace all) still retries at once.
        var item = MetadataServiceRefreshTests.NewStampedTestItem();
        item.DateLastRefreshed = DateTime.MinValue;

        var lookups = 0;
        var remote = new Mock<IRemoteMetadataProvider<TestItem, ItemLookupInfo>>(MockBehavior.Loose);
        remote.Setup(p => p.Name).Returns("Failing Remote");
        remote.Setup(p => p.GetMetadata(It.IsAny<ItemLookupInfo>(), It.IsAny<CancellationToken>()))
            .Callback(() => lookups++)
            .ThrowsAsync(new HttpRequestException("service busy"));

        var libraryManager = new Mock<ILibraryManager>(MockBehavior.Loose);
        libraryManager.Setup(l => l.GetLibraryOptions(It.IsAny<BaseItem>())).Returns(new LibraryOptions());
        var itemRepository = new Mock<IItemRepository>(MockBehavior.Loose);
        itemRepository.Setup(r => r.ItemExistsAsync(It.IsAny<Guid>())).ReturnsAsync(true);

        var service = new MetadataServiceRefreshTests.TestItemMetadataService(
            libraryManager.Object,
            MetadataServiceRefreshTests.NewProviderManager(metadataProviders: [remote.Object]).Object,
            itemRepository.Object);

        for (var i = 0; i < 2; i++)
        {
            await service.RefreshMetadata(
                item,
                new MetadataRefreshOptions(Mock.Of<IDirectoryService>()) { MetadataRefreshMode = mode, ImageRefreshMode = mode },
                CancellationToken.None).ConfigureAwait(true);
        }

        Assert.Equal(expectedLookups, lookups);
        Assert.Equal(DateTime.MinValue, item.DateLastRefreshed);
    }
}
