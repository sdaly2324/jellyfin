using System.Collections.Generic;
using System.Linq;
using Emby.Naming.Common;
using Emby.Naming.Video;
using Emby.Server.Implementations.Library.Resolvers.Movies;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library;

public class MovieResolverTests
{
    private static readonly NamingOptions _namingOptions = new();
    private static readonly VideoListResolver _videoListResolver = new(_namingOptions);

    [Fact]
    public void Resolve_GivenLocalAlternateVersion_ResolvesToVideo()
    {
        var movieResolver = new MovieResolver(Mock.Of<IImageProcessor>(), Mock.Of<ILogger<MovieResolver>>(), _namingOptions, Mock.Of<IDirectoryService>(), _videoListResolver);
        var itemResolveArgs = new ItemResolveArgs(
            Mock.Of<IServerApplicationPaths>(),
            null)
        {
            Parent = null,
            FileInfo = new FileSystemMetadata
            {
                FullName = "/movies/Black Panther (2018)/Black Panther (2018) - 1080p 3D.mk3d"
            }
        };

        Assert.NotNull(movieResolver.Resolve(itemResolveArgs));
    }

    [Fact]
    public void ResolveMultiple_GivenTvShowsCollection_CreatesEpisodeItems()
    {
        // For a tvshows collection, the multi-version grouping must still produce
        // Episode BaseItems (not generic Video) so downstream metadata fetching
        // and series-aware logic apply.
        var movieResolver = new MovieResolver(Mock.Of<IImageProcessor>(), Mock.Of<ILogger<MovieResolver>>(), _namingOptions, Mock.Of<IDirectoryService>(), _videoListResolver);

        var parent = new Folder { Path = "/TV/Show/Season 1" };
        var files = new List<FileSystemMetadata>
        {
            new() { FullName = "/TV/Show/Season 1/Show - S01E01 - 1080p.mkv", Name = "Show - S01E01 - 1080p.mkv", IsDirectory = false },
            new() { FullName = "/TV/Show/Season 1/Show - S01E01 - 720p.mkv", Name = "Show - S01E01 - 720p.mkv", IsDirectory = false },
            new() { FullName = "/TV/Show/Season 1/Show - S01E02.mkv", Name = "Show - S01E02.mkv", IsDirectory = false }
        };

        var result = movieResolver.ResolveMultiple(parent, files, CollectionType.tvshows, Mock.Of<IDirectoryService>());

        Assert.NotNull(result);
        Assert.Equal(2, result.Items.Count);
        Assert.All(result.Items, item => Assert.IsType<Episode>(item));

        // The S01E01 item should have one alternate version
        var s01e01 = result.Items.Find(i => i.Path.Contains("S01E01", System.StringComparison.Ordinal));
        Assert.NotNull(s01e01);
        Assert.Single(((Video)s01e01).LocalAlternateVersions);
    }

    [Fact]
    public void ResolveMultiple_GivenMoviesCollection_CreatesMovieItems()
    {
        // For a movies collection, the multi-version grouping must produce Movie
        // BaseItems (not generic Video) so downstream movie-specific logic applies.
        var movieResolver = new MovieResolver(Mock.Of<IImageProcessor>(), Mock.Of<ILogger<MovieResolver>>(), _namingOptions, Mock.Of<IDirectoryService>(), _videoListResolver);

        var parent = new Folder { Path = "/movies/Inception (2010)" };
        var files = new List<FileSystemMetadata>
        {
            new() { FullName = "/movies/Inception (2010)/Inception (2010) - 1080p.mkv", Name = "Inception (2010) - 1080p.mkv", IsDirectory = false },
            new() { FullName = "/movies/Inception (2010)/Inception (2010) - 720p.mkv", Name = "Inception (2010) - 720p.mkv", IsDirectory = false }
        };

        var result = movieResolver.ResolveMultiple(parent, files, CollectionType.movies, Mock.Of<IDirectoryService>());

        Assert.NotNull(result);
        Assert.Single(result.Items);
        Assert.All(result.Items, item => Assert.IsType<Movie>(item));
        Assert.Single(((Video)result.Items[0]).LocalAlternateVersions);
    }

