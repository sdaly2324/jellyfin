using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Common;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.MediaInfo;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.MediaInfo;

// Sets the static BaseItem.LibraryManager and friends.
[Collection("LibraryManagerTests")]
public sealed class AudioFileProberDateTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "jellyfin-date-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".mp3");
    private readonly ILibraryManager? _previousLibraryManager = BaseItem.LibraryManager;
    private readonly IMediaSourceManager? _previousMediaSourceManager = BaseItem.MediaSourceManager;

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager;
        BaseItem.MediaSourceManager = _previousMediaSourceManager;
        File.Delete(_path);
    }

    [Fact]
    public async Task Probe_FileWithoutADate_LeavesTheDateEmpty()
    {
        // ATL answers DateTime.MinValue for "no date". Stored, that made every album holding such a song a year 1 album.
        var song = await ProbeSong(null, null);

        Assert.Null(song.PremiereDate);
        Assert.Null(song.ProductionYear);
    }

    [Fact]
    public async Task Probe_FileWithoutADate_ClearsAYearOneDateSavedEarlier()
    {
        var song = await ProbeSong(null, new DateTime(1, 1, 1, 5, 0, 0, DateTimeKind.Utc));

        Assert.Null(song.PremiereDate);
    }

    [Fact]
    public async Task Probe_FileWithoutADate_KeepsARealDateSavedEarlier()
    {
        var known = new DateTime(1980, 2, 15, 0, 0, 0, DateTimeKind.Utc);

        Assert.Equal(known, (await ProbeSong(null, known)).PremiereDate);
    }

    [Fact]
    public async Task Probe_FileWithADate_ReadsIt()
    {
        var song = await ProbeSong("1973-12-01", null);

        Assert.Equal(new DateTime(1973, 12, 1), song.PremiereDate);
        Assert.Equal(1973, song.ProductionYear);
    }

    private async Task<Audio> ProbeSong(string? date, DateTime? savedDate)
    {
        await File.WriteAllBytesAsync(_path, Mp3(date));

        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(l => l.GetLibraryOptions(It.IsAny<BaseItem>())).Returns(new LibraryOptions());
        BaseItem.LibraryManager = libraryManager.Object;
        BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
        BaseItem.ConfigurationManager = Mock.Of<IServerConfigurationManager>(c => c.ApplicationPaths == Mock.Of<IServerApplicationPaths>());

        var mediaEncoder = new Mock<IMediaEncoder>();
        mediaEncoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaBrowser.Model.MediaInfo.MediaInfo { MediaStreams = new List<MediaStream>() });
        var fileSystem = Mock.Of<IFileSystem>();
        var prober = new AudioFileProber(
            NullLogger<AudioFileProber>.Instance,
            Mock.Of<IMediaSourceManager>(),
            mediaEncoder.Object,
            libraryManager.Object,
            new LyricResolver(NullLogger<LyricResolver>.Instance, Mock.Of<ILocalizationManager>(), mediaEncoder.Object, fileSystem, new NamingOptions()),
            Mock.Of<ILyricManager>(),
            Mock.Of<IMediaStreamRepository>(),
            Mock.Of<IChapterManager>());
        var directoryService = new Mock<IDirectoryService>();
        directoryService.SetReturnsDefault<IReadOnlyList<string>>([]);

        var song = new Audio { Path = _path, PremiereDate = savedDate };
        await prober.Probe(song, new MetadataRefreshOptions(directoryService.Object), CancellationToken.None);
        return song;
    }

    // An ID3v2.4 tag (a title, and the date when there is one) before a few silent MPEG-1 Layer III frames.
    private static byte[] Mp3(string? date)
    {
        var frames = new List<byte>(Id3Frame("TIT2", "Title"));
        if (date is not null)
        {
            frames.AddRange(Id3Frame("TDRC", date));
        }

        var file = new List<byte>(Encoding.ASCII.GetBytes("ID3")) { 4, 0, 0, 0, 0, (byte)(frames.Count >> 7), (byte)(frames.Count & 0x7F) };
        file.AddRange(frames);
        for (var i = 0; i < 20; i++)
        {
            var frame = new byte[417];
            frame[0] = 0xFF;
            frame[1] = 0xFB;
            frame[2] = 0x90;
            file.AddRange(frame);
        }

        return file.ToArray();
    }

    private static byte[] Id3Frame(string id, string text)
        => [.. Encoding.ASCII.GetBytes(id), 0, 0, 0, (byte)(text.Length + 1), 0, 0, 3, .. Encoding.UTF8.GetBytes(text)];
}
