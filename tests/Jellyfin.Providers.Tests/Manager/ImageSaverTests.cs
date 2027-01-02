using System;
using System.IO;
using System.Net.Mime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.Manager;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Manager;

/// <summary>
/// Saves to real files: what is left on disk when a save is cut off is the point of these tests.
/// </summary>
[Collection("LibraryManagerTests")]
public sealed class ImageSaverTests : IDisposable
{
    private const string OldPicture = "the good picture that was already there";
    private const string NewPicture = "the new picture";
    private const int BytesBeforeTheBreak = 7;

    private readonly string _testFolder = Directory.CreateTempSubdirectory("jellyfin-imagesaver-").FullName;
    private readonly string _mediaFolder;
    private readonly string _metadataFolder;
    private readonly string _metadataPicturePath;
    private readonly ServerConfiguration _configuration = new() { ImageSavingConvention = ImageSavingConvention.Legacy };
    private readonly ImageSaver _imageSaver;

    public ImageSaverTests()
    {
        _mediaFolder = Directory.CreateDirectory(Path.Combine(_testFolder, "media")).FullName;
        _metadataFolder = Directory.CreateDirectory(Path.Combine(_testFolder, "metadata")).FullName;
        _metadataPicturePath = Path.Combine(_metadataFolder, "poster.jpg");

        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(f => f.GetFileInfo(It.IsAny<string>()))
            .Returns((string path) => new FileSystemMetadata { FullName = path, Exists = File.Exists(path) });
        fileSystem.Setup(f => f.SetAttributes(It.IsAny<string>(), false, false))
            .Callback((string path, bool _, bool _) =>
            {
                if (File.Exists(path))
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                }
            });

        var config = Mock.Of<IServerConfigurationManager>(c =>
            c.Configuration == _configuration
            && c.GetConfiguration("xbmcmetadata") == (object)new XbmcMetadataOptions { EnableExtraThumbsDuplication = true });

        BaseItem.FileSystem = fileSystem.Object;
        BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();