    [Fact]
    public void ResolveMultiple_GivenNumberedSampleFiles_IgnoresSamples()
    {
        var movieResolver = new MovieResolver(Mock.Of<IImageProcessor>(), Mock.Of<ILogger<MovieResolver>>(), _namingOptions, Mock.Of<IDirectoryService>(), _videoListResolver);

        var parent = new Folder { Path = "/movies/La Chimera (2023)" };
        var files = new List<FileSystemMetadata>
        {
            new() { FullName = "/movies/La Chimera (2023)/La Chimera (2023).mkv", Name = "La Chimera (2023).mkv", IsDirectory = false },
            new() { FullName = "/movies/La Chimera (2023)/Sample1.mkv", Name = "Sample1.mkv", IsDirectory = false },
            new() { FullName = "/movies/La Chimera (2023)/Sample2.mkv", Name = "Sample2.mkv", IsDirectory = false }
        };

        var result = movieResolver.ResolveMultiple(parent, files, CollectionType.movies, Mock.Of<IDirectoryService>());

        Assert.NotNull(result);
        var movie = Assert.Single(result.Items);
        Assert.IsType<Movie>(movie);
        Assert.Equal(files[0].FullName, movie.Path);
    }

    [Fact]
    public void AllExtrasTypesFolderNames_ContainsSampleSingularAndPlural()
    {
        Assert.True(_namingOptions.AllExtrasTypesFolderNames.ContainsKey("sample"));
        Assert.True(_namingOptions.AllExtrasTypesFolderNames.ContainsKey("Sample"));
        Assert.True(_namingOptions.AllExtrasTypesFolderNames.ContainsKey("samples"));
    }

    [Theory]
    [InlineData("Sample")]
    [InlineData("sample")]
    [InlineData("SAMPLE")]
    [InlineData("samples")]
    public void ResolvePath_MovieFolderWithSampleSubfolder_ResolvesToMovie(string sampleDirName)
    {
        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(m => m.GetLibraryOptions(It.IsAny<BaseItem>())).Returns(new LibraryOptions());
        libraryManager.Setup(m => m.IgnoreFile(It.IsAny<FileSystemMetadata>(), It.IsAny<BaseItem>())).Returns(false);

        var resolver = new MovieResolver(Mock.Of<IImageProcessor>(), Mock.Of<ILogger<MovieResolver>>(), _namingOptions, Mock.Of<IDirectoryService>(), _videoListResolver);
        var args = new ItemResolveArgs(
            Mock.Of<IServerApplicationPaths>(),
            libraryManager.Object)
        {
            Parent = new Folder(),
            CollectionType = CollectionType.movies,
            FileInfo = new FileSystemMetadata
            {
                FullName = "/media/Outer Colony (2026)",
                IsDirectory = true
            },
            FileSystemChildren = new[]
            {
                new FileSystemMetadata
                {
                    FullName = "/media/Outer Colony (2026)/Outer Colony (2026).mkv",
                    Name = "Outer Colony (2026).mkv"
                },
                new FileSystemMetadata
                {
                    FullName = "/media/Outer Colony (2026)/" + sampleDirName,
                    Name = sampleDirName,
                    IsDirectory = true
                }
            }
        };

        Assert.IsType<Movie>(resolver.ResolvePath(args));
    }

    [Fact]
    public void ResolvePath_MovieFolderWithRealSubfolder_DoesNotResolveToSingleMovie()
    {
        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(m => m.GetLibraryOptions(It.IsAny<BaseItem>())).Returns(new LibraryOptions());
        libraryManager.Setup(m => m.IgnoreFile(It.IsAny<FileSystemMetadata>(), It.IsAny<BaseItem>())).Returns(false);

        var resolver = new MovieResolver(Mock.Of<IImageProcessor>(), Mock.Of<ILogger<MovieResolver>>(), _namingOptions, Mock.Of<IDirectoryService>(), _videoListResolver);
        var args = new ItemResolveArgs(
            Mock.Of<IServerApplicationPaths>(),
            libraryManager.Object)
        {
            Parent = new Folder(),
            CollectionType = CollectionType.movies,
            FileInfo = new FileSystemMetadata
            {
                FullName = "/media/Outer Colony (2026)",
                IsDirectory = true
            },
            FileSystemChildren = new[]
            {
                new FileSystemMetadata
                {
                    FullName = "/media/Outer Colony (2026)/Outer Colony (2026).mkv",
                    Name = "Outer Colony (2026).mkv"
                },
                new FileSystemMetadata
                {
                    FullName = "/media/Outer Colony (2026)/Feature",
                    Name = "Feature",
                    IsDirectory = true
                }
            }
        };

        Assert.Null(resolver.ResolvePath(args));
    }

