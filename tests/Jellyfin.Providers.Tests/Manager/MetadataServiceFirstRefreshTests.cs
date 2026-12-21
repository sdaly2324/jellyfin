using System;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Manager;

// A first refresh's final save reattaches user data through the static BaseItem.LibraryManager:
// put tests that mock the static LibraryManager in the same collection to avoid test interference.
[Collection("LibraryManagerTests")]
public sealed class MetadataServiceFirstRefreshTests : IDisposable
{
    private readonly ILibraryManager? _previousLibraryManager;

    public MetadataServiceFirstRefreshTests()
    {
        _previousLibraryManager = BaseItem.LibraryManager;
        BaseItem.LibraryManager = Mock.Of<ILibraryManager>();
    }

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager;
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task RefreshMetadata_FirstRefresh_SavesEarlyOnlyWhenTheRowIsMissing(bool rowExists, int expectedSaves)
    {
        // A scan inserts each new item's row before its first refresh, so an early save that makes the row
        // exist before the providers run was a second full write of every new photo (2026-12-21: 2 writes a photo).
        var item = MetadataServiceRefreshTests.NewStampedTestItem();
        item.DateLastRefreshed = DateTime.MinValue;

        var libraryManager = new Mock<ILibraryManager>(MockBehavior.Loose);
        libraryManager.Setup(l => l.GetLibraryOptions(It.IsAny<BaseItem>())).Returns(new LibraryOptions());

        var itemRepository = new Mock<IItemRepository>(MockBehavior.Loose);
        itemRepository.Setup(r => r.ItemExistsAsync(It.IsAny<Guid>())).ReturnsAsync(rowExists);

        var service = new MetadataServiceRefreshTests.TestItemMetadataService(
            libraryManager.Object,
            MetadataServiceRefreshTests.NewProviderManager().Object,
            itemRepository.Object);

        await service.RefreshMetadata(
            item,
            new MetadataRefreshOptions(Mock.Of<IDirectoryService>()),
            CancellationToken.None).ConfigureAwait(true);

        Assert.Equal(expectedSaves, item.SaveCount);
    }
}
