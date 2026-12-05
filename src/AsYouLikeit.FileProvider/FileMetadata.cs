using System;
using System.Collections.Generic;

namespace AsYouLikeIt.FileProviders
{
    /// <summary>
    /// A file's location, size, dates and provider metadata.
    /// </summary>
    public class FileMetadata : IFileMetadata
    {
        public string AbsoluteDirectoryPath { get; set; }

        public string AbsoluteFilePath { get; set; }

        public string FileName { get; set; }

        public string Extension { get; set; }

        public long Size { get; set; }

        public DateTimeOffset LastModified { get; set; }

        public IDictionary<string, string> Metadata { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>
    /// The 1.x name of <see cref="FileMetadata"/>, kept so existing code still compiles.
    /// </summary>
    [Obsolete("Use FileMetadata. This misspelled name will be removed in a future major version.")]
    public class FileMetdataBase : FileMetadata
    {
    }
}
