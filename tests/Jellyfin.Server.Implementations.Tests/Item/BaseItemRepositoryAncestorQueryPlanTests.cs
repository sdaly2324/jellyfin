using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using Emby.Server.Implementations.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// A query for everything under a folder (AncestorIds: what LibraryManager makes of Parent + Recursive) must start
/// from the folder's own AncestorIds rows. Written as a correlated EXISTS, SQLite scanned the whole BaseItems table
/// and checked each row: 5.5-6.0 s for one 68-photo album on a 337,763-row library (live, 2026-12-21), once per album
/// cover during a scan, so a 223k-photo library scanned at ~4 photos/s. As Id IN (subquery): 0.005 s.
/// </summary>
public sealed class BaseItemRepositoryAncestorQueryPlanTests : SqliteDbTestFixture
{
    private static readonly Guid _libraryId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid _albumId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid _otherAlbumId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static readonly CommandCapture _capture = new();

    private readonly BaseItemRepository _repository;
    private readonly List<Guid> _albumPhotoIds = [];

    public BaseItemRepositoryAncestorQueryPlanTests()
        : base(_capture)
    {
        var itemTypeLookup = new ItemTypeLookup();
        _repository = CreateBaseItemRepository(itemTypeLookup);
        var folderType = itemTypeLookup.BaseItemKindNames[BaseItemKind.Folder]!;
        var albumType = itemTypeLookup.BaseItemKindNames[BaseItemKind.PhotoAlbum]!;
        var photoType = itemTypeLookup.BaseItemKindNames[BaseItemKind.Photo]!;

        using var ctx = CreateDbContext();
        var library = Add(ctx, _libraryId, folderType, "Photos", true, null);
        var album = Add(ctx, _albumId, albumType, "Album", true, library);
        var otherAlbum = Add(ctx, _otherAlbumId, albumType, "Other album", true, library);
        Link(ctx, album, library);
        Link(ctx, otherAlbum, library);
        for (var i = 0; i < 3; i++)
        {
            var photo = Add(ctx, Guid.NewGuid(), photoType, $"Photo {i}", false, album);
            Link(ctx, photo, album);
            Link(ctx, photo, library);
            _albumPhotoIds.Add(photo.Id);
        }

        var stranger = Add(ctx, Guid.NewGuid(), photoType, "A photo elsewhere", false, otherAlbum);
        Link(ctx, stranger, otherAlbum);
        Link(ctx, stranger, library);
        ctx.SaveChanges();
    }

    [Fact]
    public void GetItemList_UnderAFolder_ReturnsOnlyItsDescendants()
    {
        var result = _repository.GetItemList(UnderTheAlbum());

        Assert.Equal(_albumPhotoIds.Order(), result.Select(i => i.Id).Order());
    }

    [Fact]
    public void GetItemList_UnderAFolder_StartsFromTheFolderAndNeverScansEveryItem()
    {
        _capture.Commands.Clear();
        _repository.GetItemList(UnderTheAlbum());

        var command = Assert.Single(_capture.Commands, c => c.Text.Contains("AncestorIds", StringComparison.Ordinal));
        var plan = ExplainQueryPlan(command);

        Assert.Contains(plan, line => line.Contains("IX_AncestorIds_ParentItemId", StringComparison.Ordinal));
        // EF Core names the outer BaseItems "b"; "SCAN b" is SQLite reading every row of it.
        Assert.DoesNotContain(plan, line => line == "SCAN b");
    }

    // The album-cover query (BaseFolderImageProvider.GetItemsWithImages) without its image filter: the seeded photos
    // have no images.
    private static InternalItemsQuery UnderTheAlbum() => new()
    {
        AncestorIds = [_albumId],
        OrderBy = [(ItemSortBy.IsFolder, SortOrder.Ascending), (ItemSortBy.SortName, SortOrder.Ascending)]
    };

    private List<string> ExplainQueryPlan(CapturedCommand command)
    {
        using var ctx = CreateDbContext();
        var connection = ctx.Database.GetDbConnection(); // the fixture's in-memory connection, already open
        using var explain = connection.CreateCommand();
        explain.CommandText = "EXPLAIN QUERY PLAN " + command.Text;
        foreach (var (name, value) in command.Parameters)
        {
            var parameter = explain.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            explain.Parameters.Add(parameter);
        }

        var details = new List<string>();
        using var reader = explain.ExecuteReader();
        while (reader.Read())
        {
            details.Add(reader.GetString(3));
        }

        return details;
    }

    private static BaseItemEntity Add(Jellyfin.Database.Implementations.JellyfinDbContext ctx, Guid id, string type, string name, bool isFolder, BaseItemEntity? parent)
    {
        var item = new BaseItemEntity
        {
            Id = id,
            Type = type,
            Name = name,
            SortName = name,
            Path = "/photos/" + name,
            ParentId = parent?.Id,
            TopParentId = _libraryId,
            PresentationUniqueKey = id.ToString("N"),
            IsFolder = isFolder,
            IsVirtualItem = false
        };
        ctx.BaseItems.Add(item);
        return item;
    }

    private static void Link(Jellyfin.Database.Implementations.JellyfinDbContext ctx, BaseItemEntity item, BaseItemEntity ancestor)
        => ctx.AncestorIds.Add(new AncestorId { ItemId = item.Id, Item = item, ParentItemId = ancestor.Id, ParentItem = ancestor });

    private sealed record CapturedCommand(string Text, IReadOnlyList<(string Name, object? Value)> Parameters);

    private sealed class CommandCapture : DbCommandInterceptor
    {
        public List<CapturedCommand> Commands { get; } = [];

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Commands.Add(new CapturedCommand(
                command.CommandText,
                command.Parameters.Cast<DbParameter>().Select(p => (p.ParameterName, p.Value)).ToList()));
            return result;
        }
    }
}
