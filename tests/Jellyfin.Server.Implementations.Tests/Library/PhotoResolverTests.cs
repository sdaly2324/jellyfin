using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Emby.Naming.Common;
using Emby.Server.Implementations.Library.Resolvers;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library;

public class PhotoResolverTests
{
    private const string AlbumPath = "/photos/album";

    private static readonly NamingOptions _namingOptions = new();

    private readonly Mock<IFileSystem> _fileSystem = new();
    private readonly DirectoryService _directoryService;
    private readonly PhotoResolver _resolver;
    private FileSystemMetadata[] _albumEntries = [];

    public PhotoResolverTests()
    {
        _fileSystem
            .Setup(f => f.GetFileSystemEntries(It.IsAny<string>(), false))
            .Returns(() => _albumEntries);
        _directoryService = new DirectoryService(_fileSystem.Object);

        var imageProcessor = new Mock<IImageProcessor>();
        imageProcessor.Setup(p => p.SupportedInputFormats).Returns(["jpg", "jpeg", "png"]);

        _resolver = new PhotoResolver(imageProcessor.Object, _namingOptions, _directoryService);
    }

    [Theory]
    [InlineData("holiday.jpg", "holiday.jpg")]
    [InlineData("holiday.jpg", "holiday.jpg", "beach.png", "notes.txt")]
    [InlineData("holiday.jpg", "holiday.jpg", "clip.mp4")] // a video with another name does not claim the image
    public void Resolve_ImageNotBelongingToAVideo_IsAPhoto(string image, params string[] albumFiles)
    {
        SetAlbum(albumFiles);

        Assert.IsType<Photo>(Resolve(image, CollectionType.photos));
    }

    [Theory]
    [InlineData("movie.jpg", "movie.mkv", "movie.jpg")]
    [InlineData("movie-thumb.jpg", "movie.mkv", "movie-thumb.jpg")] // named after the video, plus a suffix
    [InlineData("MOVIE-thumb.jpg", "movie.mkv", "MOVIE-thumb.jpg")] // case does not matter
    public void Resolve_ImageNamedAfterAVideo_IsNotAPhoto(string image, params string[] albumFiles)
    {
        SetAlbum(albumFiles);

        Assert.Null(Resolve(image, CollectionType.photos));
    }

    [Theory]
    [InlineData("folder.jpg")]
    [InlineData("cover.png")]
    [InlineData("notes.txt")]
    public void Resolve_ArtworkOrNonImage_IsNotAPhoto(string file)
    {
        SetAlbum(file);

        Assert.Null(Resolve(file, CollectionType.photos));
    }

    [Theory]
    [InlineData(CollectionType.homevideos, true, true)]
    [InlineData(CollectionType.homevideos, false, false)]
    [InlineData(CollectionType.movies, true, false)]
    public void Resolve_OnlyInPhotoLibraries(CollectionType collectionType, bool enablePhotos, bool isPhoto)
    {
        SetAlbum("holiday.jpg");

        var resolved = Resolve("holiday.jpg", collectionType, enablePhotos);

        Assert.Equal(isPhoto, resolved is Photo);
    }

    [Fact]
    public void Resolve_VideoAddedAfterAnEarlierResolve_ClaimsTheImage()
    {
        SetAlbum("holiday.jpg");
        Assert.IsType<Photo>(Resolve("holiday.jpg", CollectionType.photos));

        // The folder changes and the directory service is told, as a scan's file watcher does.
        SetAlbum("holiday.jpg", "holiday.mp4");
        _directoryService.Invalidate(Path.Combine(AlbumPath, "holiday.jpg"));

        Assert.Null(Resolve("holiday.jpg", CollectionType.photos));
    }

    [Fact]
    public void Resolve_TenThousandImagesInOneFolder_FinishesQuickly()
    {
        // Each image used to list the folder and test every file in it against every video extension: 10,000
        // images took minutes. Checked once per folder listing, it is milliseconds; 5 s leaves room for a slow,
        // Debug test run.
        var names = Enumerable.Range(1, 10_000).Select(i => $"img_{i:D5}.jpg").Append("clip.mp4").ToArray();
        SetAlbum(names);

        var stopwatch = Stopwatch.StartNew();
        var photos = names.SkipLast(1).Count(name => Resolve(name, CollectionType.photos) is Photo);
        stopwatch.Stop();

        Assert.Equal(10_000, photos);
        Assert.True(stopwatch.Elapsed.TotalSeconds < 5, $"resolving 10,000 images took {stopwatch.Elapsed.TotalSeconds:F1} s");
    }

    private void SetAlbum(params string[] fileNames)
    {
        _albumEntries = fileNames.Select(name => new FileSystemMetadata
        {
            FullName = Path.Combine(AlbumPath, name),
            Name = name,
            Exists = true,
        }).ToArray();
    }

    private BaseItem? Resolve(string fileName, CollectionType collectionType, bool enablePhotos = true)
    {
        var args = new ItemResolveArgs(null, Mock.Of<ILibraryManager>())
        {
            CollectionType = collectionType,
            LibraryOptions = new LibraryOptions { EnablePhotos = enablePhotos },
            FileInfo = new FileSystemMetadata
            {
                FullName = Path.Combine(AlbumPath, fileName),
                Name = fileName,
                Exists = true,
            },
        };

        return _resolver.ResolvePath(args);
    }
}