    [Theory]
    [InlineData("Falco - Rock Me Amadeus.mp4")]
    [InlineData("Falco - 1080p.mp4", "Falco - 720p.mp4")] // two versions of one clip
    public void ResolvePath_MusicVideoArtistFolderWithOneClip_StaysAFolder(params string[] fileNames)
        => Assert.Null(ResolveMusicVideoFolder(fileNames));

    [Fact]
    public void ResolveMultiple_OnlyClipInMusicVideoArtistFolder_IsInMixedFolder()
    {
        // Otherwise the clip takes the artist's folder.jpg and logo, and deleting the clip deletes the artist folder
        var movieResolver = new MovieResolver(Mock.Of<IImageProcessor>(), Mock.Of<ILogger<MovieResolver>>(), _namingOptions, Mock.Of<IDirectoryService>(), _videoListResolver);
        var files = new List<FileSystemMetadata>
        {
            new() { FullName = "/media/Falco/Rock Me Amadeus.mp4", Name = "Rock Me Amadeus.mp4" }
        };

        var result = movieResolver.ResolveMultiple(new Folder { Path = "/media/Falco" }, files, CollectionType.musicvideos, Mock.Of<IDirectoryService>());

        Assert.True(Assert.Single(result.Items).IsInMixedFolder);
    }

    [Fact]
    public void ResolvePath_MusicVideoDvdFolder_ResolvesToOneDvd()
    {
        var video = Assert.IsType<MusicVideo>(ResolveMusicVideoFolder("VIDEO_TS.IFO", "VTS_01_1.VOB"));

        Assert.Equal(VideoType.Dvd, video.VideoType);
    }

    [Theory]
    [InlineData("Jeannie", "Ebenezer (2026).mkv", "Ebenezer")] // a category folder down to one movie
    [InlineData("Film noir", "Lured (1947) [tmdbid-30308].mkv", "Lured")]
    [InlineData("Ebenezer (2026)", "ebnzr.2026.1080p.x264-GRP.mkv", "Ebenezer (2026)")] // both have a year
    [InlineData("Ebenezer (2026)", "movie.mkv", "Ebenezer (2026)")]
    [InlineData("Ebenezer", "movie.mkv", "Ebenezer")] // neither has a year
    public void ResolvePath_MovieFolderWithOneMovie_IsNamedAfterTheFileOnlyWhenJustTheFileHasAYear(string folderName, string fileName, string expectedName)
    {
        var movie = Assert.IsType<Movie>(ResolveFolder(folderName, CollectionType.movies, fileName));

        Assert.Equal(expectedName, movie.Name);
        Assert.False(movie.IsInMixedFolder); // the folder's pictures and extras stay the movie's
    }

    private static BaseItem? ResolveMusicVideoFolder(params string[] fileNames)
        => ResolveFolder("Falco", CollectionType.musicvideos, fileNames);

    private static BaseItem? ResolveFolder(string folderName, CollectionType collectionType, params string[] fileNames)
    {
        var folderPath = "/media/" + folderName;
        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(m => m.GetLibraryOptions(It.IsAny<BaseItem>())).Returns(new LibraryOptions());
        libraryManager.Setup(m => m.IgnoreFile(It.IsAny<FileSystemMetadata>(), It.IsAny<BaseItem>())).Returns(false);

        var resolver = new MovieResolver(Mock.Of<IImageProcessor>(), Mock.Of<ILogger<MovieResolver>>(), _namingOptions, Mock.Of<IDirectoryService>(), _videoListResolver);
        var args = new ItemResolveArgs(
            Mock.Of<IServerApplicationPaths>(),
            libraryManager.Object)
        {
            Parent = new Folder(),
            CollectionType = collectionType,
            FileInfo = new FileSystemMetadata
            {
                FullName = folderPath,
                IsDirectory = true
            },
            FileSystemChildren = fileNames
                .Select(name => new FileSystemMetadata { FullName = folderPath + "/" + name, Name = name })
                .ToArray()
        };

        return resolver.ResolvePath(args);
    }
}
