using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// Saving an item that is already stored writes only the columns whose values changed. EF wrote every column of
/// the row, so SQLite rewrote every BaseItems index that names one (22 indexed columns), for each item of a scan:
/// 1.5-1.8 s per 1,000 photo rows vs 0.16-0.19 s for the columns a refresh changes (dev's DB, 2026-12-21).
/// </summary>
public sealed class ItemPersistenceUpdatedColumnsTests : SqliteDbTestFixture
{
    // Static so it can go to the fixture's constructor; xUnit runs one test of a class at a time.
    private static readonly SqlCommandCapture _capture = new();

    private readonly ItemPersistenceService _service;
    private readonly ILibraryManager? _previousLibraryManager;
    private readonly IServerConfigurationManager? _previousConfigurationManager;
    private readonly IRecordingsManager? _previousRecordingsManager;

    public ItemPersistenceUpdatedColumnsTests()
        : base(_capture)
    {
        // BaseItem resolves these through process-wide statics; restored in Dispose.
        _previousLibraryManager = BaseItem.LibraryManager;
        _previousConfigurationManager = BaseItem.ConfigurationManager;
        _previousRecordingsManager = Video.RecordingsManager;

        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(l => l.GetCollectionFolders(It.IsAny<BaseItem>())).Returns([]);
        BaseItem.LibraryManager = libraryManager.Object;

        var configurationManager = new Mock<IServerConfigurationManager>();
        configurationManager.Setup(c => c.Configuration).Returns(new ServerConfiguration());
        BaseItem.ConfigurationManager = configurationManager.Object;
        Video.RecordingsManager = new Mock<IRecordingsManager>().Object;

        _service = new ItemPersistenceService(
            CreateDbContextFactory(),
            new Mock<IServerApplicationHost>().Object,
            NullLogger<ItemPersistenceService>.Instance);
    }

    protected override void Dispose(bool disposing)
    {
        BaseItem.LibraryManager = _previousLibraryManager!;
        BaseItem.ConfigurationManager = _previousConfigurationManager!;
        Video.RecordingsManager = _previousRecordingsManager!;
        base.Dispose(disposing);
    }

    [Fact]
    public void SaveItems_StoredItemWithOneChangedColumn_UpdatesOnlyThatColumn()
    {
        var photo = CreatePhoto();
        _service.SaveItems([photo], CancellationToken.None);

        photo.Width = 1920;
        _capture.Commands.Clear();
        _service.SaveItems([photo], CancellationToken.None);

        var update = Assert.Single(_capture.Commands, c => c.Text.Contains("UPDATE \"BaseItems\"", StringComparison.Ordinal));
        // Data is the item's JSON (Width included): it changes with any property, and no index names it.
        Assert.Equal(["Data", "Width"], SetColumns(update.Text).Order(StringComparer.Ordinal));
        using var ctx = CreateDbContext();
        Assert.Equal(1920, ctx.BaseItems.Single(e => e.Id.Equals(photo.Id)).Width);
    }

    [Fact]
    public void SaveItems_StoredItemWithChangedIndexedColumns_WritesThem()
    {
        var photo = CreatePhoto();
        _service.SaveItems([photo], CancellationToken.None);

        photo.Name = "Renamed";
        photo.ForcedSortName = "Renamed";
        photo.PresentationUniqueKey = "renamed-key";
        _service.SaveItems([photo], CancellationToken.None);

        using var ctx = CreateDbContext();
        var stored = ctx.BaseItems.Single(e => e.Id.Equals(photo.Id));
        Assert.Equal("Renamed", stored.Name);
        Assert.Equal("renamed-key", stored.PresentationUniqueKey);
    }

    [Fact]
    public void SaveItems_StoredItemUnchanged_SendsNoUpdate()
    {
        var photo = CreatePhoto();
        _service.SaveItems([photo], CancellationToken.None);

        _capture.Commands.Clear();
        _service.SaveItems([photo], CancellationToken.None);

        Assert.DoesNotContain(_capture.Commands, c => c.Text.Contains("UPDATE \"BaseItems\"", StringComparison.Ordinal));
    }

    [Fact]
    public void SaveItems_StoredItemColumnClearedToNull_WritesTheNull()
    {
        var photo = CreatePhoto();
        photo.Overview = "An overview";
        _service.SaveItems([photo], CancellationToken.None);

        photo.Overview = null;
        _service.SaveItems([photo], CancellationToken.None);

        using var ctx = CreateDbContext();
        Assert.Null(ctx.BaseItems.Single(e => e.Id.Equals(photo.Id)).Overview);
    }

    private static Photo CreatePhoto() => new()
    {
        Id = Guid.NewGuid(),
        Name = "Photo",
        Path = "/photos/photo.jpg",
        Width = 640,
        Height = 360
    };

    // The column names of an UPDATE's SET list: `UPDATE "BaseItems" SET "A" = @p0, "B" = @p1 WHERE ...`.
    private static List<string> SetColumns(string sql)
    {
        var set = Regex.Match(sql, @"\bSET\s+(.*?)\s+WHERE\b", RegexOptions.Singleline).Groups[1].Value;
        return set.Split(',').Select(a => a.Split('=')[0].Trim().Trim('"')).ToList();
    }
}
