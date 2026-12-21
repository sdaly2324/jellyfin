using System;
using System.Collections.Generic;
using System.Linq;
using Emby.Server.Implementations.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// A library page (first 100 photos by name / date added, with the total) and Shuffle's first 50 must read the library
/// straight from its rows. A SELECT DISTINCT over every BaseItems column (Data included) made SQLite copy every row of
/// the library into a temporary result first: 6-13 s per page on live's 223,015-photo library (2026-12-21), however
/// warm the cache.
/// </summary>
public sealed class BaseItemRepositoryLibraryPageQueryTests : SqliteDbTestFixture
{
    private static readonly Guid _libraryId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid _otherLibraryId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static readonly SqlCommandCapture _capture = new();

    private readonly BaseItemRepository _repository;
    private readonly string _photoType;
    private readonly Dictionary<string, Guid> _libraryPhotoIds = [];

    public BaseItemRepositoryLibraryPageQueryTests()
        : base(_capture)
    {
        var itemTypeLookup = new ItemTypeLookup();
        _repository = CreateBaseItemRepository(itemTypeLookup);
        _photoType = itemTypeLookup.BaseItemKindNames[BaseItemKind.Photo]!;

        using var ctx = CreateDbContext();
        foreach (var name in new[] { "Charlie", "Alpha", "Bravo" })
        {
            _libraryPhotoIds[name] = Add(ctx, name, _libraryId).Id;
        }

        Add(ctx, "Aardvark in another library", _otherLibraryId);
        ctx.SaveChanges();
    }

    [Fact]
    public void GetItems_LibraryPage_ReturnsTheFirstPageInNameOrderAndTheLibraryTotal()
    {
        var result = _repository.GetItems(LibraryPage(ItemSortBy.SortName, limit: 2));

        Assert.Equal([_libraryPhotoIds["Alpha"], _libraryPhotoIds["Bravo"]], result.Items.Select(i => i.Id));
        Assert.Equal(3, result.TotalRecordCount);
    }

    [Fact]
    public void GetItemList_Shuffle_ReturnsPhotosOfTheLibraryOnly()
    {
        var result = _repository.GetItemList(LibraryPage(ItemSortBy.Random, limit: 50));

        Assert.Equal(_libraryPhotoIds.Values.Order(), result.Select(i => i.Id).Order());
    }

    [Theory]
    [InlineData(ItemSortBy.SortName)]
    [InlineData(ItemSortBy.DateCreated)]
    public void GetItems_LibraryPage_ReadsTheLibraryWithoutCopyingItsRowsFirst(ItemSortBy sortBy)
    {
        _capture.Commands.Clear();
        _repository.GetItems(LibraryPage(sortBy, limit: 2));

        var count = Assert.Single(_capture.Commands, c => c.Text.Contains("COUNT(*)", StringComparison.Ordinal));
        var page = Assert.Single(_capture.Commands, c => c.Text.Contains("LIMIT", StringComparison.Ordinal));
        AssertNoCopyOfTheRows(count);

        // The page itself is a sub-select EF joins user data and images onto, so its plan holds one CO-ROUTINE: the
        // page's own rows, cut at the LIMIT. What must be gone is the DISTINCT copy of the whole library under it.
        Assert.DoesNotContain("SELECT DISTINCT", page.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void GetItemList_Shuffle_ReadsTheLibraryWithoutCopyingItsRowsFirst()
    {
        _capture.Commands.Clear();
        _repository.GetItemList(LibraryPage(ItemSortBy.Random, limit: 50));

        AssertNoCopyOfTheRows(Assert.Single(_capture.Commands, c => c.Text.Contains("LIMIT", StringComparison.Ordinal)));
    }

    // What the library page asks for: ParentId = the library + Recursive + IncludeItemTypes=Photo, which
    // LibraryManager turns into TopParentIds.
    private InternalItemsQuery LibraryPage(ItemSortBy sortBy, int limit) => new()
    {
        TopParentIds = [_libraryId],
        IncludeItemTypes = [BaseItemKind.Photo],
        Recursive = true,
        OrderBy = [(sortBy, SortOrder.Ascending), (ItemSortBy.SortName, SortOrder.Ascending)],
        Limit = limit,
        EnableTotalRecordCount = true
    };

    // "CO-ROUTINE" is SQLite building a subquery's whole result (every row of the library, all columns) before the
    // outer query can sort, count or stop at the LIMIT.
    private void AssertNoCopyOfTheRows(CapturedCommand command)
    {
        using var ctx = CreateDbContext();
        var plan = SqlCommandCapture.ExplainQueryPlan(ctx.Database.GetDbConnection(), command); // the fixture's open connection
        Assert.DoesNotContain(plan, line => line.StartsWith("CO-ROUTINE", StringComparison.Ordinal));
    }

    private BaseItemEntity Add(Jellyfin.Database.Implementations.JellyfinDbContext ctx, string name, Guid topParentId)
    {
        var id = Guid.NewGuid();
        var item = new BaseItemEntity
        {
            Id = id,
            Type = _photoType,
            Name = name,
            SortName = name,
            Path = "/photos/" + name,
            TopParentId = topParentId,
            PresentationUniqueKey = id.ToString("N"),
            DateCreated = DateTime.UtcNow,
            IsFolder = false,
            IsVirtualItem = false
        };
        ctx.BaseItems.Add(item);
        return item;
    }
}
