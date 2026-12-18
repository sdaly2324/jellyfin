using MediaBrowser.Controller.Entities;
using Xunit;

namespace Jellyfin.Controller.Tests.Entities;

public class AudioBookTests
{
    // The audiobook library's placeholders for books not owned as audio: the file name ends in a marker
    // (skill audiobooks-library-audit, make_stub_m4b.py). They must never offer Play (Sean, 2026-12-18).
    [Theory]
    [InlineData(@"C:\Audiobooks\Pern (narrated by X)\24 - Dragon Harper [MISSING].m4b")]
    [InlineData(@"C:\Audiobooks\Celtic World (narrated by X)\05 - Druids [NO AUDIOBOOK].m4b")]
    [InlineData(@"C:\Audiobooks\Path to Ascendancy (narrated by X)\05 - The Last Champion [COMING 2027-04].m4b")]
    [InlineData(@"C:\Audiobooks\Kharkanas Trilogy (narrated by X)\03 - Walk in Shadow [COMING TBA].m4b")]
    [InlineData(@"C:\Audiobooks\In 90 Minutes (narrated by X)\Borges in 90 Minutes [missing].m4b")]
    [InlineData("/media/Audiobooks/Pern/24 - Dragon Harper [MISSING].m4b")]
    public void IsPlaceHolder_PlaceholderFileName_IsTrue(string path)
    {
        var book = new AudioBook { Path = path };

        Assert.True(book.IsPlaceHolder);
    }

    [Theory]
    [InlineData(@"C:\Audiobooks\Celtic World (narrated by X)\02 - Lion of Ireland (narrated by Mil Nicholson).m4b")]
    [InlineData(@"C:\Audiobooks\Thriller\Missing Persons.m4b")]
    [InlineData(@"C:\Audiobooks\Odd\A Book [MISSING] Part Two.m4b")]
    [InlineData(@"C:\Audiobooks\[MISSING] folder\01 - Real Book.m4b")]
    [InlineData("")]
    [InlineData(null)]
    public void IsPlaceHolder_RealBook_IsFalse(string? path)
    {
        var book = new AudioBook { Path = path! };

        Assert.False(book.IsPlaceHolder);
    }
}
