using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace AsYouLikeIt.FileProviders.Services
{
    /// <summary>
    /// File operations over a storage location. Paths use '/' (or '\') between segments.
    /// For <see cref="AzureBlobFileService"/> the first segment is the container name.
    /// For <see cref="FileSystemService"/> paths are relative to the content root, or full paths under an allowed root.
    /// </summary>
    public interface IFileService
    {
        string ImplementationIdentifier { get; }

        /// <summary>Lists the names of the folders directly under a folder, sorted by name.</summary>
        Task<List<string>> ListSubDirectoriesAsync(string absoluteDirectoryPath, CancellationToken cancellationToken = default);

        /// <summary>Lists the names of the files directly under a folder, sorted by name.</summary>
        Task<List<string>> ListFilesAsync(string absoluteDirectoryPath, CancellationToken cancellationToken = default);

        /// <summary>Lists the files directly under a folder with their size, dates and metadata.</summary>
        Task<List<IFileMetadata>> ListFilesWithMetadataAsync(string absoluteDirectoryPath, CancellationToken cancellationToken = default);

        /// <summary>Gets one file's size, dates and metadata. Throws <c>DataNotFoundException</c> when it does not exist.</summary>
        Task<IFileMetadata> GetFileMetadataAsync(string absoluteFilePath, CancellationToken cancellationToken = default);

        /// <summary>Deletes a folder and everything below it. Deleting a root is refused.</summary>
        Task DeleteDirectoryAndContentsAsync(string absoluteDirectoryPath, CancellationToken cancellationToken = default);

        Task<bool> ExistsAsync(string absoluteFilePath, CancellationToken cancellationToken = default);

        /// <summary>Reads a whole file. Throws <c>DataNotFoundException</c> when it does not exist.</summary>
        Task<byte[]> ReadAllBytesAsync(string absoluteFilePath, CancellationToken cancellationToken = default);

        /// <summary>
        /// Opens a read-only stream over a file without loading it into memory. The caller must dispose it.
        /// Throws <c>DataNotFoundException</c> when the file does not exist.
        /// </summary>
        Task<Stream> GetStreamAsync(string absoluteFilePath, CancellationToken cancellationToken = default);

        /// <summary>Creates or replaces a file. Missing folders are created.</summary>
        Task WriteAllBytesAsync(string absoluteFilePath, IEnumerable<byte> data, CancellationToken cancellationToken = default);

        /// <summary>
        /// Creates or replaces a file from a stream, reading it in chunks of <paramref name="bufferSize"/> bytes.
        /// The stream is read to its end and is not disposed.
        /// </summary>
        /// <param name="bufferSize">Defaults to 4 MB.</param>
        Task WriteStreamAsync(string absoluteFilePath, Stream stream, int bufferSize = 4 * 1024 * 1024, CancellationToken cancellationToken = default);

        /// <summary>Creates or replaces a file with UTF-8 text.</summary>
        Task WriteAllTextAsync(string absoluteFilePath, string content, CancellationToken cancellationToken = default);

        /// <summary>Deletes a file. Throws <c>DataNotFoundException</c> when it does not exist.</summary>
        Task DeleteAsync(string absoluteFilePath, CancellationToken cancellationToken = default);

        /// <summary>Reads a whole file as UTF-8 text. Throws <c>DataNotFoundException</c> when it does not exist.</summary>
        Task<string> ReadAllTextAsync(string absoluteFilePath, CancellationToken cancellationToken = default);
    }
}
