using System;
using Emby.Server.Implementations.Library;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library;

public class MediaStreamSelectorTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GetDefaultAudioStreamIndex_EmptyStreams_Null(bool preferDefaultTrack)
    {
        Assert.Null(MediaStreamSelector.GetDefaultAudioStreamIndex(Array.Empty<MediaStream>(), Array.Empty<string>(), preferDefaultTrack));
    }

    [Theory]
    [InlineData(new string[0], false, 1)]
    [InlineData(new string[0], true, 1)]
    [InlineData(new[] { "eng" }, false, 2)]
    [InlineData(new[] { "eng" }, true, 1)]
    [InlineData(new[] { "eng", "fre" }, false, 2)]
    [InlineData(new[] { "fre", "eng" }, false, 1)]
    [InlineData(new[] { "eng", "fre" }, true, 1)]
    public void GetDefaultAudioStreamIndex_PreferredLanguage_SelectsCorrect(string[] preferredLanguages, bool preferDefaultTrack, int expectedIndex)
    {
        var streams = new MediaStream[]
        {
            new()
            {
                Index = 0,
                Type = MediaStreamType.Video,
                IsDefault = true
            },
            new()
            {
                Index = 1,
                Type = MediaStreamType.Audio,
                Language = "fre",
                IsDefault = true
            },
            new()
            {
                Index = 2,
                Type = MediaStreamType.Audio,
                Language = "eng",
                IsDefault = false
            }
        };

        Assert.Equal(expectedIndex, MediaStreamSelector.GetDefaultAudioStreamIndex(streams, preferredLanguages, preferDefaultTrack));
    }

    public static TheoryData<MediaStream, int> GetStreamScore_MediaStream_TestData()
    {
        var data = new TheoryData<MediaStream, int>();

        data.Add(new MediaStream(), 111111);
        data.Add(
            new MediaStream()
            {
                Language = "eng"
            },
            10111111);
        data.Add(
            new MediaStream()
            {
                Language = "fre"
            },
            10011111);
        data.Add(
            new MediaStream()
            {
                IsForced = true
            },
            121111);
        data.Add(
            new MediaStream()
            {
                IsDefault = true
            },
            112111);
        data.Add(
            new MediaStream()
            {
                SupportsExternalStream = true
            },
            111211);
        data.Add(
            new MediaStream()
            {
                IsExternal = true
            },
            111112);
        data.Add(
            new MediaStream()
            {
                Language = "eng",
                IsForced = true,
                IsDefault = true,
                SupportsExternalStream = true,
                IsExternal = true
            },
            10122212);

        return data;
    }

    [Theory]
    [MemberData(nameof(GetStreamScore_MediaStream_TestData))]
    public void GetStreamScore_MediaStream_CorrectScore(MediaStream stream, int expectedScore)
    {
        var languagePref = new[] { "eng", "fre" };

        Assert.Equal(expectedScore, MediaStreamSelector.GetStreamScore(stream, languagePref));
    }

    private static MediaStream Subtitle(int index, string language, bool isHearingImpaired = false, bool isForced = false, bool isDefault = false, bool isExternal = false)
        => new()
        {
            Index = index,
            Type = MediaStreamType.Subtitle,
            Language = language,
            IsHearingImpaired = isHearingImpaired,
            IsForced = isForced,
            IsDefault = isDefault,
            IsExternal = isExternal
        };

    private static MediaStream[] RegularThenSdhEnglish()
        =>
        [
            new() { Index = 0, Type = MediaStreamType.Video },
            new() { Index = 1, Type = MediaStreamType.Audio, Language = "eng" },
            Subtitle(2, "eng"),
            Subtitle(3, "eng", isHearingImpaired: true)
        ];

    [Theory]
    [InlineData(SubtitlePlaybackMode.Always)]
    [InlineData(SubtitlePlaybackMode.Smart)]
    public void GetDefaultSubtitleStreamIndex_PreferHearingImpaired_PicksSdhOverRegular(SubtitlePlaybackMode mode)
    {
        // Smart only shows full subtitles when the audio is not a preferred subtitle language.
        Assert.Equal(3, MediaStreamSelector.GetDefaultSubtitleStreamIndex(RegularThenSdhEnglish(), ["eng"], mode, "fre", preferHearingImpaired: true));
    }

    [Theory]
    [InlineData(SubtitlePlaybackMode.Always)]
    [InlineData(SubtitlePlaybackMode.Smart)]
    public void GetDefaultSubtitleStreamIndex_PreferenceOff_KeepsRegular(SubtitlePlaybackMode mode)
    {
        Assert.Equal(2, MediaStreamSelector.GetDefaultSubtitleStreamIndex(RegularThenSdhEnglish(), ["eng"], mode, "fre", preferHearingImpaired: false));
    }

    [Fact]
    public void GetDefaultSubtitleStreamIndex_PreferHearingImpaired_BeatsExternalRegular()
    {
        var streams = new[] { Subtitle(2, "eng", isHearingImpaired: true), Subtitle(5, "eng", isExternal: true) };

        Assert.Equal(2, MediaStreamSelector.GetDefaultSubtitleStreamIndex(streams, ["eng"], SubtitlePlaybackMode.Always, "fre", preferHearingImpaired: true));
    }

    [Fact]
    public void GetDefaultSubtitleStreamIndex_DefaultMode_PreferHearingImpaired_ReplacesFlaggedDefault()
    {
        var streams = new[] { Subtitle(2, "eng", isDefault: true), Subtitle(3, "eng", isHearingImpaired: true) };

        Assert.Equal(3, MediaStreamSelector.GetDefaultSubtitleStreamIndex(streams, ["eng"], SubtitlePlaybackMode.Default, "eng", preferHearingImpaired: true));
    }

    [Fact]
    public void GetDefaultSubtitleStreamIndex_DefaultMode_NothingFlagged_StaysOff()
    {
        // Default mode shows nothing unless a track is flagged; an SDH track alone must not turn subtitles on.
        Assert.Null(MediaStreamSelector.GetDefaultSubtitleStreamIndex(RegularThenSdhEnglish(), ["eng"], SubtitlePlaybackMode.Default, "eng", preferHearingImpaired: true));
    }

    [Fact]
    public void GetDefaultSubtitleStreamIndex_PreferHearingImpaired_NeverReplacesForced()
    {
        var streams = new[] { Subtitle(2, "eng", isForced: true), Subtitle(3, "eng", isHearingImpaired: true) };

        Assert.Equal(2, MediaStreamSelector.GetDefaultSubtitleStreamIndex(streams, ["eng"], SubtitlePlaybackMode.OnlyForced, "eng", preferHearingImpaired: true));
        Assert.Equal(2, MediaStreamSelector.GetDefaultSubtitleStreamIndex(streams, ["eng"], SubtitlePlaybackMode.Smart, "eng", preferHearingImpaired: true));
    }

    [Fact]
    public void GetDefaultSubtitleStreamIndex_PreferHearingImpaired_IgnoresSdhOfAnotherLanguage()
    {
        var streams = new[] { Subtitle(2, "eng"), Subtitle(3, "fre", isHearingImpaired: true) };

        Assert.Equal(2, MediaStreamSelector.GetDefaultSubtitleStreamIndex(streams, ["eng"], SubtitlePlaybackMode.Always, "fre", preferHearingImpaired: true));
    }

    [Fact]
    public void GetDefaultSubtitleStreamIndex_PreferHearingImpaired_NoSdh_KeepsRegular()
    {
        var streams = new[] { Subtitle(2, "eng"), Subtitle(3, "eng", isForced: true) };

        Assert.Equal(2, MediaStreamSelector.GetDefaultSubtitleStreamIndex(streams, ["eng"], SubtitlePlaybackMode.Always, "fre", preferHearingImpaired: true));
    }

    [Fact]
    public void GetDefaultSubtitleStreamIndex_PreferHearingImpaired_NoLanguagePreference_KeepsLanguageOfPick()
    {
        // No preferred language: whichever track wins keeps its language; only its own language's SDH replaces it.
        var streams = new[] { Subtitle(2, "eng", isExternal: true), Subtitle(3, "fre", isHearingImpaired: true), Subtitle(4, "eng", isHearingImpaired: true) };

        Assert.Equal(4, MediaStreamSelector.GetDefaultSubtitleStreamIndex(streams, [], SubtitlePlaybackMode.Always, "fre", preferHearingImpaired: true));
    }

    [Theory]
    [InlineData(SubtitlePlaybackMode.Always)]
    [InlineData(SubtitlePlaybackMode.Smart)]
    public void SetSubtitleStreamScores_PreferHearingImpaired_SdhOutscoresEveryRegularOfItsLanguage(SubtitlePlaybackMode mode)
    {
        // StreamBuilder breaks a tie of top scores itself and would pick the regular track; SDH must stand alone on top.
        var streams = new[] { Subtitle(2, "eng", isExternal: true, isDefault: true), Subtitle(3, "eng", isExternal: true), Subtitle(4, "eng", isHearingImpaired: true) };

        MediaStreamSelector.SetSubtitleStreamScores(streams, ["eng"], mode, "fre", preferHearingImpaired: true);

        Assert.True(streams[2].Score > streams[0].Score);
        Assert.True(streams[2].Score > streams[1].Score);
    }

    [Fact]
    public void SetSubtitleStreamScores_PreferHearingImpaired_TwoSdhTracksTieOnTop()
    {
        var streams = new[] { Subtitle(2, "eng", isExternal: true), Subtitle(3, "eng", isHearingImpaired: true), Subtitle(4, "eng", isHearingImpaired: true) };

        MediaStreamSelector.SetSubtitleStreamScores(streams, ["eng"], SubtitlePlaybackMode.Always, "fre", preferHearingImpaired: true);

        Assert.Equal(streams[1].Score, streams[2].Score);
        Assert.True(streams[1].Score > streams[0].Score);
    }

    [Fact]
    public void SetSubtitleStreamScores_PreferenceOff_ScoresUnchanged()
    {
        var streams = new[] { Subtitle(2, "eng", isExternal: true), Subtitle(3, "eng", isHearingImpaired: true) };

        MediaStreamSelector.SetSubtitleStreamScores(streams, ["eng"], SubtitlePlaybackMode.Always, "fre", preferHearingImpaired: false);

        Assert.Equal(MediaStreamSelector.GetStreamScore(streams[0], ["eng"]), streams[0].Score);
        Assert.Equal(MediaStreamSelector.GetStreamScore(streams[1], ["eng"]), streams[1].Score);
    }

    [Fact]
    public void SetSubtitleStreamScores_PreferHearingImpaired_StaysBelowABetterLanguage()
    {
        var streams = new[] { Subtitle(2, "eng"), Subtitle(3, "fre", isHearingImpaired: true) };

        MediaStreamSelector.SetSubtitleStreamScores(streams, ["eng", "fre"], SubtitlePlaybackMode.Always, "ger", preferHearingImpaired: true);

        Assert.True(streams[0].Score > streams[1].Score);
    }

    [Fact]
    public void SetSubtitleStreamScores_PreferHearingImpaired_ForcedSdhNotRaised()
    {
        var streams = new[] { Subtitle(2, "eng", isForced: true), Subtitle(3, "eng", isForced: true, isHearingImpaired: true) };

        MediaStreamSelector.SetSubtitleStreamScores(streams, ["eng"], SubtitlePlaybackMode.OnlyForced, "eng", preferHearingImpaired: true);

        Assert.Equal(MediaStreamSelector.GetStreamScore(streams[1], ["eng"]), streams[1].Score);
    }
}
