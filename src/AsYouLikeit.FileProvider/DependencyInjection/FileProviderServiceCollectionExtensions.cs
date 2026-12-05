using AsYouLikeIt.FileProviders.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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

            if (string.Equals(provider, FileProviderOptions.FileSystemProvider, StringComparison.OrdinalIgnoreCase)
                || string.Equals(provider, FileSystemService.IDENTIFIER, StringComparison.OrdinalIgnoreCase))
            {
                var context = options.FileSystem ?? throw new InvalidOperationException($"{FileProviderOptions.SectionName}:FileSystem is required when Provider is FileSystem.");
                if (string.IsNullOrWhiteSpace(context.ContentRootPath))
                {
                    throw new InvalidOperationException($"{FileProviderOptions.SectionName}:FileSystem:ContentRootPath is required when Provider is FileSystem.");
                }
                services.TryAddSingleton(context);
                services.TryAddSingleton<IFileService>(sp => new FileSystemService(
                    context,
                    (ILogger<FileSystemService>)sp.GetService(typeof(ILogger<FileSystemService>)) ?? NullLogger<FileSystemService>.Instance));
            }
            else if (string.Equals(provider, FileProviderOptions.AzureBlobProvider, StringComparison.OrdinalIgnoreCase)
                || string.Equals(provider, AzureBlobFileService.IDENTIFIER, StringComparison.OrdinalIgnoreCase))
            {
                var config = options.AzureBlob ?? throw new InvalidOperationException($"{FileProviderOptions.SectionName}:AzureBlob is required when Provider is AzureBlob.");
                services.TryAddSingleton(config);
                services.TryAddSingleton<IFileService>(sp => new AzureBlobFileService(
                    config,
                    (ILogger<AzureBlobFileService>)sp.GetService(typeof(ILogger<AzureBlobFileService>)) ?? NullLogger<AzureBlobFileService>.Instance));
            }
            else
            {
                throw new InvalidOperationException($"{FileProviderOptions.SectionName}:Provider '{options.Provider}' is not supported. Use '{FileProviderOptions.FileSystemProvider}' or '{FileProviderOptions.AzureBlobProvider}'.");
            }

            return services;
        }
    }
}
