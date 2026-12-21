using System;
using System.IO;
using System.Threading.Tasks;
using AutoFixture;
using AutoFixture.AutoMoq;
using Emby.Naming.Common;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Moq;
using Xunit;
using ServerLibraryManager = Emby.Server.Implementations.Library.LibraryManager;

namespace Jellyfin.Server.Implementations.Tests.Library;

// UpdateImagesAsync measures an image (size + blurhash, which decodes the whole file) when it has not been measured
// for the file as it is now. Every library scan calls it for every unchanged item, so an image whose measuring FAILED
// must not count as "not measured", or it is decoded again on every scan.
public sealed class LibraryManagerImageMeasurementTests : IDisposable
{
    private static readonly DateTime _fileDate = new(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);

    private readonly string _imagePath = Path.Combine(Path.GetTempPath(), $"jellyfin-measure-{Guid.NewGuid():N}.jpg");
    private readonly Mock<IImageProcessor> _imageProcessor;
    private readonly Mock<IFileSystem> _fileSystem;
    private readonly ServerLibraryManager _libraryManager;

    public LibraryManagerImageMeasurementTests()
    {
        File.WriteAllBytes(_imagePath, [0xFF, 0xD8, 0xFF]);

        var fixture = new Fixture().Customize(new AutoMoqCustomization());
        fixture.Register(() => new NamingOptions());
        var configuration = fixture.Freeze<Mock<IServerConfigurationManager>>();
        configuration.Setup(c => c.Configuration).Returns(new ServerConfiguration());
        configuration.Setup(c => c.ApplicationPaths.ProgramDataPath).Returns("/data");
        _imageProcessor = fixture.Freeze<Mock<IImageProcessor>>();
        _fileSystem = fixture.Freeze<Mock<IFileSystem>>();
        _fileSystem.Setup(f => f.GetLastWriteTimeUtc(_imagePath)).Returns(_fileDate);
        _libraryManager = fixture.Create<ServerLibraryManager>();
    }

    public void Dispose() => File.Delete(_imagePath);

    [Theory]
    [InlineData(true, false)] // the size could not be read
    [InlineData(false, true)] // the blurhash could not be computed
    public async Task UpdateImagesAsync_MeasuringFailed_IsNotMeasuredAgainUntilTheFileChanges(bool sizeFails, bool blurHashFails)
    {
        SetupMeasuring(sizeFails, blurHashFails);
        var photo = PhotoWith(NotMeasuredImage());

        await _libraryManager.UpdateImagesAsync(photo);
        await _libraryManager.UpdateImagesAsync(photo); // the next scan, file unchanged

        VerifyMeasured(Times.Once());

        _fileSystem.Setup(f => f.GetLastWriteTimeUtc(_imagePath)).Returns(_fileDate.AddHours(1));
        await _libraryManager.UpdateImagesAsync(photo); // the file was changed

        VerifyMeasured(Times.Exactly(2));
    }

    [Fact]
    public async Task UpdateImagesAsync_NotMeasured_IsMeasured()
    {
        SetupMeasuring(sizeFails: false, blurHashFails: false);
        var photo = PhotoWith(NotMeasuredImage());

        await _libraryManager.UpdateImagesAsync(photo);

        VerifyMeasured(Times.Once());
        Assert.Equal(640, photo.ImageInfos[0].Width);
        Assert.Equal(480, photo.ImageInfos[0].Height);
        Assert.Equal("blurhash", photo.ImageInfos[0].BlurHash);
    }

    [Fact]
    public async Task UpdateImagesAsync_MeasuredAndUnchanged_IsNotMeasuredAgain()
    {
        SetupMeasuring(sizeFails: false, blurHashFails: false);
        var image = NotMeasuredImage();
        image.Width = 640;
        image.Height = 480;
        image.BlurHash = "blurhash";

        await _libraryManager.UpdateImagesAsync(PhotoWith(image));

        VerifyMeasured(Times.Never());
    }

    [Fact]
    public async Task UpdateImagesAsync_BlurHashWithoutASize_IsMeasured()
    {
        // Older servers zeroed only the size to ask for a new measurement, keeping the blurhash.
        SetupMeasuring(sizeFails: false, blurHashFails: false);
        var image = NotMeasuredImage();
        image.BlurHash = "old blurhash";

        await _libraryManager.UpdateImagesAsync(PhotoWith(image));

        VerifyMeasured(Times.Once());
    }

    private void SetupMeasuring(bool sizeFails, bool blurHashFails)
    {
        var size = _imageProcessor.Setup(p => p.GetImageDimensions(It.IsAny<BaseItem>(), It.IsAny<ItemImageInfo>()));
        if (sizeFails)
        {
            size.Throws(new InvalidDataException("cannot decode"));
        }
        else
        {
            size.Returns(new ImageDimensions(640, 480));
        }

        var blurHash = _imageProcessor.Setup(p => p.GetImageBlurHash(It.IsAny<string>(), It.IsAny<ImageDimensions>()));
        if (blurHashFails)
        {
            blurHash.Throws(new InvalidDataException("cannot decode"));
        }
        else
        {
            blurHash.Returns("blurhash");
        }
    }

    private void VerifyMeasured(Times times)
        => _imageProcessor.Verify(p => p.GetImageDimensions(It.IsAny<BaseItem>(), It.IsAny<ItemImageInfo>()), times);

    private ItemImageInfo NotMeasuredImage() => new()
    {
        Path = _imagePath,
        Type = ImageType.Primary,
        DateModified = _fileDate,
    };

    private static Photo PhotoWith(ItemImageInfo image) => new() { Id = Guid.NewGuid(), ImageInfos = [image] };
}
