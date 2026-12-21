using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AutoFixture;
using AutoFixture.AutoMoq;
using Emby.Naming.Common;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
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
    private readonly Mock<IItemPersistenceService> _persistence;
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
        _persistence = fixture.Freeze<Mock<IItemPersistenceService>>();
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

        await Scan(photo);
        await Scan(photo); // the next scan, file unchanged

        VerifyMeasured(Times.Once());

        _fileSystem.Setup(f => f.GetLastWriteTimeUtc(_imagePath)).Returns(_fileDate.AddHours(1));
        await Scan(photo); // the file was changed

        VerifyMeasured(Times.Exactly(2));
    }

    [Fact]
    public async Task UpdateImagesAsync_NotMeasured_IsMeasured()
    {
        SetupMeasuring(sizeFails: false, blurHashFails: false);
        var photo = PhotoWith(NotMeasuredImage());

        await Scan(photo);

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

        await Scan(PhotoWith(image));

        VerifyMeasured(Times.Never());
    }

    [Fact]
    public async Task UpdateImagesAsync_BlurHashWithoutASize_IsMeasured()
    {
        // Older servers zeroed only the size to ask for a new measurement, keeping the blurhash.
        SetupMeasuring(sizeFails: false, blurHashFails: false);
        var image = NotMeasuredImage();
        image.BlurHash = "old blurhash";

        await Scan(PhotoWith(image));

        VerifyMeasured(Times.Once());
    }

    // LibraryOptions.EnablePhotoBlurHash off (a big photo library): a photo's blurhash, which decodes the whole file,
    // was ~74% of a photo scan's CPU (5,000 real photos on dev, 2026-12-20). The size is still read: it is cheap and
    // gives the card its shape.
    [Fact]
    public void LibraryOptions_PhotoBlurHash_IsOnByDefault()
    {
        Assert.True(new LibraryOptions().EnablePhotoBlurHash);
    }

    [Fact]
    public async Task UpdateImagesAsync_PhotoBlurHashOff_MeasuresTheSizeButMakesNoBlurHash()
    {
        SetupMeasuring(sizeFails: false, blurHashFails: false);
        var photo = PhotoWith(NotMeasuredImage());

        await _libraryManager.UpdateImagesAsync(photo, false, PhotoBlurHashOff());

        VerifyMeasured(Times.Once());
        VerifyBlurHashMade(Times.Never());
        Assert.Equal(640, photo.ImageInfos[0].Width);
        Assert.Equal(480, photo.ImageInfos[0].Height);
        Assert.Null(photo.ImageInfos[0].BlurHash); // not made, so a later scan with the option on makes it
    }

    [Fact]
    public async Task UpdateImagesAsync_PhotoBlurHashOff_IsNotMeasuredAgainUntilTheFileChanges()
    {
        SetupMeasuring(sizeFails: false, blurHashFails: false);
        var photo = PhotoWith(NotMeasuredImage());

        await _libraryManager.UpdateImagesAsync(photo, false, PhotoBlurHashOff());
        await _libraryManager.UpdateImagesAsync(photo, false, PhotoBlurHashOff()); // the next scan, file unchanged

        VerifyMeasured(Times.Once());

        _fileSystem.Setup(f => f.GetLastWriteTimeUtc(_imagePath)).Returns(_fileDate.AddHours(1));
        await _libraryManager.UpdateImagesAsync(photo, false, PhotoBlurHashOff()); // the file was changed

        VerifyMeasured(Times.Exactly(2));
        VerifyBlurHashMade(Times.Never());
    }

    [Fact]
    public async Task UpdateImagesAsync_PhotoBlurHashOff_ForcedUpdate_StillMakesNoBlurHash()
    {
        // A photo whose file is new or changed is refreshed with forceUpdate (PhotoProvider reports an image update).
        SetupMeasuring(sizeFails: false, blurHashFails: false);
        var photo = PhotoWith(NotMeasuredImage());

        await _libraryManager.UpdateImagesAsync(photo, true, PhotoBlurHashOff());

        VerifyMeasured(Times.Once());
        VerifyBlurHashMade(Times.Never());
        Assert.Null(photo.ImageInfos[0].BlurHash);
    }

    [Fact]
    public async Task UpdateImagesAsync_PhotoBlurHashTurnedOnAgain_MakesTheMissingBlurHash()
    {
        SetupMeasuring(sizeFails: false, blurHashFails: false);
        var photo = PhotoWith(NotMeasuredImage());
        await _libraryManager.UpdateImagesAsync(photo, false, PhotoBlurHashOff());

        await _libraryManager.UpdateImagesAsync(photo, false, new LibraryOptions()); // the next scan, option on

        VerifyBlurHashMade(Times.Once());
        Assert.Equal("blurhash", photo.ImageInfos[0].BlurHash);
    }

    [Fact]
    public async Task UpdateImagesAsync_PhotoBlurHashOff_SizeFails_IsNotMeasuredAgainUntilTheFileChanges()
    {
        SetupMeasuring(sizeFails: true, blurHashFails: false);
        var photo = PhotoWith(NotMeasuredImage());

        await _libraryManager.UpdateImagesAsync(photo, false, PhotoBlurHashOff());
        await _libraryManager.UpdateImagesAsync(photo, false, PhotoBlurHashOff());

        VerifyMeasured(Times.Once());
    }

    [Fact]
    public async Task UpdateImagesAsync_PhotoBlurHashOff_LeavesOtherItemsAlone()
    {
        // The option names photos: any other item's image still gets its blurhash.
        SetupMeasuring(sizeFails: false, blurHashFails: false);
        var book = new Book { Id = Guid.NewGuid(), ImageInfos = [NotMeasuredImage()] };

        await _libraryManager.UpdateImagesAsync(book, false, PhotoBlurHashOff());

        VerifyBlurHashMade(Times.Once());
        Assert.Equal("blurhash", book.ImageInfos[0].BlurHash);
    }

    // Saving an item measures its images first, then the item save writes them with the item. A separate image save in
    // between wrote the same rows twice: two more takes of SQLite's one write lock for every new photo a scan
    // refreshed, which the scan's refresh workers queued behind (2026-12-21).
    [Fact]
    public async Task UpdateItemsAsync_NewItem_WritesItsMeasuredImagesOnlyWithTheItem()
    {
        // A book, not a photo: a photo's measuring looks its library up, which needs a whole library tree.
        SetupMeasuring(sizeFails: false, blurHashFails: false);
        var book = new Book { Id = Guid.NewGuid(), ImageInfos = [NotMeasuredImage()] };

        await _libraryManager.UpdateItemsAsync([book], null!, ItemUpdateType.MetadataImport | ItemUpdateType.ImageUpdate, CancellationToken.None);

        _persistence.Verify(p => p.SaveImagesAsync(It.IsAny<BaseItem>(), It.IsAny<CancellationToken>()), Times.Never());
        _persistence.Verify(p => p.SaveItems(It.Is<IReadOnlyList<BaseItem>>(items => items.Contains(book)), It.IsAny<CancellationToken>()), Times.Once());
        Assert.Equal(640, book.ImageInfos[0].Width);
    }

    [Fact]
    public async Task RunMetadataSavers_StillSavesTheMeasuredImages()
    {
        // Public (ILibraryManager): a caller with no item save after it still gets its images written.
        SetupMeasuring(sizeFails: false, blurHashFails: false);
        var book = new Book { Id = Guid.NewGuid(), ImageInfos = [NotMeasuredImage()] };

        await _libraryManager.RunMetadataSavers(book, ItemUpdateType.ImageUpdate);

        _persistence.Verify(p => p.SaveImagesAsync(book, It.IsAny<CancellationToken>()), Times.Once());
    }

    [Fact]
    public async Task UpdateImagesAsync_StillSavesTheMeasuredImages()
    {
        SetupMeasuring(sizeFails: false, blurHashFails: false);
        var photo = PhotoWith(NotMeasuredImage());

        await Scan(photo);

        _persistence.Verify(p => p.SaveImagesAsync(photo, It.IsAny<CancellationToken>()), Times.Once());
    }

    private static LibraryOptions PhotoBlurHashOff() => new() { EnablePhotoBlurHash = false };

    // A scan of a photo in a library with the default options (the public overload looks the library up, which needs a
    // whole library tree).
    private Task Scan(Photo photo) => _libraryManager.UpdateImagesAsync(photo, false, new LibraryOptions());

    private void VerifyBlurHashMade(Times times)
        => _imageProcessor.Verify(p => p.GetImageBlurHash(It.IsAny<string>(), It.IsAny<ImageDimensions>()), times);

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