        _imageSaver = new ImageSaver(config, Mock.Of<ILibraryMonitor>(), fileSystem.Object, NullLogger.Instance);
    }

    public void Dispose()
    {
        foreach (var file in Directory.GetFiles(_testFolder, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_testFolder, true);
    }

    [Fact]
    public async Task SaveImage_AlreadyCancelled_KeepsTheOldPicture()
    {
        await File.WriteAllTextAsync(_metadataPicturePath, OldPicture, TestContext.Current.CancellationToken);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => SavePrimary(CreateMetadataItem(), new MemoryStream(Encoding.UTF8.GetBytes(NewPicture)), cancellation.Token));

        AssertOnlyPicture(_metadataPicturePath, OldPicture);
    }

    [Fact]
    public async Task SaveImage_CancelledPartway_KeepsTheOldPicture()
    {
        await File.WriteAllTextAsync(_metadataPicturePath, OldPicture, TestContext.Current.CancellationToken);
        using var cancellation = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => SavePrimary(CreateMetadataItem(), new BreakingStream(NewPicture, cancellation.Cancel), cancellation.Token));

        AssertOnlyPicture(_metadataPicturePath, OldPicture);
    }

    [Fact]
    public async Task SaveImage_SourceBreaksOff_KeepsTheOldPicture()
    {
        await File.WriteAllTextAsync(_metadataPicturePath, OldPicture, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<IOException>(
            () => SavePrimary(CreateMetadataItem(), new BreakingStream(NewPicture, ThrowConnectionDropped), CancellationToken.None));

        AssertOnlyPicture(_metadataPicturePath, OldPicture);
    }

    [Fact]
    public async Task SaveImage_CancelledWithNoOldPicture_LeavesNoFile()
    {
        using var cancellation = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => SavePrimary(CreateMetadataItem(), new BreakingStream(NewPicture, cancellation.Cancel), cancellation.Token));

        Assert.Empty(Directory.GetFileSystemEntries(_metadataFolder));
    }

    [Fact]
    public async Task SaveImage_FirstFolderFailsPartway_SavesTheWholePictureInTheOther()
    {
        var item = CreateMediaItem();

        await SavePrimary(item, new BreakingStream(NewPicture, ThrowConnectionDropped), CancellationToken.None);

        AssertOnlyPicture(_metadataPicturePath, NewPicture);
        Assert.Equal(_metadataPicturePath, item.GetImagePath(ImageType.Primary, 0));
    }

    [Fact]
    public async Task SaveImage_FirstFolderRefusesTheFile_SavesInTheOther()
    {
        // A folder where the picture should go: opening it for writing is refused before anything is read.
        Directory.CreateDirectory(Path.Combine(_mediaFolder, "folder.jpg"));
        var item = CreateMediaItem();

        await SavePrimary(item, new MemoryStream(Encoding.UTF8.GetBytes(NewPicture)), CancellationToken.None);

        AssertOnlyPicture(_metadataPicturePath, NewPicture);
        Assert.Equal(_metadataPicturePath, item.GetImagePath(ImageType.Primary, 0));
    }

    [Fact]
    public async Task SaveImage_FirstFolderRefusesAForwardOnlySource_SavesInTheOther()
    {
        Directory.CreateDirectory(Path.Combine(_mediaFolder, "folder.jpg"));

        await SavePrimary(CreateMediaItem(), new ForwardOnlyStream(NewPicture), CancellationToken.None);

        AssertOnlyPicture(_metadataPicturePath, NewPicture);
    }

    [Fact]
    public async Task SaveImage_ForwardOnlySourceToTwoPlaces_SavesTheWholePictureInBoth()
    {
        // A second backdrop, with the copy for Kodi's extrathumbs folder on.
        _configuration.ImageSavingConvention = ImageSavingConvention.Compatible;

        await _imageSaver.SaveImage(
            CreateMediaItem(),
            new ForwardOnlyStream(NewPicture),
            MediaTypeNames.Image.Jpeg,
            ImageType.Backdrop,
            1,
            CancellationToken.None);

        AssertOnlyPicture(Path.Combine(_mediaFolder, "extrafanart", "fanart1.jpg"), NewPicture);
        AssertOnlyPicture(Path.Combine(_mediaFolder, "extrathumbs", "thumb1.jpg"), NewPicture);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(FileAttributes.Normal)]
    [InlineData(FileAttributes.ReadOnly)]
    [InlineData(FileAttributes.Hidden)]
    public async Task SaveImage_Completed_ReplacesTheOldPicture(FileAttributes? oldPictureAttributes)
    {
        if (oldPictureAttributes.HasValue)
        {
            await File.WriteAllTextAsync(_metadataPicturePath, OldPicture, TestContext.Current.CancellationToken);
            File.SetAttributes(_metadataPicturePath, oldPictureAttributes.Value);
        }

        var item = CreateMetadataItem();

        await SavePrimary(item, new MemoryStream(Encoding.UTF8.GetBytes(NewPicture)), CancellationToken.None);

        AssertOnlyPicture(_metadataPicturePath, NewPicture);
        Assert.Equal(_metadataPicturePath, item.GetImagePath(ImageType.Primary, 0));
    }

    private static void ThrowConnectionDropped() => throw new IOException("The connection dropped.");

    private static void AssertOnlyPicture(string path, string picture)
    {
        Assert.Equal(picture, File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(Path.GetDirectoryName(path)!));
    }

    private Task SavePrimary(BaseItem item, Stream source, CancellationToken cancellationToken)
        => _imageSaver.SaveImage(item, source, MediaTypeNames.Image.Jpeg, ImageType.Primary, null, cancellationToken);

    // Like a library's own card: no media folder, so its picture goes to Jellyfin's metadata folder.
    private PictureFolder CreateMetadataItem() => new(_metadataFolder);

    // Saves beside the media first, and in the metadata folder when that fails.
    private PictureFolder CreateMediaItem() => new(_metadataFolder) { Path = _mediaFolder };

    private sealed class PictureFolder(string metadataFolder) : Folder
    {
        public override string GetInternalMetadataPath() => metadataFolder;

        public override bool IsSaveLocalMetadataEnabled() => true;
    }

    /// <summary>
    /// A picture that can be read once, like a download.
    /// </summary>
    private sealed class ForwardOnlyStream(string picture) : MemoryStream(Encoding.UTF8.GetBytes(picture))
    {
        public override bool CanSeek => false;

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
    }

    /// <summary>
    /// A seekable picture that runs an action once, after its first few bytes were read.
    /// </summary>
    private sealed class BreakingStream(string picture, Action breakOff) : MemoryStream(Encoding.UTF8.GetBytes(picture))
    {
        private bool _hasBroken;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_hasBroken)
            {
                if (Position >= BytesBeforeTheBreak)
                {
                    _hasBroken = true;
                    breakOff();
                }
                else
                {
                    buffer = buffer[..Math.Min(buffer.Length, BytesBeforeTheBreak - (int)Position)];
                }
            }

            return base.ReadAsync(buffer, cancellationToken);
        }
    }
}
