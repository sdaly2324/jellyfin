using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Emby.Naming.Common;
using Emby.Naming.Video;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;

namespace Emby.Server.Implementations.Library.Resolvers
{
    /// <summary>
    /// Class PhotoResolver.
    /// </summary>
    public class PhotoResolver : ItemResolver<Photo>
    {
        private readonly IImageProcessor _imageProcessor;
        private readonly NamingOptions _namingOptions;
        private readonly IDirectoryService _directoryService;
        private readonly ConditionalWeakTable<FileSystemMetadata[], string[]> _videoNamesByListing = new();
        private readonly ConditionalWeakTable<FileSystemMetadata[], string[]>.CreateValueCallback _workOutVideoNames;

        private static readonly string[] _ignoreFiles = new[]
        {
            "folder",
            "thumb",
            "landscape",
            "fanart",
            "backdrop",
            "poster",
            "cover",
            "logo",
            "default"
        };

        /// <summary>
        /// Initializes a new instance of the <see cref="PhotoResolver"/> class.
        /// </summary>
        /// <param name="imageProcessor">The image processor.</param>
        /// <param name="namingOptions">The naming options.</param>
        /// <param name="directoryService">The directory service.</param>
        public PhotoResolver(IImageProcessor imageProcessor, NamingOptions namingOptions, IDirectoryService directoryService)
        {
            _imageProcessor = imageProcessor;
            _namingOptions = namingOptions;
            _directoryService = directoryService;
            _workOutVideoNames = WorkOutVideoNames;
        }

        /// <summary>
        /// Resolves the specified args.
        /// </summary>
        /// <param name="args">The args.</param>
        /// <returns>Trailer.</returns>
        protected override Photo? Resolve(ItemResolveArgs args)
        {
            if (!args.IsDirectory)
            {
                // Must be an image file within a photo collection
                var collectionType = args.CollectionType;

                if (collectionType == CollectionType.photos
                    || (collectionType == CollectionType.homevideos && args.LibraryOptions.EnablePhotos))
                {
                    if (IsImageFile(args.Path, _imageProcessor))
                    {
                        var filename = Path.GetFileNameWithoutExtension(args.Path.AsSpan());

                        // Make sure the image doesn't belong to a video file
                        var folderEntries = _directoryService.GetFileSystemEntries(Path.GetDirectoryName(args.Path)
                            ?? throw new InvalidOperationException("Path can't be a root directory."));

                        foreach (var videoName in GetVideoNames(folderEntries))
                        {
                            if (filename.StartsWith(videoName, StringComparison.OrdinalIgnoreCase))
                            {
                                return null;
                            }
                        }

                        return new Photo
                        {
                            Path = args.Path
                        };
                    }
                }
            }

            return null;
        }

        internal static bool IsOwnedByMedia(NamingOptions namingOptions, string file, ReadOnlySpan<char> imageFilename)
        {
            return VideoResolver.IsVideoFile(file, namingOptions) && IsOwnedByResolvedMedia(file, imageFilename);
        }

        internal static bool IsOwnedByResolvedMedia(ReadOnlySpan<char> file, ReadOnlySpan<char> imageFilename)
            => imageFilename.StartsWith(Path.GetFileNameWithoutExtension(file), StringComparison.OrdinalIgnoreCase);

        internal static bool IsImageFile(string path, IImageProcessor imageProcessor)
        {
            ArgumentNullException.ThrowIfNull(path);

            var extension = Path.GetExtension(path.AsSpan()).TrimStart('.');
            if (!imageProcessor.SupportedInputFormats.Contains(extension, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var filename = Path.GetFileNameWithoutExtension(path);

            if (_ignoreFiles.Any(i => filename.StartsWith(i, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            return true;
        }

        // The names (without extension) of the videos in a folder listing, worked out once per listing. Checking every
        // file of the folder against the video extensions for every image made a folder of N images cost N x N: 10,000
        // images in one folder took minutes per scan. The listing is the directory service's cached array, so a folder
        // that changes comes back as a new array and gets its names worked out again.
        private string[] GetVideoNames(FileSystemMetadata[] folderEntries)
            => _videoNamesByListing.GetValue(folderEntries, _workOutVideoNames);

        private string[] WorkOutVideoNames(FileSystemMetadata[] folderEntries)
            => folderEntries
                .Where(entry => !entry.IsDirectory && VideoResolver.IsVideoFile(entry.FullName, _namingOptions))
                .Select(entry => Path.GetFileNameWithoutExtension(entry.FullName))
                .ToArray();
    }
}
