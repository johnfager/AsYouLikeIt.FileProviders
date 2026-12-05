using Azure.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System;

namespace AsYouLikeIt.FileProviders.Services
{
    /// <summary>
    /// Creates an <see cref="IFileService"/> from <see cref="FileProviderOptions"/>. Use it when an app needs
    /// several storage locations at once (for example one per tenant or a local and an Azure profile);
    /// for a single location, <c>services.AddFileProviders(configuration)</c> is simpler.
    /// </summary>
    public static class FileServiceFactory
    {
        /// <param name="options">Which provider to use and its settings.</param>
        /// <param name="loggerFactory">Optional; logging is off when null.</param>
        /// <param name="credential">Optional Entra ID credential for Azure when no key or connection string is set.</param>
        public static IFileService Create(FileProviderOptions options, ILoggerFactory loggerFactory = null, TokenCredential credential = null)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            loggerFactory ??= NullLoggerFactory.Instance;

            var provider = (options.Provider ?? FileProviderOptions.FileSystemProvider).Trim();

            if (IsFileSystem(provider))
            {
                var context = options.FileSystem;
                if (context == null || string.IsNullOrWhiteSpace(context.ContentRootPath))
                {
                    throw new InvalidOperationException($"{FileProviderOptions.SectionName}:FileSystem:ContentRootPath is required when Provider is FileSystem.");
                }
                return new FileSystemService(context, loggerFactory.CreateLogger<FileSystemService>());
            }

            if (IsAzureBlob(provider))
            {
                var config = options.AzureBlob ?? throw new InvalidOperationException($"{FileProviderOptions.SectionName}:AzureBlob is required when Provider is AzureBlob.");
                return new AzureBlobFileService(config, loggerFactory.CreateLogger<AzureBlobFileService>(), credential);
            }

            throw new InvalidOperationException($"{FileProviderOptions.SectionName}:Provider '{options.Provider}' is not supported. Use '{FileProviderOptions.FileSystemProvider}' or '{FileProviderOptions.AzureBlobProvider}'.");
        }

        internal static bool IsFileSystem(string provider) =>
            string.Equals(provider, FileProviderOptions.FileSystemProvider, StringComparison.OrdinalIgnoreCase)
            || string.Equals(provider, FileSystemService.IDENTIFIER, StringComparison.OrdinalIgnoreCase);

        internal static bool IsAzureBlob(string provider) =>
            string.Equals(provider, FileProviderOptions.AzureBlobProvider, StringComparison.OrdinalIgnoreCase)
            || string.Equals(provider, AzureBlobFileService.IDENTIFIER, StringComparison.OrdinalIgnoreCase);
    }
}
