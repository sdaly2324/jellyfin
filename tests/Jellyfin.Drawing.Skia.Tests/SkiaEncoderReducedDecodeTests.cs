using System;
using System.IO;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Model.Drawing;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Drawing.Skia.Tests;

/// <summary>
/// A thumbnail of a big JPEG is decoded at the smallest 1/8 step that still covers it, instead of at full size:
/// a 24 MP photo took ~0.9 s to decode at full size for a 302 px thumbnail on live (2026-12-21).
/// </summary>
public sealed class SkiaEncoderReducedDecodeTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "jf-reduced-decode-" + Guid.NewGuid().ToString("N"));

    public SkiaEncoderReducedDecodeTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, true);

    /// <summary>A photo whose top-left quarter is red and the rest blue, so its orientation can be read back.</summary>
    private static byte[] CreateJpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Blue);
            using var paint = new SKPaint { Color = SKColors.Red };
            canvas.DrawRect(SKRect.Create(0, 0, width / 2f, height / 2f), paint);
        }

        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    /// <summary>Inserts an EXIF block holding only an orientation tag right after the JPEG's start marker.</summary>
    private static byte[] WithExifOrientation(byte[] jpeg, ushort orientation)
    {
        byte[] exif =
        [
            0xFF, 0xE1, 0x00, 0x22, // APP1, length 34
            (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
            (byte)'I', (byte)'I', 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00, // little-endian TIFF, first IFD at 8
            0x01, 0x00, // one entry
            0x12, 0x01, 0x03, 0x00, 0x01, 0x00, 0x00, 0x00, (byte)orientation, 0x00, 0x00, 0x00, // Orientation, SHORT
            0x00, 0x00, 0x00, 0x00 // no next IFD
        ];

        var result = new byte[jpeg.Length + exif.Length];
        jpeg.AsSpan(0, 2).CopyTo(result);
        exif.CopyTo(result, 2);
        jpeg.AsSpan(2).CopyTo(result.AsSpan(2 + exif.Length));
        return result;
    }

    private string WriteFile(string name, byte[] bytes)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static SkiaEncoder CreateEncoder()
        => new(NullLogger<SkiaEncoder>.Instance, new Mock<IApplicationPaths>().Object);

    private static ImageProcessingOptions ThumbnailOptions(int maxWidth)
        => new() { MaxWidth = maxWidth, Quality = 96, SupportedOutputFormats = [ImageFormat.Jpg] };

    [Theory]
    [InlineData(302, 227, 500, 375)] // 1/8
    [InlineData(501, 375, 1000, 750)] // just past 1/8: 2/8
    [InlineData(600, 450, 1000, 750)]
    [InlineData(4000, 3000, 4000, 3000)] // no smaller step covers it
    public void GetReducedDecodeSize_Jpeg_IsTheSmallestEighthCoveringTheTarget(int minWidth, int minHeight, int width, int height)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(CreateJpeg(4000, 3000)));

        Assert.Equal(new SKSizeI(width, height), SkiaEncoder.GetReducedDecodeSize(codec, minWidth, minHeight));
    }

    [Fact]
    public void GetReducedDecodeSize_Png_StaysFullSize()
    {
        using var bitmap = new SKBitmap(800, 600);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var codec = SKCodec.Create(new SKMemoryStream(png.ToArray()));

        Assert.Equal(new SKSizeI(800, 600), SkiaEncoder.GetReducedDecodeSize(codec, 100, 75));
    }

    [Fact]
    public void EncodeImage_BigJpeg_GivesTheSameThumbnailAsAFullDecode()
    {
        var input = WriteFile("big.jpg", CreateJpeg(4000, 3000));
        var output = Path.Combine(_folder, "thumb.jpg");

        CreateEncoder().EncodeImage(input, DateTime.UtcNow, output, false, null, 96, ThumbnailOptions(302), ImageFormat.Jpg);

        using var thumb = SKBitmap.Decode(output);
        var size = ImageHelper.GetNewImageSize(ThumbnailOptions(302), new ImageDimensions(4000, 3000));
        Assert.Equal(size.Width, thumb.Width);
        Assert.Equal(size.Height, thumb.Height);

        // What the thumbnail was before: the full-size decode, resized.
        using var full = SKBitmap.Decode(input);
        using var expectedImage = SkiaEncoder.ResizeImage(full, new SKImageInfo(size.Width, size.Height, full.ColorType, full.AlphaType, full.ColorSpace));
        using var expected = SKBitmap.FromImage(expectedImage);
        Assert.True(MeanChannelDifference(expected, thumb) < 3, $"mean channel difference {MeanChannelDifference(expected, thumb):F2}");
    }

    [Fact]
    public void EncodeImage_BigJpegRotatedByExif_IsTurnedUpright()
    {
        // Orientation 6: the stored image turns 90 degrees clockwise to show, so the stored top-left lands top-right.
        var input = WriteFile("rotated.jpg", WithExifOrientation(CreateJpeg(4000, 3000), 6));
        var output = Path.Combine(_folder, "thumb.jpg");

        CreateEncoder().EncodeImage(input, DateTime.UtcNow, output, true, null, 96, ThumbnailOptions(302), ImageFormat.Jpg);

        using var thumb = SKBitmap.Decode(output);
        var size = ImageHelper.GetNewImageSize(ThumbnailOptions(302), new ImageDimensions(3000, 4000)); // shown upright
        Assert.Equal(size.Width, thumb.Width);
        Assert.Equal(size.Height, thumb.Height);
        Assert.True(IsRed(thumb.GetPixel(thumb.Width * 3 / 4, thumb.Height / 4)), "the red quarter is top-right");
        Assert.False(IsRed(thumb.GetPixel(thumb.Width / 4, thumb.Height / 4)), "top-left is blue");
    }

    private static bool IsRed(SKColor color) => color.Red > 200 && color.Blue < 60;

    private static double MeanChannelDifference(SKBitmap a, SKBitmap b)
    {
        double total = 0;
        for (var y = 0; y < a.Height; y++)
        {
            for (var x = 0; x < a.Width; x++)
            {
                var p = a.GetPixel(x, y);
                var q = b.GetPixel(x, y);
                total += Math.Abs(p.Red - q.Red) + Math.Abs(p.Green - q.Green) + Math.Abs(p.Blue - q.Blue);
            }
        }

        return total / (a.Width * a.Height * 3);
    }
}
