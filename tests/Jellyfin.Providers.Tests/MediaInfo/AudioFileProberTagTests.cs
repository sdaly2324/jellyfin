using System;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Providers.Tests.MediaInfo;

/// <summary>
/// Which value a song ends up with when its file and Jellyfin differ.
/// </summary>
[Collection("LibraryManagerTests")]
public sealed class AudioFileProberTagTests : IDisposable
{
    private const string OldId = "11111111-1111-1111-1111-111111111111";

    private static readonly MetadataProvider[] _idProviders =
    [
        MetadataProvider.MusicBrainzArtist,
        MetadataProvider.MusicBrainzAlbumArtist,
        MetadataProvider.MusicBrainzAlbum,
        MetadataProvider.MusicBrainzReleaseGroup,
        MetadataProvider.MusicBrainzTrack,
        MetadataProvider.MusicBrainzRecording
    ];

    private static readonly (string Id, string Text)[] _newTags =
    [
        ("TIT2", "New Title"),
        ("TPE1", "New Artist"),
        ("TPE2", "New Album Artist"),
        ("TALB", "New Album"),
        ("TRCK", "7"),
        ("TPOS", "2"),
        ("TCON", "New Genre"),
        ("TXXX", "MusicBrainz Artist Id\0" + NewId(0)),
        ("TXXX", "MusicBrainz Album Artist Id\0" + NewId(1)),
        ("TXXX", "MusicBrainz Album Id\0" + NewId(2)),
        ("TXXX", "MusicBrainz Release Group Id\0" + NewId(3)),
        ("TXXX", "MusicBrainz Release Track Id\0" + NewId(4)),
        ("UFID", "http://musicbrainz.org\0" + NewId(5))
    ];

    private readonly SongFileProbe _file = new();

    public void Dispose() => _file.Dispose();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Probe_SongFileHasOtherValues_FileWins(bool replaceAllMetadata)
    {
        var song = KnownItem<Audio>();

        await _file.Probe(song, replaceAllMetadata, _newTags);

        Assert.Equal(["New Artist"], song.Artists);
        Assert.Equal(["New Album Artist"], song.AlbumArtists);
        Assert.Equal("New Album", song.Album);
        Assert.Equal(7, song.IndexNumber);
        Assert.Equal(2, song.ParentIndexNumber);
        Assert.Equal(["New Genre"], song.Genres);
        for (var i = 0; i < _idProviders.Length; i++)
        {
            Assert.Equal(NewId(i), song.GetProviderId(_idProviders[i]));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Probe_SongFileWithoutTags_KeepsWhatJellyfinHas(bool replaceAllMetadata)
    {
        var song = KnownItem<Audio>();

        await _file.Probe(song, replaceAllMetadata, ("TIT2", "New Title"));

        AssertStillKnown(song);
    }

    [Fact]
    public async Task Probe_SongFileWithBlankTags_KeepsWhatJellyfinHas()
    {
        var song = KnownItem<Audio>();

        await _file.Probe(song, false, ("TIT2", "New Title"), ("TPE1", " "), ("TPE2", " "), ("TALB", " "), ("TCON", " "));

        AssertStillKnown(song);
    }

    [Fact]
    public async Task Probe_SongFileWithoutAlbumArtist_TakesTheTrackArtist()
    {
        // Throwing Copper has no album artist tag: "Live" became "Lïve" in the file and must follow in both fields.
        var song = KnownItem<Audio>();
        song.Artists = ["Live"];
        song.AlbumArtists = ["Live"];

        await _file.Probe(song, false, ("TIT2", "Title"), ("TPE1", "Lïve"));

        Assert.Equal(["Lïve"], song.Artists);
        Assert.Equal(["Lïve"], song.AlbumArtists);
    }

    [Fact]
    public async Task Probe_ArtistsLocked_KeepsArtistsOnly()
    {
        var song = KnownItem<Audio>();
        song.LockedFields = [MetadataField.Cast];

        await _file.Probe(song, false, _newTags);

        Assert.Equal(["Old Artist"], song.Artists);
        Assert.Equal(["Old Album Artist"], song.AlbumArtists);
        Assert.Equal(["New Genre"], song.Genres);
    }

    [Fact]
    public async Task Probe_GenresLocked_KeepsGenresOnly()
    {
        var song = KnownItem<Audio>();
        song.LockedFields = [MetadataField.Genres];

        await _file.Probe(song, false, _newTags);

        Assert.Equal(["Old Genre"], song.Genres);
        Assert.Equal(["New Artist"], song.Artists);
    }

    [Fact]
    public async Task Probe_SongLocked_KeepsEverything()
    {
        var song = KnownItem<Audio>();
        song.IsLocked = true;

        await _file.Probe(song, false, _newTags);

        AssertStillKnown(song);
    }

    [Fact]
    public async Task Probe_AudioBookFileHasOtherValues_KeepsWhatJellyfinHas()
    {
        var book = KnownItem<AudioBook>();

        await _file.Probe(book, false, _newTags);

        AssertStillKnown(book);
    }

    [Fact]
    public async Task Probe_AudioBookReplaceAllWithoutTags_ClearsAlbumNumbersAndGenres()
    {
        var book = KnownItem<AudioBook>();

        await _file.Probe(book, true, ("TIT2", "New Title"));

        Assert.Null(book.Album);
        Assert.Null(book.IndexNumber);
        Assert.Null(book.ParentIndexNumber);
        Assert.Empty(book.Genres);
        Assert.Equal(["Old Artist"], book.Artists);
        Assert.Equal(["Old Album Artist"], book.AlbumArtists);
    }

    private static string NewId(int index) => $"22222222-2222-2222-2222-22222222222{index}";

    private static T KnownItem<T>()
        where T : Audio, new()
    {
        var item = new T
        {
            Artists = ["Old Artist"],
            AlbumArtists = ["Old Album Artist"],
            Album = "Old Album",
            IndexNumber = 1,
            ParentIndexNumber = 1,
            Genres = ["Old Genre"]
        };
        foreach (var provider in _idProviders)
        {
            item.SetProviderId(provider, OldId);
        }

        return item;
    }

    private static void AssertStillKnown(Audio item)
    {
        Assert.Equal(["Old Artist"], item.Artists);
        Assert.Equal(["Old Album Artist"], item.AlbumArtists);
        Assert.Equal("Old Album", item.Album);
        Assert.Equal(1, item.IndexNumber);
        Assert.Equal(1, item.ParentIndexNumber);
        Assert.Equal(["Old Genre"], item.Genres);
        Assert.All(_idProviders, provider => Assert.Equal(OldId, item.GetProviderId(provider)));
    }
}
