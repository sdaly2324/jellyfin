#pragma warning disable CS1591

using System;
using System.Text.Json.Serialization;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Controller.Entities
{
    public class ItemImageInfo
    {
        /// <summary>
        /// Gets or sets the path.
        /// </summary>
        /// <value>The path.</value>
        public required string Path { get; set; }

        /// <summary>
        /// Gets or sets the type.
        /// </summary>
        /// <value>The type.</value>
        public ImageType Type { get; set; }

        /// <summary>
        /// Gets or sets the date modified.
        /// </summary>
        /// <value>The date modified.</value>
        public DateTime DateModified { get; set; }

        public int Width { get; set; }

        public int Height { get; set; }

        /// <summary>
        /// Gets or sets the blurhash. <c>null</c> = not measured yet; empty = measured, but no blurhash could be made
        /// (measured again only when the file changes).
        /// </summary>
        /// <value>The blurhash.</value>
        public string? BlurHash { get; set; }

        [JsonIgnore]
        public bool IsLocalFile => !Path.StartsWith("http", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Forgets the size and blurhash measured from the image file, so the next save measures it again.
        /// </summary>
        public void ClearMeasurements()
        {
            Width = 0;
            Height = 0;
            BlurHash = null;
        }
    }
}
