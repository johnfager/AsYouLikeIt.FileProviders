using AsYouLikeIt.FileProviders.Services;
using Azure.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using System;

namespace AsYouLikeIt.FileProviders.DependencyInjection
{
    public static class FileProviderServiceCollectionExtensions
    {
        /// <summary>
        /// Registers a singleton <see cref="IFileService"/> chosen by the "FileProviders" section of
        /// <paramref name="configuration"/> (or by <paramref name="configuration"/> itself when it is that section).
        /// Set "Provider" to "FileSystem" for local or shared folders, or "AzureBlob" for Azure Blob Storage,
        /// so each environment can pick its storage in configuration alone.
        /// </summary>
        public static IServiceCollection AddFileProviders(this IServiceCollection services, IConfiguration configuration)
        {
            if (services == null) throw new ArgumentNullException(nameof(services));
            if (configuration == null) throw new ArgumentNullException(nameof(configuration));

            var section = configuration.GetSection(FileProviderOptions.SectionName);
            var source = section.Exists() ? section : configuration;

            var options = new FileProviderOptions();
            source.Bind(options);
            return services.AddFileProviders(options);
        }

        /// <summary>
        /// Registers a singleton <see cref="IFileService"/> configured in code.
        /// </summary>
        public static IServiceCollection AddFileProviders(this IServiceCollection services, Action<FileProviderOptions> configure)
        {
            if (services == null) throw new ArgumentNullException(nameof(services));
            if (configure == null) throw new ArgumentNullException(nameof(configure));

            var options = new FileProviderOptions();
            configure(options);
            return services.AddFileProviders(options);
        }

        private static IServiceCollection AddFileProviders(this IServiceCollection services, FileProviderOptions options)
        {
            var provider = (options.Provider ?? FileProviderOptions.FileSystemProvider).Trim();

            // Register the settings object for the chosen provider, so apps can read it too.
            if (FileServiceFactory.IsFileSystem(provider) && options.FileSystem != null)
            {
                services.TryAddSingleton(options.FileSystem);
            }
            else if (FileServiceFactory.IsAzureBlob(provider) && options.AzureBlob != null)
            {
                services.TryAddSingleton(options.AzureBlob);
            }

            // Fail at startup, not on first use, when the settings are incomplete.
            ValidateEagerly(options);

            services.TryAddSingleton<IFileService>(sp => FileServiceFactory.Create(
                options,
                (ILoggerFactory)sp.GetService(typeof(ILoggerFactory)),
                (TokenCredential)sp.GetService(typeof(TokenCredential))));

            return services;
        }

        private static void ValidateEagerly(FileProviderOptions options)
        {
            var provider = (options.Provider ?? FileProviderOptions.FileSystemProvider).Trim();
            if (FileServiceFactory.IsFileSystem(provider))
            {
                if (options.FileSystem == null || string.IsNullOrWhiteSpace(options.FileSystem.ContentRootPath))
                {
                    throw new InvalidOperationException($"{FileProviderOptions.SectionName}:FileSystem:ContentRootPath is required when Provider is FileSystem.");
                }
            }
            else if (!FileServiceFactory.IsAzureBlob(provider))
            {
                throw new InvalidOperationException($"{FileProviderOptions.SectionName}:Provider '{options.Provider}' is not supported. Use '{FileProviderOptions.FileSystemProvider}' or '{FileProviderOptions.AzureBlobProvider}'.");
            }
        }
    }
}
