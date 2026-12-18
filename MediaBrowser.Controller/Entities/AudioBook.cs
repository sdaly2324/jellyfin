#nullable disable

#pragma warning disable CA1724, CS1591

using System;
using System.Text.Json.Serialization;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Providers;

namespace MediaBrowser.Controller.Entities
{
    [Common.RequiresSourceSerialisation]
    public class AudioBook : Audio.Audio, IHasSeries, IHasLookupInfo<SongInfo>, ISupportsPlaceHolders
    {
        // A placeholder's file name ends in one of these (audiobooks-library-audit make_stub_m4b.py).
        private const string ComingMarkerStart = "[COMING ";
        private static readonly string[] _placeHolderMarkers = ["[MISSING]", "[NO AUDIOBOOK]"];

        /// <summary>
        /// Gets a value indicating whether this is a placeholder for a book not owned as audio: its file name ends in
        /// "[MISSING]", "[NO AUDIOBOOK]" or "[COMING &lt;date&gt;]". This fork's web client offers no Play for it.
        /// </summary>
        [JsonIgnore]
        public bool IsPlaceHolder
        {
            get
            {
                var name = System.IO.Path.GetFileNameWithoutExtension(Path?.Replace('\\', '/'));
                if (string.IsNullOrEmpty(name))
                {
                    return false;
                }

                foreach (var marker in _placeHolderMarkers)
                {
                    if (name.EndsWith(marker, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }

                // "[COMING <date>]" closing the name: the last bracket opened is the COMING one
                var comingAt = name.LastIndexOf(ComingMarkerStart, StringComparison.OrdinalIgnoreCase);
                return comingAt >= 0 && comingAt == name.LastIndexOf('[') && name.EndsWith(']');
            }
        }

        [JsonIgnore]
        public override bool SupportsPositionTicksResume => true;

        [JsonIgnore]
        public override bool SupportsPlayedStatus => true;

        [JsonIgnore]
        public string SeriesPresentationUniqueKey { get; set; }

        [JsonIgnore]
        public string SeriesName { get; set; }

        [JsonIgnore]
        public Guid SeriesId { get; set; }

        public string FindSeriesSortName()
        {
            return SeriesName;
        }

        public string FindSeriesName()
        {
            return SeriesName;
        }

        public string FindSeriesPresentationUniqueKey()
        {
            return SeriesPresentationUniqueKey;
        }

        public override double GetDefaultPrimaryImageAspectRatio()
        {
            return 0;
        }

        public Guid FindSeriesId()
        {
            return SeriesId;
        }

        public override bool CanDownload()
        {
            return IsFileProtocol;
        }

        public override UnratedItem GetBlockUnratedType()
        {
            return UnratedItem.Book;
        }
    }
}
