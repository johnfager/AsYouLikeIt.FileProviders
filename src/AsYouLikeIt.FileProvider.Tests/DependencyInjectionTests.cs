using AsYouLikeIt.FileProviders;
using AsYouLikeIt.FileProviders.DependencyInjection;
using AsYouLikeIt.FileProviders.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AsYouLikeIt.FileProvider.Tests
{
    public class DependencyInjectionTests
    {
        private static IConfiguration Config(params (string Key, string? Value)[] values) =>
            new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

        [Fact]
        public void FileSystemProviderIsRegisteredFromConfiguration()
        {
            var root = Path.Combine(Path.GetTempPath(), "fp-di-" + Guid.NewGuid().ToString("N"));
            var configuration = Config(
                ("FileProviders:Provider", "FileSystem"),
                ("FileProviders:FileSystem:ContentRootPath", root),
                ("FileProviders:FileSystem:AllowedRootPaths:0", "/mnt/share"));

            using var provider = new ServiceCollection().AddFileProviders(configuration).BuildServiceProvider();

            var service = provider.GetRequiredService<IFileService>();
            Assert.IsType<FileSystemService>(service);
            Assert.Same(service, provider.GetRequiredService<IFileService>());
            var context = provider.GetRequiredService<EnvironmentContext>();
            Assert.Equal(root, context.ContentRootPath);
            Assert.Equal(new[] { "/mnt/share" }, context.AllowedRootPaths);
        }

        [Fact]
        public void AzureBlobProviderIsRegisteredFromConfiguration()
        {
            var configuration = Config(
                ("FileProviders:Provider", "AzureBlob"),
                ("FileProviders:AzureBlob:ConnectionString", "UseDevelopmentStorage=true"),
                ("FileProviders:AzureBlob:UseLowerCase", "true"));

            using var provider = new ServiceCollection().AddFileProviders(configuration).BuildServiceProvider();

            Assert.IsType<AzureBlobFileService>(provider.GetRequiredService<IFileService>());
            Assert.True(provider.GetRequiredService<StorageAccountConfig>().UseLowerCase);
        }

        [Fact]
        public void SectionCanBePassedDirectly()
        {
            var configuration = Config(("Storage:Provider", "AzureBlob"), ("Storage:AzureBlob:ConnectionString", "UseDevelopmentStorage=true"));
            using var provider = new ServiceCollection().AddFileProviders(configuration.GetSection("Storage")).BuildServiceProvider();
            Assert.IsType<AzureBlobFileService>(provider.GetRequiredService<IFileService>());
        }

        [Fact]
        public void ProviderCanBeConfiguredInCode()
        {
            using var provider = new ServiceCollection()
                .AddFileProviders(o => o.FileSystem.ContentRootPath = Path.GetTempPath())
                .BuildServiceProvider();
            Assert.IsType<FileSystemService>(provider.GetRequiredService<IFileService>());
        }

        [Fact]
        public void UnknownProviderIsRejected()
        {
            var ex = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddFileProviders(Config(("FileProviders:Provider", "S3"))));
            Assert.Contains("S3", ex.Message);
        }

        [Fact]
        public void FileSystemProviderNeedsARoot()
        {
            Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddFileProviders(Config(("FileProviders:Provider", "FileSystem"))));
        }

        [Fact]
        public void FactoryCreatesEachProvider()
        {
            var local = FileServiceFactory.Create(new FileProviderOptions { FileSystem = new EnvironmentContext { ContentRootPath = Path.GetTempPath() } });
            Assert.IsType<FileSystemService>(local);

            var azure = FileServiceFactory.Create(new FileProviderOptions
            {
                Provider = "AzureBlob",
                AzureBlob = new StorageAccountConfig { ConnectionString = "UseDevelopmentStorage=true" }
            });
            Assert.IsType<AzureBlobFileService>(azure);

            Assert.Throws<InvalidOperationException>(() => FileServiceFactory.Create(new FileProviderOptions { Provider = "Ftp" }));
        }
    }
}
