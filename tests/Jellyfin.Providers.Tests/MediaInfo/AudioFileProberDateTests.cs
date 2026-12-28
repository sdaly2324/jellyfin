using System;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities.Audio;
using Xunit;

namespace Jellyfin.Providers.Tests.MediaInfo;

[Collection("LibraryManagerTests")]
public sealed class AudioFileProberDateTests : IDisposable
{
    private readonly SongFileProbe _file = new();

    public void Dispose() => _file.Dispose();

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
        var song = new Audio { PremiereDate = savedDate };
        (string Id, string Text)[] frames = date is null ? [("TIT2", "Title")] : [("TIT2", "Title"), ("TDRC", date)];
        await _file.Probe(song, false, frames);
        return song;
    }
}
