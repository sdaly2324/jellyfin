using System.Collections.Generic;
using ATL;
using Jellyfin.Extensions;

namespace MediaBrowser.Providers.MediaInfo
{
    /// <summary>
    /// Reads an audiobook's series name from its tags.
    /// </summary>
    public static class AudioBookSeriesTag
    {
        private const string SeriesField = "SERIES";

        /// <summary>
        /// Gets the series name of an audiobook file.
        /// </summary>
        /// <param name="track">The file's tags.</param>
        /// <returns>The series name, or <c>null</c> when the file names none.</returns>
        public static string? GetSeriesName(Track track) => GetSeriesName(track.SeriesTitle, track.AdditionalFields);

        /// <summary>
        /// Gets the series name from a standard series title and the file's other tags.
        /// </summary>
        /// <param name="seriesTitle">The standard series title tag.</param>
        /// <param name="additionalFields">The file's other tags.</param>
        /// <returns>The series name, or <c>null</c> when there is none.</returns>
        public static string? GetSeriesName(string? seriesTitle, IDictionary<string, string> additionalFields)
        {
            // ATL's own series field first (the standard atoms some tools write); else the freeform SERIES tag,
            // which is how the audiobook library's tools write it (----:com.apple.iTunes:SERIES).
            if (string.IsNullOrWhiteSpace(seriesTitle))
            {
                additionalFields.TryGetValue(SeriesField, out seriesTitle);
            }

            var seriesName = seriesTitle?.TruncateAtNull().Trim();
            return string.IsNullOrEmpty(seriesName) ? null : seriesName;
        }
    }
}
