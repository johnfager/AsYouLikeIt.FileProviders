using AsYouLikeIt.Sdk.Common.Exceptions;
using AsYouLikeIt.Sdk.Common.Extensions;
using AsYouLikeIt.Sdk.Common.Utilities;
using Azure;
using Azure.Core;
using Azure.Identity;
using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AsYouLikeIt.FileProviders.Services
{
    public class AzureBlobFileService : IFileService
    {
        public const string IDENTIFIER = nameof(AzureBlobFileService);

        private readonly StorageAccountConfig _storageAccountConfig;
        private readonly ILogger<AzureBlobFileService> _logger;

        public string ImplementationIdentifier => IDENTIFIER;

        public AzureBlobFileService(StorageAccountConfig storageAccountConfig, ILogger<AzureBlobFileService> logger)
            : this(storageAccountConfig, logger, credential: null)
        {
        }

        /// <summary>
        /// Creates the service. The account is reached with, in order:
        /// <see cref="StorageAccountConfig.ConnectionString"/>; then <see cref="StorageAccountConfig.StorageAccountName"/> with
        /// <see cref="StorageAccountConfig.AccessKey"/>; then a Microsoft Entra ID token from <paramref name="credential"/>
        /// or, when it is null, <c>DefaultAzureCredential</c> (managed identity in Azure, your developer sign-in locally).
        /// Token access needs the "Storage Blob Data Contributor" role on the account.
        /// </summary>
        public AzureBlobFileService(StorageAccountConfig storageAccountConfig, ILogger<AzureBlobFileService> logger, TokenCredential credential)
        {
            _storageAccountConfig = storageAccountConfig ?? throw new ArgumentNullException(nameof(storageAccountConfig));
            _logger = logger ?? NullLogger<AzureBlobFileService>.Instance;

            // Clients are thread safe and meant to be reused; building one per call also re-parses the connection string.
            _blobServiceClient = CreateServiceClient(_storageAccountConfig, credential);
        }

        private static BlobServiceClient CreateServiceClient(StorageAccountConfig config, TokenCredential credential)
        {
            if (!string.IsNullOrWhiteSpace(config.ConnectionString))
            {
                return new BlobServiceClient(config.ConnectionString);
            }

            var serviceUri = GetServiceUri(config);

            if (!string.IsNullOrWhiteSpace(config.AccessKey))
            {
                if (string.IsNullOrWhiteSpace(config.StorageAccountName))
                {
                    throw new ArgumentException($"{nameof(StorageAccountConfig)}.{nameof(StorageAccountConfig.StorageAccountName)} is required with {nameof(StorageAccountConfig.AccessKey)}.", nameof(config));
                }
                return new BlobServiceClient(serviceUri, new StorageSharedKeyCredential(config.StorageAccountName.Trim(), config.AccessKey.Trim()));
            }

            if (credential == null)
            {
                var options = new DefaultAzureCredentialOptions();
                if (!string.IsNullOrWhiteSpace(config.ManagedIdentityClientId))
                {
                    options.ManagedIdentityClientId = config.ManagedIdentityClientId.Trim();
                }
                credential = new DefaultAzureCredential(options);
            }
            return new BlobServiceClient(serviceUri, credential);
        }

        private static Uri GetServiceUri(StorageAccountConfig config)
        {
            if (!string.IsNullOrWhiteSpace(config.ServiceUri))
            {
                return new Uri(config.ServiceUri.Trim());
            }
            if (string.IsNullOrWhiteSpace(config.StorageAccountName))
            {
                throw new ArgumentException(
                    $"Set {nameof(StorageAccountConfig)}.{nameof(StorageAccountConfig.ConnectionString)}, {nameof(StorageAccountConfig.ServiceUri)} or {nameof(StorageAccountConfig.StorageAccountName)}.",
                    nameof(config));
            }
            var endpointSuffix = string.IsNullOrWhiteSpace(config.EndpointSuffix) ? "core.windows.net" : config.EndpointSuffix.Trim();
            return new Uri($"https://{config.StorageAccountName.Trim()}.blob.{endpointSuffix}");
        }

        /// <summary>
        /// Returns true when the container exists (for a container-only path) or when at least one blob exists below the directory.
        /// Blob storage has no real directories, so an empty "directory" does not exist.
        /// </summary>
        public async Task<bool> DirectoryExistsAsync(string absoluteDirectoryPath, CancellationToken cancellationToken = default)
        {
            var blobPath = GetBlobPath(absoluteDirectoryPath, rootPathIsOk: true);
            var blobContainerClient = _blobServiceClient.GetBlobContainerClient(blobPath.ContainerName);
            if (!await blobContainerClient.ExistsAsync(cancellationToken))
            {
                return false;
            }
            if (string.IsNullOrEmpty(blobPath.Path))
            {
                return true;
            }
            await foreach (var _ in blobContainerClient.GetBlobsAsync(traits: BlobTraits.None, states: BlobStates.None, prefix: blobPath.Path + "/", cancellationToken: cancellationToken))
            {
                return true;
            }
            return false;
        }

        public async Task DeleteDirectoryAndContentsAsync(string absoluteDirectoryPath, CancellationToken cancellationToken = default)
        {
            var blobPath = this.GetBlobPath(absoluteDirectoryPath, rootPathIsOk: true);
            var blobContainerClient = await GetBlobContainerClientAsync(absoluteDirectoryPath, rootPathIsOk: true, cancellationToken: cancellationToken);

            // The trailing '/' matters: without it, deleting "reports/2024" would also delete "reports/2024-archive/...".
            var prefix = string.IsNullOrEmpty(blobPath.Path) ? null : blobPath.Path + "/";
            await foreach (BlobItem blobItem in blobContainerClient.GetBlobsAsync(traits: BlobTraits.None, states: BlobStates.None, prefix: prefix, cancellationToken: cancellationToken))
            {
                await blobContainerClient.DeleteBlobIfExistsAsync(blobItem.Name, DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: cancellationToken);
                _logger.LogDebug("Deleted blob: {BlobName}", blobItem.Name);
            }
        }

        public async Task<List<string>> ListSubDirectoriesAsync(string absoluteDirectoryPath, CancellationToken cancellationToken = default)
        {
            var blobPath = this.GetBlobPath(absoluteDirectoryPath, rootPathIsOk: true);
            var blobContainerClient = await GetBlobContainerClientAsync(absoluteDirectoryPath, rootPathIsOk: true, cancellationToken: cancellationToken);

            var directories = new List<string>();

            var prefix = (blobPath.Path == string.Empty || blobPath.Path == null) ? blobPath.Path : blobPath.Path + "/";

            await foreach (var blobHierarchyItem in blobContainerClient.GetBlobsByHierarchyAsync(traits: BlobTraits.None, states: BlobStates.None, prefix: prefix, delimiter: "/", cancellationToken: cancellationToken))
            {
                if (blobHierarchyItem.IsPrefix && !string.Equals(blobHierarchyItem.Prefix, blobPath.Path))
                {
                    string childDirectory = blobHierarchyItem.Prefix.Substring(blobPath.Path.Length).StripAllLeadingAndTrailingSlashes();
                    directories.Add(childDirectory);
                }
            }

            return directories;
        }

        public async Task<List<string>> ListFilesAsync(string absoluteDirectoryPath, CancellationToken cancellationToken = default)
        {
            var blobPath = this.GetBlobPath(absoluteDirectoryPath, rootPathIsOk: true);
            var blobContainerClient = await GetBlobContainerClientAsync(absoluteDirectoryPath, rootPathIsOk: true, cancellationToken: cancellationToken);

            var files = new List<string>();


            var prefix = (blobPath.Path == string.Empty || blobPath.Path == null) ? blobPath.Path : blobPath.Path + "/";

            await foreach (var blobHierarchyItem in blobContainerClient.GetBlobsByHierarchyAsync(traits: BlobTraits.None, states: BlobStates.None, prefix: prefix, delimiter: "/", cancellationToken: cancellationToken))
            {
                if (!blobHierarchyItem.IsPrefix)
                {
                    var fileName = blobHierarchyItem.Blob.Name.Substring(blobPath.Path.Length).StripAllLeadingAndTrailingSlashes();
                    files.Add(fileName);
                }
            }

            return files;
        }

        public async Task<List<IFileMetadata>> ListFilesWithMetadataAsync(string absoluteDirectoryPath, CancellationToken cancellationToken = default)
        {
            var blobPath = this.GetBlobPath(absoluteDirectoryPath, rootPathIsOk: true);
            var blobContainerClient = await GetBlobContainerClientAsync(absoluteDirectoryPath, rootPathIsOk: true, cancellationToken: cancellationToken);

            var files = new List<IFileMetadata>();

            var prefix = (blobPath.Path == string.Empty || blobPath.Path == null) ? blobPath.Path : blobPath.Path + "/";

            await foreach (var blobHierarchyItem in blobContainerClient.GetBlobsByHierarchyAsync(traits: BlobTraits.All, states: BlobStates.None, prefix: prefix, delimiter: "/", cancellationToken: cancellationToken))
            {

                if (!blobHierarchyItem.IsPrefix)
                {
                    var fileName = blobHierarchyItem.Blob.Name.Substring(blobPath.Path.Length).StripAllLeadingAndTrailingSlashes();
                    var file = new FileMetadata
                    {
                        AbsoluteDirectoryPath = Format.PathMergeForwardSlashes(blobPath.ContainerName, blobPath.Path).StripAllLeadingAndTrailingSlashes(), // relative directory path from the base directory (for display/storage purposes)
                        AbsoluteFilePath = Format.PathMergeForwardSlashes(blobPath.ContainerName, blobPath.Path, fileName),
                        FileName = fileName,
                        Size = blobHierarchyItem.Blob.Properties.ContentLength ?? 0, // size in bytes
                        LastModified = blobHierarchyItem.Blob.Properties.LastModified ?? DateTimeOffset.UtcNow, // last modified date
                        Extension = GetFileExtenstion(blobHierarchyItem.Blob.Name.Substring(blobPath.Path.Length))// file extension
                    };

                    file.Metadata = blobHierarchyItem.Blob.Metadata;

                    file.Metadata ??= new Dictionary<string, string>(StringComparer.Ordinal); // ensure it's not null
                    file.Metadata["ContentHash"] = GetContentHash(blobHierarchyItem.Blob.Properties.ContentHash); // add content hash to metadata if available
                    file.Metadata["ContentType"] = blobHierarchyItem.Blob.Properties.ContentType; // add content type to metadata if available, this can be useful for serving files correctly

                    // add metadata if available
                    files.Add(file);
                }
            }

            return files;
        }

        public async Task<IFileMetadata> GetFileMetadataAsync(string absoluteFilePath, CancellationToken cancellationToken = default)
        {
            var (blobClient, blobPath) = await GetBlobClientAndBlobPathAsync(absoluteFilePath, cancellationToken: cancellationToken);

            BlobProperties properties;
            try
            {
                properties = (await blobClient.GetPropertiesAsync(cancellationToken: cancellationToken)).Value;
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                throw new DataNotFoundException($"File not found: {absoluteFilePath}");
            }

            // blobPath.Path includes the file name, e.g. "folder/sub/file.txt".
            var lastSlash = blobPath.Path.LastIndexOf('/');
            var directory = lastSlash < 0 ? string.Empty : blobPath.Path.Substring(0, lastSlash);
            var fileName = blobPath.Path.Substring(lastSlash + 1);

            var file = new FileMetadata
            {
                AbsoluteDirectoryPath = string.IsNullOrEmpty(directory) ? blobPath.ContainerName : Format.PathMergeForwardSlashes(blobPath.ContainerName, directory),
                AbsoluteFilePath = Format.PathMergeForwardSlashes(blobPath.ContainerName, blobPath.Path),
                FileName = fileName,
                Extension = GetFileExtenstion(fileName),
                Size = properties.ContentLength,
                LastModified = properties.LastModified,
                Metadata = properties.Metadata
            };

            file.Metadata ??= new Dictionary<string, string>(StringComparer.Ordinal);
            file.Metadata["ContentHash"] = GetContentHash(properties.ContentHash);
            file.Metadata["ContentType"] = properties.ContentType;

            return file;
        }

        public async Task<bool> ExistsAsync(string absoluteFilePath, CancellationToken cancellationToken = default)
        {
            var blobClient = await GetBlobClientAsync(absoluteFilePath, cancellationToken);
            return await blobClient.ExistsAsync(cancellationToken);
        }

        public async Task WriteAllBytesAsync(string absoluteFilePath, IEnumerable<byte> data, CancellationToken cancellationToken = default)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }
            var (blobClient, blobPath) = await GetBlobClientAndBlobPathAsync(absoluteFilePath, forWrite: true, cancellationToken: cancellationToken);
            var bytes = data as byte[] ?? data.ToArray();

            byte[] checksum;
            using (var md5 = MD5.Create()) // Content-MD5 is Azure's integrity header, not a security use
            {
                checksum = md5.ComputeHash(bytes);
            }

            // One request sets content, headers and metadata together. Setting headers afterwards
            // replaces all of them (wiping ContentType), and a failure between calls leaves a half-written blob.
            var options = new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentHash = checksum, ContentType = ContentTypes.FromFileName(blobPath.Path) },
                Metadata = BuildMetadata(absoluteFilePath, blobPath)
            };

            using (var stream = new MemoryStream(bytes, writable: false))
            {
                await blobClient.UploadAsync(stream, options, cancellationToken);
            }
        }

        public Task WriteAllTextAsync(string absoluteFilePath, string content, CancellationToken cancellationToken = default)
        {
            if (content == null)
            {
                throw new ArgumentNullException(nameof(content));
            }
            var data = Encoding.UTF8.GetBytes(content);
            return WriteAllBytesAsync(absoluteFilePath, data, cancellationToken);
        }

        /// <summary>
        /// Uploads a stream in blocks of <paramref name="bufferSize"/> bytes.
        /// </summary>
        /// <param name="absoluteFilePath">Container and blob path, e.g. "container/folder/file.bin".</param>
        /// <param name="stream">A readable stream. It is read to the end and not disposed.</param>
        /// <param name="bufferSize">Block size in bytes. Defaults to 4 MB; at most 4000 MiB, the Azure block limit.</param>
        public async Task WriteStreamAsync(string absoluteFilePath, Stream stream, int bufferSize = 4 * 1024 * 1024, CancellationToken cancellationToken = default)
        {
            PathGuard.ValidateReadableStream(stream, nameof(stream));
            PathGuard.ValidateBufferSize(bufferSize, nameof(bufferSize), MaxBlockSize);

            var (blockBlobClient, blobPath) = await GetBlockBlobClientAsync(absoluteFilePath, cancellationToken);

            var blockList = new List<string>();
            int blockId = 0;
            byte[] buffer = new byte[bufferSize];
            int bytesRead;
            long totalBytesRead = 0;
            long totalBytes = 0;

            if (stream.CanSeek)
            {
                totalBytes = stream.Length - stream.Position;
                _logger.LogDebug("WriteStreamAsync '{Path}' - stream length: {Length}", absoluteFilePath, totalBytes);
            }
            else
            {
                _logger.LogDebug("WriteStreamAsync '{Path}' - stream does not support length", absoluteFilePath);
            }

            byte[] hash;
            using (var md5 = MD5.Create()) // Content-MD5 is Azure's integrity header, not a security use
            {
                while ((bytesRead = await ReadFullBlockAsync(stream, buffer, cancellationToken)) > 0)
                {
                    if (blockId >= MaxBlockCount)
                    {
                        throw new InvalidOperationException($"'{absoluteFilePath}' needs more than {MaxBlockCount} blocks of {bufferSize} bytes. Use a larger {nameof(bufferSize)}.");
                    }

                    using (var chunkStream = new MemoryStream(buffer, 0, bytesRead, writable: false))
                    {
                        string blockIdBase64 = Convert.ToBase64String(BitConverter.GetBytes(blockId));
                        await blockBlobClient.StageBlockAsync(blockIdBase64, chunkStream, cancellationToken: cancellationToken);
                        blockList.Add(blockIdBase64);
                        blockId++;
                    }

                    totalBytesRead += bytesRead;
                    md5.TransformBlock(buffer, 0, bytesRead, null, 0);

                    if (totalBytes > 0)
                    {
                        _logger.LogDebug("Uploaded {Bytes} bytes of {Path} to blob storage, {Percent:P2} complete.", bytesRead, absoluteFilePath, (double)totalBytesRead / totalBytes);
                    }
                    else
                    {
                        _logger.LogDebug("Uploaded {Bytes} bytes of {Path} to blob storage.", bytesRead, absoluteFilePath);
                    }
                }
                md5.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                hash = md5.Hash;
            }

            // Headers and metadata go with the commit, so the blob never exists without them.
            await blockBlobClient.CommitBlockListAsync(blockList, new CommitBlockListOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentHash = hash, ContentType = ContentTypes.FromFileName(blobPath.Path) },
                Metadata = BuildMetadata(absoluteFilePath, blobPath)
            }, cancellationToken);
            _logger.LogInformation("Completed upload of {Path} to blob storage.", absoluteFilePath);
        }

        public async Task<Stream> GetStreamAsync(string absoluteFilePath, CancellationToken cancellationToken = default)
        {
            var blobClient = await GetBlobClientAsync(absoluteFilePath, cancellationToken);
            try
            {
                // Streams the blob in chunks instead of downloading it into memory first.
                return await blobClient.OpenReadAsync(new BlobOpenReadOptions(allowModifications: false), cancellationToken);
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                throw new DataNotFoundException($"File not found: {absoluteFilePath}");
            }
        }

        public async Task<byte[]> ReadAllBytesAsync(string absoluteFilePath, CancellationToken cancellationToken = default)
        {
            var blobClient = await GetBlobClientAsync(absoluteFilePath, cancellationToken);
            using (var msRead = new MemoryStream())
            {
                try
                {
                    await blobClient.DownloadToAsync(msRead, cancellationToken);
                }
                catch (RequestFailedException ex) when (ex.Status == 404)
                {
                    throw new DataNotFoundException($"File not found: {absoluteFilePath}");
                }
                return msRead.ToArray();
            }
        }

        public async Task DeleteAsync(string absoluteFilePath, CancellationToken cancellationToken = default)
        {
            var blobClient = await GetBlobClientAsync(absoluteFilePath, cancellationToken);
            if (!await blobClient.DeleteIfExistsAsync(cancellationToken: cancellationToken))
            {
                throw new DataNotFoundException($"File not found: {absoluteFilePath}");
            }
        }

        public async Task<string> ReadAllTextAsync(string absoluteFilePath, CancellationToken cancellationToken = default)
        {
            var bytes = await ReadAllBytesAsync(absoluteFilePath, cancellationToken);
            return Encoding.UTF8.GetString(bytes);
        }

        #region helpers

        private const int MaxBlockSize = int.MaxValue; // Azure allows 4000 MiB per block; a byte[] buffer cannot exceed int.MaxValue.
        private const int MaxBlockCount = 50_000; // Azure's limit of committed blocks per blob.

        // Azure container names: 3-63 characters, lowercase letters, digits and single hyphens, starting and ending with a letter or digit.
        private static readonly Regex ContainerNameRegex = new Regex("^(?=.{3,63}$)[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly HashSet<string> SpecialContainerNames = new HashSet<string>(StringComparer.Ordinal) { "$root", "$web", "$logs" };

        private readonly BlobServiceClient _blobServiceClient;

        // Containers already created (or confirmed) by this instance, so CreateIfNotExists runs once per container, not per call.
        private readonly ConcurrentDictionary<string, bool> _knownContainers = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);

        private async Task<BlobContainerClient> GetBlobContainerClientAsync(string pathPrefix, bool rootPathIsOk = false, CancellationToken cancellationToken = default)
        {
            var blobPath = GetBlobPath(pathPrefix, rootPathIsOk);
            return await GetContainerAsync(blobPath.ContainerName, cancellationToken);
        }

        private async Task<BlobContainerClient> GetContainerAsync(string containerName, CancellationToken cancellationToken = default)
        {
            var blobContainerClient = _blobServiceClient.GetBlobContainerClient(containerName);
            if (!_knownContainers.ContainsKey(containerName))
            {
                await blobContainerClient.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken);
                _knownContainers.TryAdd(containerName, true);
            }
            return blobContainerClient;
        }

        private async Task<(BlobClient BlobClient, BlobPath BlobPath)> GetBlobClientAndBlobPathAsync(string absolutePath, bool forWrite = false, CancellationToken cancellationToken = default)
        {
            var blobPath = GetBlobPath(absolutePath);
            // Reads, exists and deletes do not create containers; a missing container simply means a missing blob.
            var blobContainerClient = forWrite
                ? await GetContainerAsync(blobPath.ContainerName, cancellationToken)
                : _blobServiceClient.GetBlobContainerClient(blobPath.ContainerName);
            return (blobContainerClient.GetBlobClient(blobPath.Path), blobPath);
        }

        private async Task<(BlockBlobClient BlockBlobClient, BlobPath BlobPath)> GetBlockBlobClientAsync(string absolutePath, CancellationToken cancellationToken = default)
        {
            var blobPath = GetBlobPath(absolutePath);
            var blobContainerClient = await GetContainerAsync(blobPath.ContainerName, cancellationToken);
            return (blobContainerClient.GetBlockBlobClient(blobPath.Path), blobPath);
        }

        private async Task<BlobClient> GetBlobClientAsync(string absolutePath, CancellationToken cancellationToken) => (await GetBlobClientAndBlobPathAsync(absolutePath, cancellationToken: cancellationToken)).BlobClient;

        private BlobPath GetBlobPath(string absoluteFilePath, bool rootPathIsOk = false)
        {
            PathGuard.ValidatePath(absoluteFilePath, nameof(absoluteFilePath));
            if (string.IsNullOrWhiteSpace(absoluteFilePath))
            {
                throw new FriendlyArgumentException(nameof(absoluteFilePath), $"{nameof(absoluteFilePath)} must start with a container name.");
            }

            var originalFileName = absoluteFilePath.SwitchBackSlashToForwardSlash().SplitStringAndTrim("/").ToList().LastOrDefault() ?? string.Empty;
            var blobFilePath = absoluteFilePath.MakeBlobNameSafe(makeLower: _storageAccountConfig.UseLowerCase);
            _logger.LogDebug("blobFilePath: {BlobFilePath}", blobFilePath);
            var segments = blobFilePath.SplitStringAndTrim("/").ToList();

            // Characters MakeBlobNameSafe strips can leave an empty, "." or ".." segment behind (e.g. "a/.?./b").
            if (segments.Count == 0 || segments.Any(x => x.Length == 0 || x == "." || x == ".."))
            {
                throw new FriendlyArgumentException(nameof(absoluteFilePath), $"{nameof(absoluteFilePath)} '{absoluteFilePath}' is not valid.");
            }

            var containerName = segments[0];
            if (!SpecialContainerNames.Contains(containerName) && !ContainerNameRegex.IsMatch(containerName))
            {
                throw new FriendlyArgumentException(nameof(absoluteFilePath),
                    $"Container name '{containerName}' is not valid. Use 3 to 63 lowercase letters, digits and single hyphens, or set {nameof(StorageAccountConfig.UseLowerCase)}.");
            }

            if (segments.Count == 1 && rootPathIsOk)
            {
                return new BlobPath() { ContainerName = containerName, Path = string.Empty, OriginalPathCase = absoluteFilePath, OriginalFileNameCase = originalFileName };
            }
            else if (segments.Count < 2)
            {
                throw new FriendlyArgumentException(nameof(absoluteFilePath), $"{nameof(absoluteFilePath)} '{absoluteFilePath}' is not valid.");
            }

            return new BlobPath() { ContainerName = containerName, Path = Format.PathMergeForwardSlashes(segments.Skip(1).ToArray()), OriginalPathCase = absoluteFilePath, OriginalFileNameCase = originalFileName };
        }

        private static Dictionary<string, string> BuildMetadata(string absoluteFilePath, BlobPath blobPath) => new Dictionary<string, string>
        {
            { "absoluteFilePath", ToMetadataValue(absoluteFilePath) },
            { "originalFileNameCase", ToMetadataValue(blobPath.OriginalFileNameCase) }
        };

        /// <summary>
        /// Blob metadata values travel as HTTP headers and must be printable ASCII. Values that are not
        /// are percent-encoded (UTF-8), so a name like "résumé.pdf" no longer fails the upload.
        /// </summary>
        private static string ToMetadataValue(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }
            foreach (var c in value)
            {
                if (c < 0x20 || c > 0x7E)
                {
                    return Uri.EscapeDataString(value);
                }
            }
            return value;
        }

        private static async Task<int> ReadFullBlockAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
        {
            // Network streams often return fewer bytes than asked; fill the block so blocks stay full size.
            int total = 0;
            int read;
            while (total < buffer.Length && (read = await stream.ReadAsync(buffer, total, buffer.Length - total, cancellationToken)) > 0)
            {
                total += read;
            }
            return total;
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

        private string GetContentHash(byte[] contentHash)
        {
            if (contentHash != null)
            {
                return BitConverter.ToString(contentHash).Replace("-", "").ToLowerInvariant();
            }
            return null;
        }

        private struct BlobPath
        {
            public string ContainerName;

            public string Path;

            public string OriginalPathCase;

            public string OriginalFileNameCase;
        }

        #endregion
    }
}
