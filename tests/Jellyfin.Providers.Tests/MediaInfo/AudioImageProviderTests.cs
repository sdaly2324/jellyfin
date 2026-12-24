using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.MediaInfo;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.MediaInfo;

public sealed class AudioImageProviderTests : IDisposable
{
    private readonly string _cachePath = Path.Combine(Path.GetTempPath(), "jf-audio-image-tests-" + Guid.NewGuid().ToString("N"));
    private int _extractions;

    public void Dispose()
    {
        if (Directory.Exists(_cachePath))
        {
            Directory.Delete(_cachePath, true);
        }
    }

    // The cover is extracted once per album and kept in the cache for the album's other tracks. Handing out the
    // cached file's PATH let ProviderManager.SaveImage delete it after the first track (it deletes every source
    // path it saves), so every track of a 22.8k-track library ran its own ffmpeg: 835 ms of a 1,334 ms track
    // refresh on dev, 2026-12-24.
    [Fact]
    public async Task GetImage_TracksOfOneAlbum_ExtractTheCoverOnce()
    {
        var provider = CreateProvider();

        foreach (var track in new[] { CreateTrack("01 One.mp3"), CreateTrack("02 Two.mp3"), CreateTrack("03 Three.mp3") })
        {
            var response = await provider.GetImage(track, ImageType.Primary, CancellationToken.None);

            Assert.True(response.HasImage);
            Assert.Equal("cover", await ConsumeLikeTheImageSaverAsync(response));
        }

        Assert.Equal(1, _extractions);
    }

    // What ItemImageProvider + ProviderManager.SaveImage do with a dynamic image: a stream is read and disposed,
    // a file path is read and then DELETED.
    private static async Task<string> ConsumeLikeTheImageSaverAsync(DynamicImageResponse response)
    {
        if (response.Stream is not null)
        {
            using var reader = new StreamReader(response.Stream);
            return await reader.ReadToEndAsync();
        }

        var text = await File.ReadAllTextAsync(response.Path);
        File.Delete(response.Path);
        return text;
    }

    private AudioImageProvider CreateProvider()
    {
        var mediaSources = new Mock<IMediaSourceManager>();
        mediaSources.Setup(m => m.GetMediaStreams(It.IsAny<MediaStreamQuery>()))
            .Returns(new List<MediaStream> { new() { Type = MediaStreamType.EmbeddedImage, Index = 1, Comment = "Cover (front)" } });

        var encoder = new Mock<IMediaEncoder>();
        encoder.Setup(e => e.ExtractAudioImage(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                _extractions++;
                var temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".jpg");
                await File.WriteAllTextAsync(temp, "cover");
                return temp;
            });

        var paths = new Mock<IServerApplicationPaths>();
        paths.Setup(p => p.CachePath).Returns(_cachePath);
        var config = new Mock<IServerConfigurationManager>();
        config.Setup(c => c.ApplicationPaths).Returns(paths.Object);

        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(f => f.DeleteFile(It.IsAny<string>())).Callback<string>(File.Delete);

        return new AudioImageProvider(mediaSources.Object, encoder.Object, config.Object, fileSystem.Object);
    }

    private static Audio CreateTrack(string fileName)
        => new()
        {
            Id = Guid.NewGuid(),
            Path = Path.Combine("C:", "Music", "Artist", "Album", fileName),
            Album = "Album",
            AlbumArtists = ["Artist"],
        };
}
