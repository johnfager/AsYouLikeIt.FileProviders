using System;
using System.Collections.Generic;
using System.Text;
using Metadata = System.Collections.Generic.IDictionary<string, string>;

namespace AsYouLikeIt.FileProviders
{
    public interface IFileMetadata
    {

        /// <summary>
        /// The folder that holds the file, in the form the service accepts as a path: relative to the content root
        /// (or a full path under an allowed root) for the file system, and "container/folder" for Azure.
        /// </summary>
        string AbsoluteDirectoryPath { get; set; }

        /// <summary>
        /// The file's path, in the form the service accepts, so it can be passed straight back to the service.
        /// </summary>
        string AbsoluteFilePath { get; set; }

        /// <summary>
        /// Gets or sets the file name.
        /// </summary>
        string FileName { get; set; }

        /// <summary>
        /// Gets or sets the file extension (e.g., ".txt", ".jpg"). This is typically used for file type identification and handling.
        /// </summary>
        string Extension { get; set; }

        /// <summary>
        /// Gets or sets the size of the file in bytes.
        /// </summary>
        long Size { get; set; }

        /// <summary>
        /// Gets or sets the date and time when the file was last modified.
        /// </summary>
        DateTimeOffset LastModified { get; set; }

        /// <summary>
        /// Gets or sets the metadata associated with the file.
        /// </summary>
        Metadata Metadata { get; set; }
    }
}
