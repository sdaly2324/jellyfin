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

namespace Jellyfin.Providers.Tests.MediaInfo;

/// <summary>
/// Writes a tiny MP3 with chosen ID3 frames and probes it. Sets the static BaseItem.LibraryManager and friends, so a test
/// class using it belongs in the "LibraryManagerTests" collection.
/// </summary>
internal sealed class SongFileProbe : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "jellyfin-song-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".mp3");
    private readonly ILibraryManager? _previousLibraryManager = BaseItem.LibraryManager;

    public void Dispose()
    {
        // BaseItem.MediaSourceManager stays set: putting null back breaks the resolver tests, which run in parallel.
        BaseItem.LibraryManager = _previousLibraryManager;
        File.Delete(_path);
    }

    /// <summary>
    /// Reads a file holding the given ID3 frames into the song.
    /// </summary>
    /// <param name="song">The song, with whatever Jellyfin already knows about it.</param>
    /// <param name="replaceAllMetadata">Whether this is a "Replace all metadata" refresh.</param>
    /// <param name="frames">The ID3 frame ids and their text; for TXXX the text is "description\0value".</param>
    /// <returns>A task.</returns>
    public async Task Probe(Audio song, bool replaceAllMetadata, params (string Id, string Text)[] frames)
    {
        await File.WriteAllBytesAsync(_path, Mp3(frames));

        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(l => l.GetLibraryOptions(It.IsAny<BaseItem>())).Returns(new LibraryOptions());
        BaseItem.LibraryManager = libraryManager.Object;
        BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
        BaseItem.ConfigurationManager = Mock.Of<IServerConfigurationManager>(c => c.ApplicationPaths == Mock.Of<IServerApplicationPaths>());

        var mediaEncoder = new Mock<IMediaEncoder>();
        mediaEncoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaBrowser.Model.MediaInfo.MediaInfo { MediaStreams = new List<MediaStream>() });
        var prober = new AudioFileProber(
            NullLogger<AudioFileProber>.Instance,
            Mock.Of<IMediaSourceManager>(),
            mediaEncoder.Object,
            libraryManager.Object,
            new LyricResolver(NullLogger<LyricResolver>.Instance, Mock.Of<ILocalizationManager>(), mediaEncoder.Object, Mock.Of<IFileSystem>(), new NamingOptions()),
            Mock.Of<ILyricManager>(),
            Mock.Of<IMediaStreamRepository>(),
            Mock.Of<IChapterManager>());
        var directoryService = new Mock<IDirectoryService>();
        directoryService.SetReturnsDefault<IReadOnlyList<string>>([]);

        song.Path = _path;
        await prober.Probe(song, new MetadataRefreshOptions(directoryService.Object) { ReplaceAllMetadata = replaceAllMetadata }, CancellationToken.None);
    }

    // An ID3v2.4 tag before a few silent MPEG-1 Layer III frames.
    private static byte[] Mp3((string Id, string Text)[] tags)
    {
        var frames = new List<byte>();
        foreach (var (id, text) in tags)
        {
            frames.AddRange(Id3Frame(id, text));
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
    {
        var content = Encoding.UTF8.GetBytes(text);
        return [.. Encoding.ASCII.GetBytes(id), 0, 0, 0, checked((byte)(content.Length + 1)), 0, 0, 3, .. content];
    }
}
