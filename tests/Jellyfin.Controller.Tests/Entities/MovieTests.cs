using System;
using Emby.Naming.Common;
using Emby.Naming.Video;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.MediaInfo;
using Moq;
using Xunit;

namespace Jellyfin.Controller.Tests.Entities;

[Collection("LibraryManagerTests")]
public sealed class MovieTests : IDisposable
{
    private static readonly NamingOptions _namingOptions = new();

    private readonly ILibraryManager _previousLibraryManager = BaseItem.LibraryManager;
    private readonly IServerConfigurationManager _previousConfigurationManager = BaseItem.ConfigurationManager;
    private readonly IMediaSourceManager _previousMediaSourceManager = BaseItem.MediaSourceManager;

    public MovieTests()
    {
        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(m => m.GetCollectionFolders(It.IsAny<BaseItem>())).Returns([]);
        libraryManager.Setup(m => m.GetLibraryOptions(It.IsAny<BaseItem>())).Returns(new LibraryOptions());
        libraryManager.Setup(m => m.ParseName(It.IsAny<string>()))
            .Returns((string name) => new ItemLookupInfo { Year = VideoResolver.CleanDateTime(name, _namingOptions).Year });
        BaseItem.LibraryManager = libraryManager.Object;

        BaseItem.ConfigurationManager = Mock.Of<IServerConfigurationManager>(c => c.Configuration == new ServerConfiguration());
        BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>(m => m.GetPathProtocol(It.IsAny<string>()) == MediaProtocol.File);
    }

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager;
        BaseItem.ConfigurationManager = _previousConfigurationManager;
        BaseItem.MediaSourceManager = _previousMediaSourceManager;
    }

    [Theory]
    [InlineData("/movies/Jeannie/Ebenezer (2026).mkv", "Ebenezer (2026)")] // a category folder down to one movie
    [InlineData("/movies/Ebenezer (2026)/ebnzr.2026.1080p.x264-GRP.mkv", "Ebenezer (2026)")] // both have a year
    [InlineData("/movies/Ebenezer (2026)/movie.mkv", "Ebenezer (2026)")]
    [InlineData("/movies/Ebenezer/movie.mkv", "Ebenezer")] // neither has a year
    [InlineData("/movies/Ebenezer (2026).mkv/Ebenezer (2026).mkv", "Ebenezer (2026)")] // the folder has the file extension
    public void GetLookupInfo_MovieOwningItsFolder_SearchesForTheFileNameOnlyWhenJustTheFileHasAYear(string path, string expectedName)
    {
        var movie = new Movie { Path = path, Name = "Shown Title" };

        Assert.Equal(expectedName, movie.GetLookupInfo().Name);
    }

    [Fact]
    public void GetLookupInfo_MovieInMixedFolder_SearchesForItsOwnName()
    {
        var movie = new Movie { Path = "/movies/Jeannie/Ebenezer (2026).mkv", Name = "Ebenezer", IsInMixedFolder = true };

        Assert.Equal("Ebenezer", movie.GetLookupInfo().Name);
    }
}
