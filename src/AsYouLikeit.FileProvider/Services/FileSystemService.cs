using AsYouLikeIt.Sdk.Common.Exceptions;
using AsYouLikeIt.Sdk.Common.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AsYouLikeIt.FileProviders.Services
{
    public class FileSystemService : IFileService
    {

        public const string IDENTIFIER = nameof(FileSystemService);

        private const int MaxBufferSize = 100 * 1024 * 1024; // 100 MB

        private static readonly StringComparison PathComparison =
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        private readonly ILogger<FileSystemService> _logger;
        private readonly EnvironmentContext _environmentContext;

        // The content root, as a full path without a trailing separator (unless it is a drive or file system root).
        private readonly string _rootPath;

        // Extra roots (shared drives, mounts) that callers may address with a full path.
        private readonly List<string> _allowedRootPaths;

        public string ImplementationIdentifier => IDENTIFIER;

        public FileSystemService(EnvironmentContext environmentContext, ILogger<FileSystemService> logger)
        {
            _environmentContext = environmentContext ?? throw new ArgumentNullException(nameof(environmentContext));
            if (string.IsNullOrWhiteSpace(environmentContext.ContentRootPath))
            {
                throw new ArgumentException($"{nameof(EnvironmentContext)}.{nameof(EnvironmentContext.ContentRootPath)} is required.", nameof(environmentContext));
            }
            _logger = logger ?? NullLogger<FileSystemService>.Instance;
            _rootPath = NormalizeRoot(environmentContext.ContentRootPath);
            _allowedRootPaths = (environmentContext.AllowedRootPaths ?? new List<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(NormalizeRoot)
                .ToList();
        }

        public Task<List<string>> ListSubDirectoriesAsync(string absoluteDirectoryPath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileSystemPath = GetFilePath(absoluteDirectoryPath);
            var dir = new DirectoryInfo(fileSystemPath);

            var directories = new List<string>();

            if (dir.Exists)
            {
                var dirs = dir.GetDirectories();
                foreach (var d in dirs)
                {
                    directories.Add(d.Name);
                }
                // The file system returns entries in no particular order on Linux; sort by name so results are stable on every platform.
                directories.Sort(StringComparer.OrdinalIgnoreCase);
            }

            return Task.FromResult(directories);
        }


        public Task<List<string>> ListFilesAsync(string absoluteDirectoryPath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileSystemPath = GetFilePath(absoluteDirectoryPath);
            var dir = new DirectoryInfo(fileSystemPath);

            var files = new List<string>();

            if (dir.Exists)
            {
                var fileInfos = dir.GetFiles();
                foreach (var f in fileInfos)
                {
                    if (IsTempFile(f.Name)) continue;
                    files.Add(f.Name);
                }
                files.Sort(StringComparer.OrdinalIgnoreCase);
            }

            return Task.FromResult(files);
        }

        public Task<List<IFileMetadata>> ListFilesWithMetadataAsync(string absoluteDirectoryPath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileSystemPath = GetFilePath(absoluteDirectoryPath);
            var dir = new DirectoryInfo(fileSystemPath);
            var files = new List<IFileMetadata>();
            if (dir.Exists)
            {
                var fileInfos = dir.GetFiles().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase);
                foreach (var f in fileInfos)
                {
                    if (IsTempFile(f.Name)) continue;
                    files.Add(ToMetadata(f));
                }
            }
            return Task.FromResult(files);
        }

        public Task<IFileMetadata> GetFileMetadataAsync(string absoluteFilePath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileSystemPath = GetFilePathValidateExists(absoluteFilePath);
            return Task.FromResult(ToMetadata(new FileInfo(fileSystemPath)));
        }


        public Task DeleteDirectoryAndContentsAsync(string absoluteDirectoryPath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileSystemPath = GetFilePath(absoluteDirectoryPath);
            if (IsARoot(fileSystemPath))
            {
                throw new FriendlyArgumentException(nameof(absoluteDirectoryPath), "Deleting the content root or an allowed root is not allowed. Pass a directory below it.");
            }
            var dir = new DirectoryInfo(fileSystemPath);
            if (dir.Exists)
            {
                dir.Delete(recursive: true);
            }
            return Task.CompletedTask;
        }

        public Task<bool> ExistsAsync(string absoluteFilePath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileSystemPath = GetFilePath(absoluteFilePath);
            return Task.FromResult(File.Exists(fileSystemPath));
        }

        public Task WriteAllBytesAsync(string absoluteFilePath, IEnumerable<byte> data, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }
            var fileSystemPath = GetFilePathForWrite(absoluteFilePath);
            var bytes = data as byte[] ?? data.ToArray();
            return WriteAtomicallyAsync(fileSystemPath, 81920, fs => fs.WriteAsync(bytes, 0, bytes.Length, cancellationToken), cancellationToken);
        }

        public async Task WriteStreamAsync(string absoluteFilePath, Stream stream, int bufferSize = 4 * 1024 * 1024, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PathGuard.ValidateReadableStream(stream, nameof(stream));
            PathGuard.ValidateBufferSize(bufferSize, nameof(bufferSize), MaxBufferSize);

            if (stream.CanSeek)
            {
                _logger.LogDebug("WriteStreamAsync '{Path}' - stream length: {Length}", absoluteFilePath, stream.Length);
            }
            else
            {
                _logger.LogDebug("WriteStreamAsync '{Path}' - stream does not support length", absoluteFilePath);
            }

            var fileSystemPath = GetFilePathForWrite(absoluteFilePath);
            await WriteAtomicallyAsync(fileSystemPath, bufferSize, fs => stream.CopyToAsync(fs, bufferSize, cancellationToken), cancellationToken);
            _logger.LogInformation("Completed upload of {Path} to file system.", absoluteFilePath);
        }


        public Task WriteAllTextAsync(string absoluteFilePath, string contents, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (contents == null)
            {
                throw new ArgumentNullException(nameof(contents));
            }
            var fileSystemPath = GetFilePathForWrite(absoluteFilePath);
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(contents);
            return WriteAtomicallyAsync(fileSystemPath, 81920, fs => fs.WriteAsync(bytes, 0, bytes.Length, cancellationToken), cancellationToken);
        }

        public Task<Stream> GetStreamAsync(string absoluteFilePath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileSystemPath = GetFilePathValidateExists(absoluteFilePath);
            try
            {
                Stream stream = new FileStream(fileSystemPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                return Task.FromResult(stream);
            }
            catch (FileNotFoundException)
            {
                throw new DataNotFoundException($"File not found: {absoluteFilePath}");
            }
        }

        public Task<byte[]> ReadAllBytesAsync(string absoluteFilePath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileSystemPath = GetFilePathValidateExists(absoluteFilePath);
            return File.ReadAllBytesAsync(fileSystemPath, cancellationToken);
        }

        public async Task<string> ReadAllTextAsync(string absoluteFilePath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileSystemPath = GetFilePathValidateExists(absoluteFilePath);
            var bytes = await File.ReadAllBytesAsync(fileSystemPath, cancellationToken);
            return Encoding.UTF8.GetString(bytes);
        }

        public Task DeleteAsync(string absoluteFilePath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileSystemPath = GetFilePathValidateExists(absoluteFilePath);
            File.Delete(fileSystemPath);
            return Task.CompletedTask;
        }

        #region helpers

        // Temporary files are named ".~fp-{32 hex}.tmp" (42 characters) next to the target, so any name that fits
        // the file system's limit can be written; listings skip them.
        private static readonly Regex TempFileName = new Regex(@"^\.~fp-[0-9a-f]{32}\.tmp$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static bool IsTempFile(string name) => TempFileName.IsMatch(name);

        /// <summary>
        /// Writes to a temporary file in the same folder, then swaps it into place, so readers never see a
        /// half-written file and a failed write leaves the previous version intact.
        /// </summary>
        private static async Task WriteAtomicallyAsync(string targetPath, int bufferSize, Func<FileStream, Task> write, CancellationToken cancellationToken)
        {
            var directory = Path.GetDirectoryName(targetPath) ?? string.Empty;
            var tempPath = Path.Combine(directory, ".~fp-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var fileStream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    await write(fileStream).ConfigureAwait(false);
                    await fileStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
                cancellationToken.ThrowIfCancellationRequested();
                MoveIntoPlace(tempPath, targetPath);
            }
            catch
            {
                try { File.Delete(tempPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        private static void MoveIntoPlace(string tempPath, string targetPath)
        {
            if (File.Exists(targetPath))
            {
                File.Replace(tempPath, targetPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                return;
            }
            try
            {
                File.Move(tempPath, targetPath);
            }
            catch (IOException) when (File.Exists(targetPath))
            {
                // Another writer created the file between the check and the move.
                File.Replace(tempPath, targetPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
        }

        private IFileMetadata ToMetadata(FileInfo f)
        {
            var file = new FileMetadata
            {
                AbsoluteDirectoryPath = GetAbsolutePath(f.Directory?.FullName), // path relative to the content root, e.g. "content/uploads"
                AbsoluteFilePath = GetAbsolutePath(f.FullName), // path relative to the content root, e.g. "content/uploads/myfile.txt"
                FileName = f.Name,
                Extension = GetFileExtenstion(f.Name),
                Size = f.Length,
                LastModified = new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero)
            };
            file.Metadata ??= new Dictionary<string, string>(StringComparer.Ordinal);
            file.Metadata["FullPath"] = f.FullName;
            file.Metadata["FullDirectoryPath"] = f.Directory?.FullName;
            return file;
        }

        private static string NormalizeRoot(string contentRootPath)
        {
            var full = Path.GetFullPath(contentRootPath.Trim());
            var trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            // Keep the separator on a file system or drive root ("/" or "C:\"), where it is part of the path.
            if (trimmed.Length == 0 || trimmed.EndsWith(Path.VolumeSeparatorChar.ToString(), StringComparison.Ordinal))
            {
                return full;
            }
            return trimmed;
        }

        private bool IsUnderRoot(string fullPath) => IsUnder(fullPath, _rootPath);

        private bool IsUnderAllowedRoot(string fullPath) => _allowedRootPaths.Any(root => IsUnder(fullPath, root));

        private bool IsARoot(string fullPath) =>
            string.Equals(fullPath, _rootPath, PathComparison)
            || _allowedRootPaths.Any(root => string.Equals(fullPath, root, PathComparison));

        private static bool IsUnder(string fullPath, string root)
        {
            if (string.Equals(fullPath, root, PathComparison))
            {
                return true;
            }
            // Compare on a separator boundary, so a root of "C:\data" does not match "C:\data2".
            var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? root
                : root + Path.DirectorySeparatorChar;
            return fullPath.StartsWith(rootWithSeparator, PathComparison);
        }

        private string GetAbsolutePath(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath))
            {
                return string.Empty;
            }

            if (!IsUnderRoot(fullPath))
            {
                if (IsUnderAllowedRoot(fullPath))
                {
                    // Files on an allowed root are addressed by their full path, so return it unchanged.
                    return fullPath;
                }
                // if the full path is not under any root, return it as is, this should not happen in normal circumstances
                _logger.LogWarning("The full path '{FullPath}' is not under the content root path '{RootPath}'", fullPath, _rootPath);
                return fullPath;
            }

            return fullPath.Substring(_rootPath.Length).SwitchBackSlashToForwardSlash().StripAllLeadingAndTrailingSlashes();
        }

        /// <summary>
        /// Maps a path onto the local file system. A full path under one of
        /// <see cref="EnvironmentContext.AllowedRootPaths"/> is used as is; any other path is taken as
        /// relative to the content root. A path that would resolve outside every root is refused.
        /// </summary>
        private string GetFilePath(string absoluteFilePath)
        {
            PathGuard.ValidatePath(absoluteFilePath, nameof(absoluteFilePath));

            if (_allowedRootPaths.Count > 0 && Path.IsPathRooted(absoluteFilePath.Trim()))
            {
                var candidate = Path.GetFullPath(absoluteFilePath.Trim());
                if (IsUnderAllowedRoot(candidate))
                {
                    return candidate;
                }
            }

            // Accept either slash from callers, then join with this platform's separator.
            // (Joining with '\' on Linux or macOS produces a single file whose name contains backslashes.)
            var relative = absoluteFilePath.Trim()
                .Replace('\\', '/')
                .Trim('/')
                .Replace('/', Path.DirectorySeparatorChar);

            var fullPath = relative.Length == 0
                ? _rootPath
                : Path.GetFullPath(Path.Combine(_rootPath, relative));

            if (!IsUnderRoot(fullPath))
            {
                throw new FriendlyArgumentException(nameof(absoluteFilePath), $"{nameof(absoluteFilePath)} '{absoluteFilePath}' resolves outside the content root.");
            }

            return fullPath;
        }

        private string GetFilePathForWrite(string absoluteFilePath)
        {
            var fileSystemPath = GetFilePath(absoluteFilePath);
            if (IsARoot(fileSystemPath))
            {
                throw new FriendlyArgumentException(nameof(absoluteFilePath), $"{nameof(absoluteFilePath)} must name a file.");
            }
            var directory = Path.GetDirectoryName(fileSystemPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            return fileSystemPath;
        }

        private string GetFilePathValidateExists(string absoluteFilePath)
        {
            var fileName = GetFilePath(absoluteFilePath);
            if (!File.Exists(fileName))
            {
                // Report the caller's path, not the server's disk layout.
                throw new DataNotFoundException($"File not found: {absoluteFilePath}");
            }
            return fileName;
        }

        private string GetFileExtenstion(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
            {
                return string.Empty;
            }
            var lastDotIndex = fileName.LastIndexOf('.');
            if (lastDotIndex < 0 || lastDotIndex == fileName.Length - 1)
            {
                return string.Empty; // No extension found
            }
            return fileName.Substring(lastDotIndex)?.ToLowerInvariant();
        }

        #endregion
    }
}
