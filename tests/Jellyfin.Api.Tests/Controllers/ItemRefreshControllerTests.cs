using System;
using Jellyfin.Api.Controllers;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Tasks;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Controllers;

[Collection("LibraryManagerTests")]
public sealed class ItemRefreshControllerTests : IDisposable
{
    private const string ScanAllLibrariesKey = "RefreshLibrary";

    private readonly Mock<ILibraryManager> _libraryManager = new();
    private readonly Mock<IProviderManager> _providerManager = new();
    private readonly Mock<ITaskManager> _taskManager = new();
    private readonly ILibraryManager? _previousLibraryManager;
    private readonly IProviderManager? _previousProviderManager;
    private readonly ItemRefreshController _subject;

    public ItemRefreshControllerTests()
    {
        // A library reads its scan progress through BaseItem's process-wide statics; restored in Dispose.
        _previousLibraryManager = BaseItem.LibraryManager;
        _previousProviderManager = BaseItem.ProviderManager;
        BaseItem.LibraryManager = _libraryManager.Object;
        BaseItem.ProviderManager = _providerManager.Object;

        _taskManager.Setup(i => i.ScheduledTasks).Returns(Array.Empty<IScheduledTaskWorker>());

        _subject = new ItemRefreshController(
            _libraryManager.Object,
            _providerManager.Object,
            Mock.Of<IFileSystem>(),
            _taskManager.Object);
    }

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager!;
        BaseItem.ProviderManager = _previousProviderManager!;
    }

    [Fact]
    public void CancelRefresh_ItemInRefreshQueue_CancelsItThere()
    {
        var itemId = Guid.NewGuid();
        _providerManager.Setup(i => i.CancelRefresh(itemId)).Returns(true);
        AddScanAllTask(TaskState.Running);

        var result = _subject.CancelRefresh(itemId);

        Assert.IsType<NoContentResult>(result);
        _taskManager.Verify(i => i.Cancel(It.IsAny<IScheduledTaskWorker>()), Times.Never);
    }

    [Fact]
    public void CancelRefresh_LibraryScanningUnderScanAll_CancelsTheScanAllTask()
    {
        var library = AddLibrary(refreshProgress: 42);
        var scanAll = AddScanAllTask(TaskState.Running);

        var result = _subject.CancelRefresh(library.Id);

        Assert.IsType<NoContentResult>(result);
        _taskManager.Verify(i => i.Cancel(scanAll), Times.Once);
    }

    [Fact]
    public void CancelRefresh_LibraryScanningWhileScanAllIdle_ReturnsNotFound()
    {
        var library = AddLibrary(refreshProgress: 42);
        AddScanAllTask(TaskState.Idle);

        var result = _subject.CancelRefresh(library.Id);

        Assert.IsType<NotFoundResult>(result);
        _taskManager.Verify(i => i.Cancel(It.IsAny<IScheduledTaskWorker>()), Times.Never);
    }

    [Fact]
    public void CancelRefresh_LibraryNotScanningWhileScanAllRuns_ReturnsNotFound()
    {
        // Scan All hasn't reached this library (or is done with it): nothing of it to stop.
        var library = AddLibrary(refreshProgress: null);
        AddScanAllTask(TaskState.Running);

        var result = _subject.CancelRefresh(library.Id);

        Assert.IsType<NotFoundResult>(result);
        _taskManager.Verify(i => i.Cancel(It.IsAny<IScheduledTaskWorker>()), Times.Never);
    }

    [Fact]
    public void CancelRefresh_FolderThatIsNotALibrary_NeverStopsScanAll()
    {
        var folder = new Folder { Id = Guid.NewGuid() };
        _libraryManager.Setup(i => i.GetItemById(folder.Id)).Returns(folder);
        _providerManager.Setup(i => i.GetRefreshProgress(folder.Id)).Returns(42);
        AddScanAllTask(TaskState.Running);

        var result = _subject.CancelRefresh(folder.Id);

        Assert.IsType<NotFoundResult>(result);
        _taskManager.Verify(i => i.Cancel(It.IsAny<IScheduledTaskWorker>()), Times.Never);
    }

    [Fact]
    public void CancelRefresh_UnknownItem_ReturnsNotFound()
    {
        AddScanAllTask(TaskState.Running);

        var result = _subject.CancelRefresh(Guid.NewGuid());

        Assert.IsType<NotFoundResult>(result);
        _taskManager.Verify(i => i.Cancel(It.IsAny<IScheduledTaskWorker>()), Times.Never);
    }

    [Fact]
    public void CancelRefresh_LibraryWithSeveralFoldersOneScanning_CancelsTheScanAllTask()
    {
        var library = AddLibrary(refreshProgress: null);
        var scanningFolder = new Folder { Id = Guid.NewGuid() };
        _libraryManager.Setup(i => i.GetItemById(scanningFolder.Id)).Returns(scanningFolder);
        _providerManager.Setup(i => i.GetRefreshProgress(scanningFolder.Id)).Returns(10);
        library.PhysicalFolderIds = [.. library.PhysicalFolderIds, scanningFolder.Id];
        var scanAll = AddScanAllTask(TaskState.Running);

        var result = _subject.CancelRefresh(library.Id);

        Assert.IsType<NoContentResult>(result);
        _taskManager.Verify(i => i.Cancel(scanAll), Times.Once);
    }

    // A library as Scan All scans it: the progress is recorded under the library's folder on disk (one of its
    // PhysicalFolderIds), never under the library's own id - CollectionFolder.GetRefreshProgress averages its
    // folders'. Tests that faked progress under the library's id passed while the live cancel answered 404
    // (2026-12-16).
    private CollectionFolder AddLibrary(double? refreshProgress)
    {
        var physicalFolder = new Folder { Id = Guid.NewGuid() };
        _libraryManager.Setup(i => i.GetItemById(physicalFolder.Id)).Returns(physicalFolder);
        _providerManager.Setup(i => i.GetRefreshProgress(physicalFolder.Id)).Returns(refreshProgress);

        var library = new CollectionFolder { Id = Guid.NewGuid(), PhysicalFolderIds = [physicalFolder.Id] };
        _libraryManager.Setup(i => i.GetItemById(library.Id)).Returns(library);
        return library;
    }

    private IScheduledTaskWorker AddScanAllTask(TaskState state)
    {
        var otherTask = new Mock<IScheduledTaskWorker>();
        otherTask.Setup(i => i.ScheduledTask.Key).Returns("CleanCollectionsAndPlaylists");
        otherTask.Setup(i => i.State).Returns(TaskState.Running);

        var scanAll = new Mock<IScheduledTaskWorker>();
        scanAll.Setup(i => i.ScheduledTask.Key).Returns(ScanAllLibrariesKey);
        scanAll.Setup(i => i.State).Returns(state);

        _taskManager.Setup(i => i.ScheduledTasks).Returns(new[] { otherTask.Object, scanAll.Object });
        return scanAll.Object;
    }
}
