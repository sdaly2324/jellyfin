using System;
using System.Collections.Generic;
using System.Linq;
using Emby.Server.Implementations.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// The choices a library's filter menu offers. Tags and genres must be looked up from the tags and genres, of which
/// there are few, not by listing every item of the library first: 22.9 s for the tags of 900,000 photos on live against
/// 1.0 s (2026-12-31). Years and ratings each read every item, so one read must give both.
/// </summary>
public sealed class BaseItemRepositoryFilterChoicesTests : SqliteDbTestFixture
{
    private static readonly Guid _libraryId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid _otherLibraryId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid _folderId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly SqlCommandCapture _capture = new();

    private readonly BaseItemRepository _repository;
    private readonly string _photoType;
    private readonly string _folderType;

    public BaseItemRepositoryFilterChoicesTests()
        : base(_capture)
    {
        var itemTypeLookup = new ItemTypeLookup();
        _repository = CreateBaseItemRepository(itemTypeLookup);
        _photoType = itemTypeLookup.BaseItemKindNames[BaseItemKind.Photo]!;
        _folderType = itemTypeLookup.BaseItemKindNames[BaseItemKind.Folder]!;

        using var ctx = CreateDbContext();
        var beach = Value(ctx, ItemValueType.Tags, "Beach");
        var family = Value(ctx, ItemValueType.Tags, "Family");
        var secret = Value(ctx, ItemValueType.Tags, "Secret");
        var elsewhere = Value(ctx, ItemValueType.Tags, "Elsewhere");
        var travel = Value(ctx, ItemValueType.Genre, "Travel");
        var hidden = Value(ctx, ItemValueType.Genre, "Hidden");

        var folder = Add(ctx, _folderId, _folderType, _libraryId, null, null);
        var inFolder = Add(ctx, Guid.NewGuid(), _photoType, _libraryId, 2012, "PG", beach, travel);
        ctx.AncestorIds.Add(new AncestorId { ItemId = inFolder.Id, Item = inFolder, ParentItemId = folder.Id, ParentItem = folder });
        Add(ctx, Guid.NewGuid(), _photoType, _libraryId, 2001, null, beach, family);
        Add(ctx, Guid.NewGuid(), _photoType, _libraryId, 2012, string.Empty);
        Add(ctx, Guid.NewGuid(), _photoType, _libraryId, 0, "G");
        Add(ctx, Guid.NewGuid(), _photoType, _libraryId, 1999, "R", secret, hidden);
        Add(ctx, Guid.NewGuid(), _photoType, _otherLibraryId, 1950, "NC-17", elsewhere);
        ctx.SaveChanges();
    }

    [Fact]
    public void GetQueryFiltersLegacy_OfALibrary_OffersEachOfItsValuesOnceInOrder()
    {
        var choices = _repository.GetQueryFiltersLegacy(Library());

        Assert.Equal([1999, 2001, 2012], choices.Years);
        Assert.Equal(["G", "PG", "R"], choices.OfficialRatings);
        Assert.Equal(["Beach", "Family", "Secret"], choices.Tags);
        Assert.Equal(["Hidden", "Travel"], choices.Genres);
    }

    [Fact]
    public void GetQueryFiltersLegacy_ForAUserWithABlockedTag_OffersNothingOnlyBlockedItemsHave()
    {
        var query = Library();
        query.ExcludeInheritedTags = ["Secret"];

        var choices = _repository.GetQueryFiltersLegacy(query);

        Assert.Equal([2001, 2012], choices.Years);
        Assert.Equal(["G", "PG"], choices.OfficialRatings);
        Assert.Equal(["Beach", "Family"], choices.Tags);
        Assert.Equal(["Travel"], choices.Genres);
    }

    [Fact]
    public void GetQueryFiltersLegacy_OfAFolder_OffersOnlyWhatIsBelowIt()
    {
        var query = Library();
        query.AncestorIds = [_folderId];

        var choices = _repository.GetQueryFiltersLegacy(query);

        Assert.Equal([2012], choices.Years);
        Assert.Equal(["PG"], choices.OfficialRatings);
        Assert.Equal(["Beach"], choices.Tags);
        Assert.Equal(["Travel"], choices.Genres);
    }

