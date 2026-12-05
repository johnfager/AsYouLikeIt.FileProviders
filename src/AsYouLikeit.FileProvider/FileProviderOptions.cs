namespace AsYouLikeIt.FileProviders
{
    /// <summary>
    /// Chooses and configures the <see cref="Services.IFileService"/> registered by
    /// <see cref="DependencyInjection.FileProviderServiceCollectionExtensions.AddFileProviders(Microsoft.Extensions.DependencyInjection.IServiceCollection, Microsoft.Extensions.Configuration.IConfiguration)"/>.
    /// </summary>
    /// <example>
    /// <code>
    /// "FileProviders": {
    ///   "Provider": "AzureBlob",
    ///   "FileSystem": { "ContentRootPath": "C:\\files", "AllowedRootPaths": [ "\\\\nas\\shared" ] },
    ///   "AzureBlob": { "StorageAccountName": "myaccount", "AccessKey": "...", "UseLowerCase": true }
    /// }
    /// </code>
    /// </example>
    public class FileProviderOptions
    {
        /// <summary>The configuration section name the extension reads by default.</summary>
        public const string SectionName = "FileProviders";

        public const string FileSystemProvider = "FileSystem";

        public const string AzureBlobProvider = "AzureBlob";

        /// <summary>"FileSystem" (the default) or "AzureBlob".</summary>
        public string Provider { get; set; } = FileSystemProvider;

        /// <summary>Settings used when <see cref="Provider"/> is "FileSystem".</summary>
        public EnvironmentContext FileSystem { get; set; } = new EnvironmentContext();

        /// <summary>Settings used when <see cref="Provider"/> is "AzureBlob".</summary>
        public StorageAccountConfig AzureBlob { get; set; } = new StorageAccountConfig();
    }
}
