using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Library.Validators;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library;

public class ArtistsValidatorTests
{
    [Fact]
    public async Task Run_ArtistsNeverLookedUp_QueuesTheirLookupsAndLeavesTheOthers()
    {
        // Scan All waited here for every new or never-refreshed artist's online lookup, one at a time.
        var known = new MusicArtist { Id = Guid.NewGuid(), Name = "Known", DateLastRefreshed = DateTime.UtcNow };
        var neverRefreshed = new MusicArtist { Id = Guid.NewGuid(), Name = "Never Refreshed" };
        var created = new MusicArtist { Id = Guid.NewGuid(), Name = "Created" };

        var itemRepository = new Mock<IItemRepository>();
        itemRepository.Setup(i => i.GetAllArtistNames()).Returns([known.Name, neverRefreshed.Name, created.Name]);

        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(i => i.GetItemIds(It.IsAny<InternalItemsQuery>())).Returns([known.Id, neverRefreshed.Id]);
        libraryManager.Setup(i => i.GetArtists(It.IsAny<IReadOnlyList<string>>()))
            .Returns(new[] { known, neverRefreshed }.ToDictionary(i => i.Name, i => new[] { i }));
        libraryManager.Setup(i => i.GetArtist(created.Name)).Returns(created);
        libraryManager.Setup(i => i.GetItemList(It.IsAny<InternalItemsQuery>())).Returns([known, neverRefreshed, created]);

        var queued = new List<Guid>();
        var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
        providerManager.Setup(i => i.QueueArtistLookup(It.IsAny<Guid>())).Callback(queued.Add);

        await new ArtistsValidator(libraryManager.Object, NullLogger<ArtistsValidator>.Instance, itemRepository.Object, providerManager.Object)
            .Run(new Progress<double>(), CancellationToken.None);

        Assert.Equal([neverRefreshed.Id, created.Id], queued);

        // Waiting for a lookup is no reason to be removed as dead.
        libraryManager.Verify(i => i.DeleteItemsUnsafeFast(It.Is<IReadOnlyCollection<BaseItem>>(dead => dead.Count == 0), true), Times.Once);
    }
}
