using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.Music;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Manager;

public class AlbumPremiereDateTests
{
    // How a song without a date tag was saved west of UTC: DateTime.MinValue taken as local time, stored as UTC.
    private static readonly DateTime _missingDate = new(1, 1, 1, 5, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _realDate = new(1984, 10, 29, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void UpdateFromSongs_OneSongWithoutADate_TakesTheDateOfTheOthers()
    {
        var album = UpdateFromSongs(new MusicAlbum(), _missingDate, _realDate, null);

        Assert.Equal(_realDate, album.PremiereDate);
        Assert.Equal(1984, album.ProductionYear);
    }

    [Fact]
    public void UpdateFromSongs_NoSongHasADate_KeepsTheAlbumsOwn()
    {
        var album = UpdateFromSongs(new MusicAlbum { PremiereDate = _realDate, ProductionYear = 1984 }, _missingDate, _missingDate);

        Assert.Equal(_realDate, album.PremiereDate);
        Assert.Equal(1984, album.ProductionYear);
    }

    [Fact]
    public void UpdateFromSongs_NoSongHasADate_ClearsAYearOneAlbum()
    {
        var album = UpdateFromSongs(new MusicAlbum { PremiereDate = _missingDate, ProductionYear = 1 }, _missingDate, null);

        Assert.Null(album.PremiereDate);
        Assert.Null(album.ProductionYear);
    }

    [Fact]
    public void UpdateFromSongs_SeveralDates_TakesTheEarliest()
    {
        var album = UpdateFromSongs(new MusicAlbum(), _realDate.AddYears(3), _realDate, _realDate.AddDays(1));

        Assert.Equal(_realDate, album.PremiereDate);
    }

    private static MusicAlbum UpdateFromSongs(MusicAlbum album, params DateTime?[] songDates)
    {
        new TestAlbumMetadataService().UpdateFromChildren(album, songDates.Select(d => new Audio { PremiereDate = d }).ToList<BaseItem>());
        return album;
    }

    private sealed class TestAlbumMetadataService : AlbumMetadataService
    {
        public TestAlbumMetadataService()
            : base(
                Mock.Of<IServerConfigurationManager>(),
                NullLogger<AlbumMetadataService>.Instance,
                Mock.Of<IProviderManager>(),
                Mock.Of<IFileSystem>(),
                Mock.Of<ILibraryManager>(),
                Mock.Of<IExternalDataManager>(),
                Mock.Of<IItemRepository>())
        {
        }

        public void UpdateFromChildren(MusicAlbum album, IReadOnlyList<BaseItem> children)
            => UpdateMetadataFromChildren(album, children, true, ItemUpdateType.None);
    }
}