    [Fact]
    public void GetQueryFiltersLegacy_TagsAndGenres_NeverListTheItemsOfTheLibrary()
    {
        _capture.Commands.Clear();
        _repository.GetQueryFiltersLegacy(Library());

        var searches = _capture.Commands.Where(ReadsItemValues).ToList();
        Assert.Equal(2, searches.Count);
        searches.ForEach(AssertLooksItemsUpById);
    }

    [Fact]
    public void GetTagNames_NeverListsTheItemsOfTheLibrary()
    {
        _capture.Commands.Clear();
        var tags = _repository.GetTagNames(Library());

        Assert.Equal(["Beach", "Family", "Secret"], tags);
        AssertLooksItemsUpById(Assert.Single(_capture.Commands, ReadsItemValues));
    }

    [Fact]
    public void GetQueryFiltersLegacy_YearsAndRatings_ReadTheLibraryOnce()
    {
        _capture.Commands.Clear();
        _repository.GetQueryFiltersLegacy(Library());

        Assert.Single(_capture.Commands, c => !ReadsItemValues(c));
    }

    private static bool ReadsItemValues(CapturedCommand command)
        => command.Text.Contains("ItemValuesMap", StringComparison.Ordinal);

    private void AssertLooksItemsUpById(CapturedCommand command)
    {
        using var ctx = CreateDbContext();
        var plan = SqlCommandCapture.ExplainQueryPlan(ctx.Database.GetDbConnection(), command); // the fixture's open connection
        var details = string.Join('\n', plan) + "\n" + command.Text;

        // EF Core names the library's items "b". Any index will do as long as it is given the item's Id: without it,
        // SQLite walks the library's items ("Type=? AND TopParentId=?") or every item of the server ("SCAN b").
        var itemStep = Assert.Single(plan, line => line.StartsWith("SEARCH b ", StringComparison.Ordinal) || line.StartsWith("SCAN b", StringComparison.Ordinal));
        Assert.True(itemStep.EndsWith("(Id=?)", StringComparison.Ordinal) || itemStep.EndsWith(" AND Id=?)", StringComparison.Ordinal), details);

        // The map's rows of one value come first. Given the ItemId too, they were looked up from the items instead.
        Assert.DoesNotContain(plan, line => line.EndsWith("(ItemValueId=? AND ItemId=?)", StringComparison.Ordinal));
    }

    // What the Folders tab of a home video library asks for.
    private static InternalItemsQuery Library() => new()
    {
        TopParentIds = [_libraryId],
        IncludeItemTypes = [BaseItemKind.Folder, BaseItemKind.Photo, BaseItemKind.PhotoAlbum, BaseItemKind.Video],
        Recursive = true
    };

    private static BaseItemEntity Add(JellyfinDbContext ctx, Guid id, string type, Guid library, int? year, string? rating, params IReadOnlyList<ItemValue> values)
    {
        var item = new BaseItemEntity
        {
            Id = id,
            Type = type,
            Name = id.ToString("N"),
            TopParentId = library,
            PresentationUniqueKey = id.ToString("N"),
            ProductionYear = year,
            OfficialRating = rating,
            IsVirtualItem = false
        };
        ctx.BaseItems.Add(item);
        foreach (var value in values)
        {
            ctx.ItemValuesMap.Add(new ItemValueMap { ItemId = item.Id, Item = item, ItemValueId = value.ItemValueId, ItemValue = value });
        }

        return item;
    }

    private static ItemValue Value(JellyfinDbContext ctx, ItemValueType type, string value)
    {
        var itemValue = new ItemValue { ItemValueId = Guid.NewGuid(), Type = type, Value = value, CleanValue = value.ToLowerInvariant() };
        ctx.ItemValues.Add(itemValue);
        return itemValue;
    }
}
