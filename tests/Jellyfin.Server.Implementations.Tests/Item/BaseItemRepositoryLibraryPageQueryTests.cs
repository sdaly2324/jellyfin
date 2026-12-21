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
/// warm the cache. The page's total must be counted from the library's filtered index, not by reading every row.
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

        var counts = _capture.Commands.Where(c => c.Text.Contains("COUNT(*)", StringComparison.Ordinal)).ToList();
        var page = Assert.Single(_capture.Commands, c => c.Text.Contains("LIMIT", StringComparison.Ordinal));
        Assert.NotEmpty(counts);
        counts.ForEach(AssertNoCopyOfTheRows);

        // The page itself is a sub-select EF joins user data and images onto, so its plan holds one CO-ROUTINE: the
        // page's own rows, cut at the LIMIT. What must be gone is the DISTINCT copy of the whole library under it.
        Assert.DoesNotContain("SELECT DISTINCT", page.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void GetItems_LibraryTotal_CountsThroughTheFilteredIndexWithoutReadingEveryRow()
    {
        _capture.Commands.Clear();
        _repository.GetItems(LibraryPage(ItemSortBy.SortName, limit: 2));

        // IX_BaseItems_TopParentId_Type_IsVirtualItem holds only items with no PrimaryVersionId that are not owned
        // non-extras: the library's visible items, counted from the index. A count SQLite can't match to it reads
        // every row of the library instead: 2.2 s of a 2.4 s page on dev's 250,000-photo library (2026-12-21).
        var plans = _capture.Commands.Where(c => c.Text.Contains("COUNT(*)", StringComparison.Ordinal)).Select(QueryPlan);
        Assert.Contains(plans, plan => plan.Any(line => line.Contains("USING INDEX IX_BaseItems_TopParentId_Type_IsVirtualItem ", StringComparison.Ordinal)));
    }

    [Fact]
    public void GetItems_LibraryTotal_CountsItemsWithNoPrimaryVersionWithoutTheAlternateVersionCheck()
    {
        _capture.Commands.Clear();
        _repository.GetItems(LibraryPage(ItemSortBy.SortName, limit: 2));

        // An item with no PrimaryVersionId always passes "PrimaryVersionId IS NULL OR NOT EXISTS (its primary in this
        // library)", yet SQLite paid for the clause on every row: 330 ms vs 60 ms for 250,000 photos on dev (2026-12-21).
        var count = Assert.Single(
            _capture.Commands,
            c => c.Text.Contains("COUNT(*)", StringComparison.Ordinal) && c.Text.Contains("\"PrimaryVersionId\" IS NULL", StringComparison.Ordinal) && !c.Text.Contains("\"PrimaryVersionId\" IS NOT NULL", StringComparison.Ordinal));
        Assert.DoesNotContain("EXISTS", count.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void GetItems_LibraryTotal_HidesAlternateVersionsOfThisLibraryAndCountsTheRest()
    {
        using (var ctx = CreateDbContext())
        {
            // An alternate of Alpha (same library) hides behind it; one whose primary is in another library shows.
            Add(ctx, "Alpha alternate", _libraryId).PrimaryVersionId = _libraryPhotoIds["Alpha"];
            var elsewhere = Add(ctx, "Primary elsewhere", _otherLibraryId);
            Add(ctx, "Alternate of a primary elsewhere", _libraryId).PrimaryVersionId = elsewhere.Id;
            ctx.SaveChanges();
        }

        var result = _repository.GetItems(LibraryPage(ItemSortBy.SortName, limit: 2));

        Assert.Equal(4, result.TotalRecordCount);
    }

    [Fact]
    public void GetItemList_Shuffle_ReadsTheLibraryWithoutCopyingItsRowsFirst()
    {
        _capture.Commands.Clear();
        _repository.GetItemList(LibraryPage(ItemSortBy.Random, limit: 50));

        AssertNoCopyOfTheRows(Assert.Single(_capture.Commands, c => c.Text.Contains("LIMIT", StringComparison.Ordinal)));
    }

    [Fact]
    public void GetItems_DateAddedPage_MergesVirtualAndRealItemsNewestFirst()
    {
        var library = Guid.NewGuid();
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        Dictionary<string, Guid> ids;
        using (var ctx = CreateDbContext())
        {
            ids = new Dictionary<string, Guid>
            {
                ["Old"] = Add(ctx, "Old", library, day, isVirtual: false).Id,
                ["Middle virtual"] = Add(ctx, "Middle virtual", library, day.AddDays(1), isVirtual: true).Id,
                ["New"] = Add(ctx, "New", library, day.AddDays(2), isVirtual: false).Id,
                ["Newest virtual"] = Add(ctx, "Newest virtual", library, day.AddDays(3), isVirtual: true).Id,
            };
            ctx.SaveChanges();
        }

        var result = _repository.GetItems(DateAddedPage(library, startIndex: 1, limit: 2));

        Assert.Equal([ids["New"], ids["Middle virtual"]], result.Items.Select(i => i.Id));
        Assert.Equal(4, result.TotalRecordCount);
        Assert.Equal(
            [ids["Middle virtual"], ids["Old"]],
            _repository.GetItemList(DateAddedPage(library, startIndex: 2, limit: 5)).Select(i => i.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GetItems_DateAddedPage_ReadsInDateOrderFromTheLibrarysDateIndex(bool withTotal)
    {
        _capture.Commands.Clear();
        var page = DateAddedPage(_libraryId, startIndex: 0, limit: 2);
        page.EnableTotalRecordCount = withTotal;
        if (withTotal)
        {
            _repository.GetItems(page);
        }
        else
        {
            _repository.GetItemList(page);
        }

        // With no IsVirtualItem filter the (TopParentId, Type, IsVirtualItem, DateCreated) index can't give date
        // order, so SQLite read and sorted every row of the library for 100 of them: ~0.6 s (3.2 s cold) on dev's
        // 250,000 photos vs 13-63 ms read per IsVirtualItem value from that index (2026-12-21).
        var command = Assert.Single(_capture.Commands, c => c.Text.Contains("LIMIT", StringComparison.Ordinal));
        var plan = QueryPlan(command);
        Assert.True(
            plan.Any(line => line.Contains("USING INDEX IX_BaseItems_TopParentId_Type_IsVirtualItem_DateCreated ", StringComparison.Ordinal)),
            string.Join('\n', plan) + "\n" + command.Text);
    }

    // The web's date-added library page: newest first, ties by name descending.
    private static InternalItemsQuery DateAddedPage(Guid library, int startIndex, int limit) => new()
    {
        TopParentIds = [library],
        IncludeItemTypes = [BaseItemKind.Photo],
        Recursive = true,
        OrderBy = [(ItemSortBy.DateCreated, SortOrder.Descending), (ItemSortBy.SortName, SortOrder.Descending)],
        StartIndex = startIndex,
        Limit = limit,
        EnableTotalRecordCount = true
    };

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
        => Assert.DoesNotContain(QueryPlan(command), line => line.StartsWith("CO-ROUTINE", StringComparison.Ordinal));

    private List<string> QueryPlan(CapturedCommand command)
    {
        using var ctx = CreateDbContext();
        return SqlCommandCapture.ExplainQueryPlan(ctx.Database.GetDbConnection(), command); // the fixture's open connection
    }

    private BaseItemEntity Add(Jellyfin.Database.Implementations.JellyfinDbContext ctx, string name, Guid topParentId, DateTime dateCreated, bool isVirtual)
    {
        var item = Add(ctx, name, topParentId);
        item.DateCreated = dateCreated;
        item.IsVirtualItem = isVirtual;
        return item;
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
