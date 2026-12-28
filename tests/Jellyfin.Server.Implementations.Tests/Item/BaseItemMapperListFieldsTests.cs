using System;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// Covers the lists <see cref="BaseItemMapper"/> stores as one text joined with '|'. An item without any is stored
/// with an empty text, which has to come back as an empty list: one blank entry looks like a value that is already
/// there, so a refresh never fills the field in.
/// </summary>
public class BaseItemMapperListFieldsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Map_StoredListIsEmpty_YieldsEmptyLists(string? stored)
    {
        var entity = CreateEntity(stored);

        var video = BaseItemMapper.Map(entity, new MusicVideo(), null);
        var album = Assert.IsType<MusicAlbum>(BaseItemMapper.Map(entity, new MusicAlbum(), null));

        Assert.Empty(video.Studios);
        Assert.Empty(video.Genres);
        Assert.Empty(video.Tags);
        Assert.Empty(video.ProductionLocations);
        Assert.Empty(album.Artists);
        Assert.Empty(album.AlbumArtists);
    }

    [Fact]
    public void Map_StoredListHasEntries_YieldsEachOfThem()
    {
        var entity = CreateEntity("One|Two");

        var video = BaseItemMapper.Map(entity, new MusicVideo(), null);
        var album = Assert.IsType<MusicAlbum>(BaseItemMapper.Map(entity, new MusicAlbum(), null));

        string[] expected = ["One", "Two"];
        Assert.Equal(expected, video.Studios);
        Assert.Equal(expected, video.Genres);
        Assert.Equal(expected, video.Tags);
        Assert.Equal(expected, video.ProductionLocations);
        Assert.Equal(expected, album.Artists);
        Assert.Equal(expected, album.AlbumArtists);
    }

    private static BaseItemEntity CreateEntity(string? stored) => new()
    {
        Id = Guid.NewGuid(),
        Type = "MediaBrowser.Controller.Entities.MusicVideo",
        Studios = stored,
        Genres = stored,
        Tags = stored,
        ProductionLocations = stored,
        Artists = stored,
        AlbumArtists = stored
    };
}
