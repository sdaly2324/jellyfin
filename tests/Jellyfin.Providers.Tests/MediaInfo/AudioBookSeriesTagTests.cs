using System.Collections.Generic;
using System.IO;
using ATL;
using MediaBrowser.Providers.MediaInfo;
using Xunit;

namespace Jellyfin.Providers.Tests.MediaInfo;

public class AudioBookSeriesTagTests
{
    // A real placeholder from the audiobook library: its tags were written by the same tool as every book's,
    // so it carries the freeform ----:com.apple.iTunes:SERIES atom the way real files do (SERIES=Pern).
    private const string PlaceholderPath = "Test Data/Audio/audiobook-series-placeholder.m4b";

    [Fact]
    public void GetSeriesName_RealFileWithFreeformSeriesAtom_ReadsIt()
    {
        var track = new Track(Path.GetFullPath(PlaceholderPath));

        Assert.Equal("Pern", AudioBookSeriesTag.GetSeriesName(track));
    }

    [Fact]
    public void GetSeriesName_SeriesFieldOnly_ReturnsIt()
    {
        var fields = new Dictionary<string, string> { ["SERIES"] = "Novels of the Malazan Empire" };

        Assert.Equal("Novels of the Malazan Empire", AudioBookSeriesTag.GetSeriesName(null, fields));
    }

    [Fact]
    public void GetSeriesName_StandardSeriesTitle_WinsOverSeriesField()
    {
        var fields = new Dictionary<string, string> { ["SERIES"] = "Freeform name" };

        Assert.Equal("Standard name", AudioBookSeriesTag.GetSeriesName("Standard name", fields));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void GetSeriesName_NoSeries_ReturnsNull(string? seriesValue)
    {
        var fields = new Dictionary<string, string>();
        if (seriesValue is not null)
        {
            fields["SERIES"] = seriesValue;
        }

        Assert.Null(AudioBookSeriesTag.GetSeriesName(seriesValue, fields));
    }

    [Fact]
    public void GetSeriesName_PaddedValue_IsTrimmed()
    {
        var fields = new Dictionary<string, string> { ["SERIES"] = "  Pern  " };

        Assert.Equal("Pern", AudioBookSeriesTag.GetSeriesName(null, fields));
    }

    [Fact]
    public void GetSeriesName_NullCharacterInTag_IsCutThere()
    {
        // A misbehaving tag editor can leave a null character; the prober cuts string tags there too.
        var fields = new Dictionary<string, string> { ["SERIES"] = "Pern\0garbage" };

        Assert.Equal("Pern", AudioBookSeriesTag.GetSeriesName(null, fields));
    }
}
