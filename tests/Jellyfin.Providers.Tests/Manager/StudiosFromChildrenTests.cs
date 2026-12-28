using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.BoxSets;
using MediaBrowser.Providers.Music;
using MediaBrowser.Providers.Playlists;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Manager;

public class StudiosFromChildrenTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UpdateFromChildren_NoSongHasALabel_KeepsTheAlbumsOwn(bool songsFromDatabase)
    {
        // Songs never get a label from their file, so taking theirs wiped the album's at every refresh.
        // A song without one comes back from the database with one blank studio (BaseItemMapper splits an empty text).
        string[] none = songsFromDatabase ? [string.Empty] : [];
        var album = new MusicAlbum { Studios = ["Atlantic"] };

        new TestAlbumMetadataService().UpdateFromChildren(album, Songs(none, none));

        Assert.Equal(["Atlantic"], album.Studios);
    }

    [Fact]
    public void UpdateFromChildren_ASongHasALabel_ReplacesTheAlbums()
    {
        var album = new MusicAlbum { Studios = ["Atlantic"] };

        new TestAlbumMetadataService().UpdateFromChildren(album, Songs(["Elektra"], []));

        Assert.Equal(["Elektra"], album.Studios);
    }

    [Fact]
    public void UpdateFromChildren_AlbumStudiosLocked_KeepsThem()
    {
        var album = new MusicAlbum { Studios = ["Atlantic"], LockedFields = [MetadataField.Studios] };

        new TestAlbumMetadataService().UpdateFromChildren(album, Songs(["Elektra"]));

        Assert.Equal(["Atlantic"], album.Studios);
    }

    [Fact]
    public void UpdateFromChildren_BoxSetWhoseMoviesHaveNoStudio_ClearsItsStudios()
    {
        var boxSet = new BoxSet { Studios = ["Pixar"] };

        new TestBoxSetMetadataService().UpdateFromChildren(boxSet, [new Movie()]);

        Assert.Empty(boxSet.Studios);
    }

    [Fact]
    public void UpdateFromChildren_PlaylistWhoseItemsHaveNoStudio_ClearsItsStudios()
    {
        var playlist = new Playlist { Studios = ["Atlantic"] };

        new TestPlaylistMetadataService().UpdateFromChildren(playlist, Songs([]));

        Assert.Empty(playlist.Studios);
    }

    private static List<BaseItem> Songs(params string[][] studios)
        => studios.Select(s => new Audio { Studios = s }).ToList<BaseItem>();

    private sealed class TestAlbumMetadataService() : AlbumMetadataService(
        Mock.Of<IServerConfigurationManager>(),
        NullLogger<AlbumMetadataService>.Instance,
        Mock.Of<IProviderManager>(),
        Mock.Of<IFileSystem>(),
        Mock.Of<ILibraryManager>(),
        Mock.Of<IExternalDataManager>(),
        Mock.Of<IItemRepository>())
    {
        public void UpdateFromChildren(MusicAlbum album, IReadOnlyList<BaseItem> children)
            => UpdateMetadataFromChildren(album, children, true, ItemUpdateType.None);
    }

    private sealed class TestBoxSetMetadataService() : BoxSetMetadataService(
        Mock.Of<IServerConfigurationManager>(),
        NullLogger<BoxSetMetadataService>.Instance,
        Mock.Of<IProviderManager>(),
        Mock.Of<IFileSystem>(),
        Mock.Of<ILibraryManager>(),
        Mock.Of<IExternalDataManager>(),
        Mock.Of<IItemRepository>())
    {
        public void UpdateFromChildren(BoxSet boxSet, IReadOnlyList<BaseItem> children)
            => UpdateMetadataFromChildren(boxSet, children, true, ItemUpdateType.None);
    }

    private sealed class TestPlaylistMetadataService() : PlaylistMetadataService(
        Mock.Of<IServerConfigurationManager>(),
        NullLogger<PlaylistMetadataService>.Instance,
        Mock.Of<IProviderManager>(),
        Mock.Of<IFileSystem>(),
        Mock.Of<ILibraryManager>(),
        Mock.Of<IExternalDataManager>(),
        Mock.Of<IItemRepository>())
    {
        public void UpdateFromChildren(Playlist playlist, IReadOnlyList<BaseItem> children)
            => UpdateMetadataFromChildren(playlist, children, true, ItemUpdateType.None);
    }
}
