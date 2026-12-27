using System;

namespace MediaBrowser.Providers.Manager;

/// <summary>
/// Tells a real release date from a missing one.
/// </summary>
internal static class ReleaseDate
{
    /// <summary>
    /// Gets the date, or <c>null</c> when it only stands for a missing one: a date in year 1. The tag reader gives
    /// <see cref="DateTime.MinValue"/> for a file without a date, and the conversion to UTC moved the saved ones a few
    /// hours past it, so a comparison with <see cref="DateTime.MinValue"/> misses them.
    /// </summary>
    /// <param name="date">The date as read or saved.</param>
    /// <returns>The date, or <c>null</c>.</returns>
    public static DateTime? KnownOrNull(DateTime? date) => date?.Year > 1 ? date : null;
}
