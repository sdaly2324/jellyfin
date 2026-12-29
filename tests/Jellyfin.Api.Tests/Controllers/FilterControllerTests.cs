using System;
using System.Linq;
using Jellyfin.Api.Controllers;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Controllers;

public class FilterControllerTests
{
    private const string MusicGenreName = "Metal";
    private const string MovieGenreName = "Comedy";

    private readonly Mock<ILibraryManager> _libraryManager = new();
    private readonly FilterController _subject;

    public FilterControllerTests()
    {
        _libraryManager.Setup(i => i.GetMusicGenres(It.IsAny<InternalItemsQuery>()))
            .Returns(GenreResult(new MusicGenre { Name = MusicGenreName }));
        _libraryManager.Setup(i => i.GetGenres(It.IsAny<InternalItemsQuery>()))
            .Returns(GenreResult(new Genre { Name = MovieGenreName }));
        _libraryManager.Setup(i => i.GetTagNames(It.IsAny<InternalItemsQuery>())).Returns([]);

        _subject = new FilterController(_libraryManager.Object, Mock.Of<IUserManager>(), Mock.Of<ILocalizationManager>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    [Theory]
    [InlineData(CollectionType.musicvideos)]
    [InlineData(CollectionType.music)]
    public void GetQueryFilters_AnyItemTypeInAMusicLibrary_ListsMusicGenres(CollectionType libraryType)
    {
        Assert.Equal(MusicGenreName, GetGenreName(libraryType));
    }

    [Fact]
    public void GetQueryFilters_FoldersAndClipsInAMusicVideoLibrary_ListsMusicGenres()
    {
        Assert.Equal(MusicGenreName, GetGenreName(CollectionType.musicvideos, BaseItemKind.Folder, BaseItemKind.MusicVideo));
    }

    [Theory]
    [InlineData(CollectionType.movies)]
    [InlineData(CollectionType.tvshows)]
    [InlineData(null)]
    public void GetQueryFilters_AnyItemTypeInAnotherLibrary_ListsMovieGenres(CollectionType? libraryType)
    {
        Assert.Equal(MovieGenreName, GetGenreName(libraryType));
    }

    [Fact]
    public void GetQueryFilters_OnlyMusicVideosAskedFor_ListsMusicGenresWithoutAParent()
    {
        var result = GetFilters(null, [BaseItemKind.MusicVideo]);

        Assert.Equal(MusicGenreName, Assert.Single(result.Genres!).Name);
    }

    [Fact]
    public void GetQueryFilters_NoParentAndNoItemType_ListsMovieGenres()
    {
        Assert.Equal(MovieGenreName, Assert.Single(GetFilters(null, []).Genres!).Name);
    }

    private static QueryResult<(BaseItem Item, ItemCounts ItemCounts)> GenreResult(BaseItem genre)
        => new([(genre, new ItemCounts())]);

    private string? GetGenreName(CollectionType? libraryType, params BaseItemKind[] includeItemTypes)
    {
        // A folder inside the library: only the library itself carries the type, the server looks it up.
        var folder = new Folder { Id = Guid.NewGuid() };
        _libraryManager.Setup(i => i.GetItemById<BaseItem>(folder.Id)).Returns(folder);
        _libraryManager.Setup(i => i.GetContentType(folder)).Returns(libraryType);

        return Assert.Single(GetFilters(folder.Id, includeItemTypes).Genres!).Name;
    }

    private QueryFilters GetFilters(Guid? parentId, BaseItemKind[] includeItemTypes)
        => _subject.GetQueryFilters(null, parentId, includeItemTypes, null, null, null, null, null, null, null).Value!;
}
