using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Photos;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Photos;

// A library scan reads many photos at once. TagLib# 2.3.0 keeps two static, unlocked dictionaries in
// TagLib.IFD.IFDReader (ifd_offsets, ifd_loopdetect_refs) that every EXIF read writes to, so parallel reads race.
// One collision corrupts a dictionary for the rest of the process: on 2026-12-21 every JPEG with EXIF read after it
// failed (~72,000 photos saved with no date taken or orientation) until the server restarted.
public sealed class PhotoProviderTests : IDisposable
{
    private const string CameraMake = "TestCam";
    private static readonly DateTime _dateTaken = new(2001, 2, 3, 4, 5, 6);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"jellyfin-photos-{Guid.NewGuid():N}");
    private readonly ErrorCountingLogger _logger = new();
    private readonly PhotoProvider _provider;

    public PhotoProviderTests()
    {
        Directory.CreateDirectory(_folder);
        var fileSystem = new Mock<IFileSystem>();
        fileSystem
            .Setup(f => f.GetFileInfo(It.IsAny<string>()))
            .Returns((string path) => new FileSystemMetadata { FullName = path, Exists = true });
        BaseItem.FileSystem = fileSystem.Object;
        _provider = new PhotoProvider(_logger, Mock.Of<IImageProcessor>());
    }

    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public async Task FetchAsync_PhotoWithExif_ReadsCameraAndDateTaken()
    {
        var photo = new Photo { Path = WriteExifPhoto(0) };

        await _provider.FetchAsync(photo, new MetadataRefreshOptions(Mock.Of<IDirectoryService>()), CancellationToken.None);

        Assert.Equal(0, _logger.ErrorCount);
        Assert.Equal(CameraMake, photo.CameraMake);
        Assert.Equal(_dateTaken.Year, photo.ProductionYear);
    }

    [Fact]
    public void FetchAsync_ManyPhotosInParallel_ReadsEveryPhotosExif()
    {
        var paths = Enumerable.Range(0, 32).Select(WriteExifPhoto).ToArray();
        var reads = Environment.ProcessorCount * 500;
        var photos = new ConcurrentBag<Photo>();
        var options = new MetadataRefreshOptions(Mock.Of<IDirectoryService>());

        Parallel.For(
            0,
            reads,
            new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount * 2 },
            i =>
            {
                var photo = new Photo { Path = paths[i % paths.Length] };
                _provider.FetchAsync(photo, options, CancellationToken.None).GetAwaiter().GetResult();
                photos.Add(photo);
            });

        Assert.Equal(0, _logger.ErrorCount);
        Assert.Equal(reads, photos.Count(p => p.CameraMake == CameraMake && p.ProductionYear == _dateTaken.Year));
    }

    private string WriteExifPhoto(int index)
    {
        var path = Path.Combine(_folder, $"photo-{index:D2}.jpg");
        File.Copy(Path.Combine("Test Data", "Photos", "plain-8x8.jpg"), path);
        using var file = (TagLib.Image.File)TagLib.File.Create(path);
        file.GetTag(TagLib.TagTypes.TiffIFD, true);
        file.ImageTag.Make = CameraMake;
        file.ImageTag.DateTime = _dateTaken;
        file.Save();
        return path;
    }

    private sealed class ErrorCountingLogger : ILogger<PhotoProvider>
    {
        private int _errorCount;

        public int ErrorCount => _errorCount;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
            {
                Interlocked.Increment(ref _errorCount);
            }
        }
    }
}
