using AsYouLikeIt.FileProviders;
using AsYouLikeIt.FileProviders.Services;
using AsYouLikeIt.Sdk.Common.Exceptions;
using AsYouLikeIt.Sdk.Common.Extensions;
using AsYouLikeIt.Sdk.Common.Utilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using System.Security.Cryptography;
using System.Text;

namespace AsYouLikeIt.FileProvider.Tests
{

    /// <summary>
    /// Runs against Azure Storage. Configure it with, in order of preference:
    /// the FILEPROVIDERS_TEST_AZURE_CONNECTION_STRING environment variable, or the StorageAccountConfig
    /// section of appsettings.development.json. With neither, it uses the Azurite emulator
    /// ("UseDevelopmentStorage=true"), which must be running: `npx azurite-blob`.
    /// </summary>
    public class AzureBlobFileServiceTests : FileServiceTest
    {
        public const string ConnectionStringVariable = "FILEPROVIDERS_TEST_AZURE_CONNECTION_STRING";

        public AzureBlobFileServiceTests()
        {
            _fileService = new AzureBlobFileService(CreateConfig(), new Mock<ILogger<AzureBlobFileService>>().Object);
        }

        internal static StorageAccountConfig CreateConfig()
        {
            var configuration = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.development.json", optional: true)
                .Build();

            var storageAccountConfig = new StorageAccountConfig();
            configuration.GetSection(nameof(StorageAccountConfig)).Bind(storageAccountConfig);

            var fromEnvironment = Environment.GetEnvironmentVariable(ConnectionStringVariable);
            if (!string.IsNullOrWhiteSpace(fromEnvironment))
            {
                storageAccountConfig.ConnectionString = fromEnvironment;
                storageAccountConfig.UseLowerCase = true;
            }
            else if (string.IsNullOrWhiteSpace(storageAccountConfig.ConnectionString) && string.IsNullOrWhiteSpace(storageAccountConfig.StorageAccountName))
            {
                storageAccountConfig.ConnectionString = "UseDevelopmentStorage=true";
                storageAccountConfig.UseLowerCase = true;
            }
            return storageAccountConfig;
        }

        [Fact]
        public async Task ValidateProjectXmlCase()
        {
            // Mixed-case paths are lowered on the way in, so the same mixed-case path finds the file again.
            var filePath = "testprojectdefinitions/projectdefs/test1/ProjectSpecification.xml";
            await _fileService.WriteAllTextAsync(filePath, "<project />");
            Assert.True(await _fileService.ExistsAsync(filePath));
            var xmlData = await _fileService.ReadAllTextAsync(filePath);
            Assert.True(!string.IsNullOrWhiteSpace(xmlData));
            await _fileService.DeleteDirectoryAndContentsAsync("testprojectdefinitions/projectdefs/test1");
        }

        [Fact]
        public async Task DirectoryExistsFindsVirtualFolders()
        {
            var service = (AzureBlobFileService)_fileService;
            var directoryPath = $"{TEST_CONTAINER_NAME}/DirectoryExists/inner";
            await _fileService.WriteAllTextAsync($"{directoryPath}/file.txt", "x");

            Assert.True(await service.DirectoryExistsAsync(directoryPath));
            Assert.True(await service.DirectoryExistsAsync($"{TEST_CONTAINER_NAME}/DirectoryExists"));
            Assert.False(await service.DirectoryExistsAsync($"{TEST_CONTAINER_NAME}/DirectoryExists/missing"));

            await _fileService.DeleteDirectoryAndContentsAsync($"{TEST_CONTAINER_NAME}/DirectoryExists");
        }

        [Fact]
        public async Task UploadsSetContentTypeFromExtension()
        {
            var basePath = $"{TEST_CONTAINER_NAME}/ContentType";
            await _fileService.WriteAllTextAsync($"{basePath}/a.json", "{}");
            using (var stream = new MemoryStream(new byte[] { 1, 2, 3 }))
            {
                await _fileService.WriteStreamAsync($"{basePath}/b.png", stream);
            }
            await _fileService.WriteAllBytesAsync($"{basePath}/c.unknownext", new byte[] { 1 });

            Assert.Equal("application/json", (await _fileService.GetFileMetadataAsync($"{basePath}/a.json")).Metadata["ContentType"]);
            Assert.Equal("image/png", (await _fileService.GetFileMetadataAsync($"{basePath}/b.png")).Metadata["ContentType"]);
            Assert.Equal("application/octet-stream", (await _fileService.GetFileMetadataAsync($"{basePath}/c.unknownext")).Metadata["ContentType"]);

            // ContentHash survives alongside ContentType (it was wiped by a separate header call before).
            Assert.False(string.IsNullOrEmpty((await _fileService.GetFileMetadataAsync($"{basePath}/a.json")).Metadata["ContentHash"]));

            await _fileService.DeleteDirectoryAndContentsAsync(basePath);
        }

        [Theory]
        [InlineData("ab/file.txt")] // too short
        [InlineData("my_container/file.txt")] // underscore
        [InlineData("-container/file.txt")] // leading hyphen
        public async Task InvalidContainerNamesAreRejected(string path)
        {
            await Assert.ThrowsAsync<FriendlyArgumentException>(() => _fileService.WriteAllTextAsync(path, "x"));
        }

        [Fact]
        public void ConstructorRejectsMissingCredentials()
        {
            Assert.Throws<ArgumentNullException>(() => new AzureBlobFileService(null!, null!));
            Assert.Throws<ArgumentException>(() => new AzureBlobFileService(new StorageAccountConfig(), null!));
            Assert.Throws<ArgumentException>(() => new AzureBlobFileService(new StorageAccountConfig { AccessKey = "key" }, null!));
        }

        [Fact]
        public void AccountNameWithoutKeyUsesEntraId()
        {
            // No key and no connection string: the service is built for managed identity / developer sign-in.
            // Construction makes no network call, so this only checks that it is accepted.
            var service = new AzureBlobFileService(new StorageAccountConfig { StorageAccountName = "acct", ManagedIdentityClientId = "00000000-0000-0000-0000-000000000000" }, null!);
            Assert.Equal(AzureBlobFileService.IDENTIFIER, service.ImplementationIdentifier);
        }
    }

    public class FileSystemServiceTests : FileServiceTest
    {
        private readonly string _rootPath;

        public FileSystemServiceTests()
        {
            _rootPath = Path.Combine(AppContext.BaseDirectory, "test-file-store");
            var environmentContext = new EnvironmentContext() { ContentRootPath = _rootPath };
            var loggerMoq = new Mock<ILogger<FileSystemService>>();
            _fileService = new FileSystemService(environmentContext, loggerMoq.Object);
        }

        [Fact]
        public async Task FilesAreWrittenAsRealFolders()
        {
            // Regression: on Linux and macOS, paths were joined with '\', producing one flat file name.
            var filePath = $"{TEST_CONTAINER_NAME}/RealFolders/a/b.txt";
            await _fileService.WriteAllTextAsync(filePath, "x");
            Assert.True(File.Exists(Path.Combine(_rootPath, TEST_CONTAINER_NAME, "RealFolders", "a", "b.txt")));
            await _fileService.DeleteDirectoryAndContentsAsync($"{TEST_CONTAINER_NAME}/RealFolders");
        }

        [Fact]
        public async Task LongFileNamesCanBeWritten()
        {
            // Regression: the atomic-write temp name added the target name, so a name near the 255-character limit failed.
            var name = new string('n', 240) + ".txt";
            var filePath = $"{TEST_CONTAINER_NAME}/LongNames/{name}";
            await _fileService.WriteAllTextAsync(filePath, "first");
            await _fileService.WriteAllTextAsync(filePath, "second");
            Assert.Equal("second", await _fileService.ReadAllTextAsync(filePath));
            Assert.Single(Directory.GetFiles(Path.Combine(_rootPath, TEST_CONTAINER_NAME, "LongNames")));
            await _fileService.DeleteDirectoryAndContentsAsync($"{TEST_CONTAINER_NAME}/LongNames");
        }

        private FileSystemService CreateWithAllowedRoot(string allowedRoot) =>
            new FileSystemService(new EnvironmentContext { ContentRootPath = _rootPath, AllowedRootPaths = new List<string> { allowedRoot } }, null!);

        [Fact]
        public async Task FullPathsUnderAnAllowedRootAreUsedAsIs()
        {
            var share = Path.Combine(Path.GetTempPath(), "fp-share-" + Guid.NewGuid().ToString("N"));
            try
            {
                var service = CreateWithAllowedRoot(share);
                var fullPath = Path.Combine(share, "reports", "a.csv");

                await service.WriteAllTextAsync(fullPath, "x");
                Assert.True(File.Exists(fullPath));
                Assert.Equal("x", await service.ReadAllTextAsync(fullPath));

                var metadata = await service.GetFileMetadataAsync(fullPath);
                Assert.Equal(fullPath, metadata.AbsoluteFilePath);

                // Relative paths still go to the content root.
                await service.WriteAllTextAsync($"{TEST_CONTAINER_NAME}/AllowedRoot/b.txt", "y");
                Assert.True(File.Exists(Path.Combine(_rootPath, TEST_CONTAINER_NAME, "AllowedRoot", "b.txt")));
                await service.DeleteDirectoryAndContentsAsync($"{TEST_CONTAINER_NAME}/AllowedRoot");

                // The allowed root itself cannot be deleted, but folders below it can.
                await Assert.ThrowsAsync<FriendlyArgumentException>(() => service.DeleteDirectoryAndContentsAsync(share));
                await service.DeleteDirectoryAndContentsAsync(Path.Combine(share, "reports"));
                Assert.False(File.Exists(fullPath));
            }
            finally
            {
                if (Directory.Exists(share)) Directory.Delete(share, recursive: true);
            }
        }

        [Fact]
        public async Task SiblingOfAnAllowedRootIsNotAllowed()
        {
            // An allowed root of ".../share" must not accept ".../share2" (the boundary check).
            var share = Path.Combine(Path.GetTempPath(), "fp-share-" + Guid.NewGuid().ToString("N"));
            var sibling = Path.Combine(share + "2", "x.txt");
            var service = CreateWithAllowedRoot(share);

            if (OperatingSystem.IsWindows())
            {
                // A rooted path outside every root is refused.
                await Assert.ThrowsAsync<FriendlyArgumentException>(() => service.WriteAllTextAsync(sibling, "x"));
            }
            else
            {
                // On Linux and macOS a leading '/' is also how callers write root-relative paths,
                // so a full path outside every root is mapped under the content root, never onto the sibling.
                await service.WriteAllTextAsync(sibling, "x");
                Assert.False(File.Exists(sibling));
                Assert.True(File.Exists(Path.Combine(_rootPath, sibling.TrimStart('/'))));
                Directory.Delete(Path.Combine(_rootPath, sibling.TrimStart('/').Split('/')[0]), recursive: true);
            }
        }

        [Theory]
        [InlineData("")]
        [InlineData("/")]
        [InlineData("\\")]
        public async Task DeletingTheRootIsRefused(string path)
        {
            await _fileService.WriteAllTextAsync($"{TEST_CONTAINER_NAME}/RootGuard/keep.txt", "x");
            await Assert.ThrowsAsync<FriendlyArgumentException>(() => _fileService.DeleteDirectoryAndContentsAsync(path));
            Assert.True(await _fileService.ExistsAsync($"{TEST_CONTAINER_NAME}/RootGuard/keep.txt"));
            await _fileService.DeleteDirectoryAndContentsAsync($"{TEST_CONTAINER_NAME}/RootGuard");
        }

        [Fact]
        public async Task NotFoundMessageDoesNotRevealServerPath()
        {
            var ex = await Assert.ThrowsAsync<DataNotFoundException>(() => _fileService.ReadAllBytesAsync($"{TEST_CONTAINER_NAME}/missing/file.bin"));
            Assert.DoesNotContain(_rootPath, ex.Message);
        }

        [Fact]
        public void ConstructorRejectsMissingRoot()
        {
            Assert.Throws<ArgumentNullException>(() => new FileSystemService(null!, null!));
            Assert.Throws<ArgumentException>(() => new FileSystemService(new EnvironmentContext(), null!));
        }
    }


    public abstract class FileServiceTest
    {
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.
        protected IFileService _fileService;
#pragma warning restore CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.

        protected const string TEST_CONTAINER_NAME = "testcontainer";

        [Fact]
        public void ValidateService()
        {
            Assert.NotNull(_fileService);
        }

        [Fact]
        public async Task ValidateFileServiceWriteTextAsync()
        {
            var str1 = "My file contents 1";
            var str2 = "Second file contents.\nEnd of line.";

            var filePath = $"{TEST_CONTAINER_NAME}/ValidateFileServiceWriteTextAsync/validation/test.txt";

            await _fileService.WriteAllTextAsync(filePath, str1);
            Assert.True(await _fileService.ExistsAsync(filePath));

            var contents1 = await _fileService.ReadAllTextAsync(filePath);
            Assert.Equal(str1, contents1);

            await _fileService.WriteAllTextAsync(filePath, str2);
            Assert.True(await _fileService.ExistsAsync(filePath));

            var contents2 = await _fileService.ReadAllTextAsync(filePath);
            Assert.Equal(str2, contents2);

            await _fileService.DeleteAsync(filePath);

            Assert.False(await _fileService.ExistsAsync(filePath));

        }


        [Fact]
        public async Task ValidateMultipleFileServiceWriteTextAsync()
        {
            var str1 = "My file contents 1";
            var str2 = "Second file contents.\nEnd of line.";

            var filePath = $"{TEST_CONTAINER_NAME}/ValidateMultipleFileServiceWriteTextAsync/validation/test.txt";
            var filePath2 = $"{TEST_CONTAINER_NAME}/ValidateMultipleFileServiceWriteTextAsync/validation/test2.txt";

            await _fileService.WriteAllTextAsync(filePath, str1);
            Assert.True(await _fileService.ExistsAsync(filePath));

            var contents1 = await _fileService.ReadAllTextAsync(filePath);
            Assert.Equal(str1, contents1);

            await _fileService.WriteAllTextAsync(filePath2, str2);
            Assert.True(await _fileService.ExistsAsync(filePath2));

            var contents2 = await _fileService.ReadAllTextAsync(filePath2);
            Assert.Equal(str2, contents2);

            await _fileService.DeleteAsync(filePath);
            Assert.False(await _fileService.ExistsAsync(filePath));

            Assert.True(await _fileService.ExistsAsync(filePath2));

            await _fileService.DeleteAsync(filePath2);
            Assert.False(await _fileService.ExistsAsync(filePath2));
        }


        [Fact]
        public async Task ValidationFileServiceDirectoryAsync()
        {
            var str1 = "My file contents 1";
            var str2 = "Second file contents.\nEnd of line.";

            var directoryPath = $"{TEST_CONTAINER_NAME}/ValidationFileServiceDirectoryAsync/validation";

            var filePath = Format.PathMergeForwardSlashes(directoryPath, "test.txt");
            var filePath2 = Format.PathMergeForwardSlashes(directoryPath, "test2.txt");

            await _fileService.WriteAllTextAsync(filePath, str1);
            Assert.True(await _fileService.ExistsAsync(filePath));

            await _fileService.WriteAllTextAsync(filePath2, str2);
            Assert.True(await _fileService.ExistsAsync(filePath2));

            await _fileService.DeleteDirectoryAndContentsAsync(directoryPath);

            Assert.False(await _fileService.ExistsAsync(filePath));
            Assert.False(await _fileService.ExistsAsync(filePath2));
        }

        [Fact]
        public async Task ValidationFileServiceBytesAsync()
        {
            var bytes1 = GenerateRandomBytes();
            var bytes2 = GenerateRandomBytes();

            var directoryPath = $"{TEST_CONTAINER_NAME}/ValidationFileServiceBytesAsync/validation-bin";

            var filePath1 = Format.PathMergeForwardSlashes(directoryPath, "bytes.bin");
            var filePath2 = Format.PathMergeForwardSlashes(directoryPath, "bytes2.bin");

            await _fileService.WriteAllBytesAsync(filePath1, bytes1);
            Assert.True(await _fileService.ExistsAsync(filePath1));

            var contents1 = await _fileService.ReadAllBytesAsync(filePath1);
            Assert.True(bytes1.SequenceEqual(contents1));

            await _fileService.WriteAllBytesAsync(filePath2, bytes2);
            Assert.True(await _fileService.ExistsAsync(filePath2));

            var contents2 = await _fileService.ReadAllBytesAsync(filePath2);
            Assert.True(bytes2.SequenceEqual(contents2));

            await _fileService.DeleteDirectoryAndContentsAsync(directoryPath);

            Assert.False(await _fileService.ExistsAsync(filePath1));
            Assert.False(await _fileService.ExistsAsync(filePath2));
        }

        [Fact]
        public async Task TestDirectoriesAsync()
        {
            var bytes1 = GenerateRandomBytes();
            var bytes2 = GenerateRandomBytes();
            var bytes3 = GenerateRandomBytes();

            // test the top level

            var directoryPath = TEST_CONTAINER_NAME;

            // ensure empty container
            await _fileService.DeleteDirectoryAndContentsAsync(directoryPath);

            var filePath1 = Format.PathMergeForwardSlashes(directoryPath, "A/bytes.bin");
            var filePath2 = Format.PathMergeForwardSlashes(directoryPath, "B/bytes2.bin");
            var filePath3 = Format.PathMergeForwardSlashes(directoryPath, "C/bytes3.bin");

            await _fileService.WriteAllBytesAsync(filePath1, bytes1);
            await _fileService.WriteAllBytesAsync(filePath2, bytes2);
            await _fileService.WriteAllBytesAsync(filePath3, bytes3);

            var dirs = await _fileService.ListSubDirectoriesAsync(directoryPath);

            Assert.True(dirs.Count == 3);
            Assert.True(dirs[0].EqualsCaseInsensitive("A"));
            Assert.True(dirs[1].EqualsCaseInsensitive("B"));
            Assert.True(dirs[2].EqualsCaseInsensitive("C"));


            // go for another level down

            directoryPath = $"{TEST_CONTAINER_NAME}/TestDirectoriesAsync";

            filePath1 = Format.PathMergeForwardSlashes(directoryPath, "A/bytes.bin");
            filePath2 = Format.PathMergeForwardSlashes(directoryPath, "B/bytes2.bin");
            filePath3 = Format.PathMergeForwardSlashes(directoryPath, "C/bytes3.bin");

            await _fileService.WriteAllBytesAsync(filePath1, bytes1);
            await _fileService.WriteAllBytesAsync(filePath2, bytes2);
            await _fileService.WriteAllBytesAsync(filePath3, bytes3);

            dirs = await _fileService.ListSubDirectoriesAsync(directoryPath);

            Assert.True(dirs.Count == 3);
            Assert.True(dirs[0].EqualsCaseInsensitive("A"));
            Assert.True(dirs[1].EqualsCaseInsensitive("B"));
            Assert.True(dirs[2].EqualsCaseInsensitive("C"));

            // go for another level down

            directoryPath = $"{directoryPath}/TestDirectoriesAsync/validation-dirs";

            filePath1 = Format.PathMergeForwardSlashes(directoryPath, "A/bytes.bin");
            filePath2 = Format.PathMergeForwardSlashes(directoryPath, "B/bytes2.bin");
            filePath3 = Format.PathMergeForwardSlashes(directoryPath, "C/bytes3.bin");

            await _fileService.WriteAllBytesAsync(filePath1, bytes1);
            await _fileService.WriteAllBytesAsync(filePath2, bytes2);
            await _fileService.WriteAllBytesAsync(filePath3, bytes3);

            dirs = await _fileService.ListSubDirectoriesAsync(directoryPath);

            Assert.True(dirs.Count == 3);
            Assert.True(dirs[0].EqualsCaseInsensitive("A"));
            Assert.True(dirs[1].EqualsCaseInsensitive("B"));
            Assert.True(dirs[2].EqualsCaseInsensitive("C"));

            await _fileService.DeleteDirectoryAndContentsAsync(directoryPath);
        }

        [Fact]
        public async Task TestFilesAsync()
        {
            var bytes1 = GenerateRandomBytes();
            var bytes2 = GenerateRandomBytes();
            var bytes3 = GenerateRandomBytes();

            var directoryPath = $"{TEST_CONTAINER_NAME}/TestFilesAsync";

            var filePath1 = Format.PathMergeForwardSlashes(directoryPath, "bytes.bin");
            var filePath2 = Format.PathMergeForwardSlashes(directoryPath, "bytes2.bin");
            var filePath3 = Format.PathMergeForwardSlashes(directoryPath, "bytes3.bin");

            await _fileService.WriteAllBytesAsync(filePath1, bytes1);
            await _fileService.WriteAllBytesAsync(filePath2, bytes2);
            await _fileService.WriteAllBytesAsync(filePath3, bytes3);

            // create a sub directory and file
            var filePathSub = Format.PathMergeForwardSlashes(directoryPath, "A/bytes.bin");
            await _fileService.WriteAllBytesAsync(filePathSub, bytes1);

            var files = await _fileService.ListFilesAsync(directoryPath);

            Assert.Equal(3, files.Count);
            Assert.True(files[0].EqualsCaseInsensitive("bytes.bin"));
            Assert.True(files[1].EqualsCaseInsensitive("bytes2.bin"));
            Assert.True(files[2].EqualsCaseInsensitive("bytes3.bin"));

            await _fileService.DeleteDirectoryAndContentsAsync(directoryPath);
        }


        [Fact]
        public async Task TestFiles2Async()
        {
            var bytes1 = GenerateRandomBytes();
            var bytes2 = GenerateRandomBytes();
            var bytes3 = GenerateRandomBytes();

            var directoryPath = $"{TEST_CONTAINER_NAME}/TestFiles2Async/xml/monthly/";

            var filePath1 = Format.PathMergeForwardSlashes(directoryPath, "bytes.bin");
            var filePath2 = Format.PathMergeForwardSlashes(directoryPath, "bytes2.bin");
            var filePath3 = Format.PathMergeForwardSlashes(directoryPath, "bytes3.bin");

            await _fileService.WriteAllBytesAsync(filePath1, bytes1);
            await _fileService.WriteAllBytesAsync(filePath2, bytes2);
            await _fileService.WriteAllBytesAsync(filePath3, bytes3);

            // create a sub directory and file
            var filePathSub = Format.PathMergeForwardSlashes(directoryPath, "A/bytes.bin");
            await _fileService.WriteAllBytesAsync(filePathSub, bytes1);

            var files = await _fileService.ListFilesAsync(directoryPath);

            Assert.Equal(3, files.Count);
            Assert.True(files[0].EqualsCaseInsensitive("bytes.bin"));
            Assert.True(files[1].EqualsCaseInsensitive("bytes2.bin"));
            Assert.True(files[2].EqualsCaseInsensitive("bytes3.bin"));

            await _fileService.DeleteDirectoryAndContentsAsync(directoryPath);
        }

        [Fact]
        public async Task TestLargeStreamWrite()
        {
            // Create a large byte array
            var largeBytes = GenerateRandomBytes(1024 * 1024 * 50); // 50 MB
            // create a stream
            using (var stream = new MemoryStream(largeBytes))
            {
                var filePath = $"{TEST_CONTAINER_NAME}/TestLargeStreamWrite/largefile.bin";
                await _fileService.WriteStreamAsync(filePath, stream);
                Assert.True(await _fileService.ExistsAsync(filePath));
                var contents = await _fileService.ReadAllBytesAsync(filePath);
                Assert.True(largeBytes.SequenceEqual(contents));
                await _fileService.DeleteAsync(filePath);
            }
        }


        [Fact]
        public async Task TestRootDirectoryFiles()
        {
            var bytes1 = GenerateRandomBytes();
            var bytes2 = GenerateRandomBytes();
            var bytes3 = GenerateRandomBytes();

            var directoryPath = $"{TEST_CONTAINER_NAME}";
            await _fileService.DeleteDirectoryAndContentsAsync(directoryPath);

            var filePath1 = Format.PathMergeForwardSlashes(directoryPath, "bytes.bin");
            var filePath2 = Format.PathMergeForwardSlashes(directoryPath, "bytes2.bin");
            var filePath3 = Format.PathMergeForwardSlashes(directoryPath, "bytes3.bin");

            await _fileService.WriteAllBytesAsync(filePath1, bytes1);
            await _fileService.WriteAllBytesAsync(filePath2, bytes2);
            await _fileService.WriteAllBytesAsync(filePath3, bytes3);

            // create a sub directory and file
            var filePathSub = Format.PathMergeForwardSlashes(directoryPath, "A/bytes.bin");
            await _fileService.WriteAllBytesAsync(filePathSub, bytes1);

            var dirs = await _fileService.ListSubDirectoriesAsync(directoryPath);
            Assert.Single(dirs);

            var files = await _fileService.ListFilesAsync(directoryPath);

            Assert.Equal(3, files.Count);
            Assert.True(files[0].EqualsCaseInsensitive("bytes.bin"));
            Assert.True(files[1].EqualsCaseInsensitive("bytes2.bin"));
            Assert.True(files[2].EqualsCaseInsensitive("bytes3.bin"));

            await _fileService.DeleteDirectoryAndContentsAsync(directoryPath);
        }

        [Fact]
        public async Task TestComplexFileName()
        {
            var bytes1 = GenerateRandomBytes();
            var bytes2 = GenerateRandomBytes();
            var bytes3 = GenerateRandomBytes();

            var directoryPath = $"{TEST_CONTAINER_NAME}/TestComplexFileName/sde";

            var filePath1 = Format.PathMergeForwardSlashes(directoryPath, "bytes1@2025.03.16.bin");
            var filePath2 = Format.PathMergeForwardSlashes(directoryPath, "bytes2-@2025.03.16.bin");
            var filePath3 = Format.PathMergeForwardSlashes(directoryPath, "Hist_FromDate_2024-07-01_ToDate_2024-12-31_run@03.16.2025.Payments.csv");

            await _fileService.WriteAllBytesAsync(filePath1, bytes1);
            await _fileService.WriteAllBytesAsync(filePath2, bytes2);
            await _fileService.WriteAllBytesAsync(filePath3, bytes3);

            var files = await _fileService.ListFilesAsync(directoryPath);

            Assert.Equal(3, files.Count);
            Assert.True(files[0].EqualsCaseInsensitive("bytes1@2025.03.16.bin"));
            Assert.True(files[1].EqualsCaseInsensitive("bytes2-@2025.03.16.bin"));
            Assert.True(files[2].EqualsCaseInsensitive("Hist_FromDate_2024-07-01_ToDate_2024-12-31_run@03.16.2025.Payments.csv"));

            await _fileService.DeleteDirectoryAndContentsAsync(directoryPath);
        }

        [Fact]
        public async Task TestFileMetadataAsync()
        {

            var directoryPath = $"{TEST_CONTAINER_NAME}/filemetadata/aaaa/bbb/";
            var startTimeOffset = DateTimeOffset.UtcNow;

            var size1 = 256;
            var size2 = 500; // 500 bytes
            var size3 = 1086; // 1086 bytes, to test larger file sizes

            var bytes1 = GenerateRandomBytes(size1);
            var bytes2 = GenerateRandomBytes(size2);
            var bytes3 = GenerateRandomBytes(size3);

            var filePath1 = Format.PathMergeForwardSlashes(directoryPath, "bytes.bin");
            var filePath2 = Format.PathMergeForwardSlashes(directoryPath, "bytes2.bin");
            var filePath3 = Format.PathMergeForwardSlashes(directoryPath, "bytes3.bin");

            await _fileService.WriteAllBytesAsync(filePath1, bytes1);
            await _fileService.WriteAllBytesAsync(filePath2, bytes2);
            await _fileService.WriteAllBytesAsync(filePath3, bytes3);

            var files = await _fileService.ListFilesWithMetadataAsync(directoryPath);
            Assert.Equal(3, files.Count);
            Assert.True(files[0].FileName.EqualsCaseInsensitive("bytes.bin"));
            Assert.True(files[1].FileName.EqualsCaseInsensitive("bytes2.bin"));
            Assert.True(files[2].FileName.EqualsCaseInsensitive("bytes3.bin"));

            // check the metadata for each file

            // check absolute directory path
            Assert.True(files[0].AbsoluteDirectoryPath.EqualsCaseInsensitive(directoryPath.StripAllLeadingAndTrailingSlashes()),
                $"AbsoluteDirectoryPath should be '{directoryPath}' for file '{files[0].FileName}'");
            Assert.True(files[1].AbsoluteDirectoryPath.EqualsCaseInsensitive(directoryPath.StripAllLeadingAndTrailingSlashes()),
                $"AbsoluteDirectoryPath should be '{directoryPath}' for file '{files[1].FileName}'");
            Assert.True(files[2].AbsoluteDirectoryPath.EqualsCaseInsensitive(directoryPath.StripAllLeadingAndTrailingSlashes()),
                $"AbsoluteDirectoryPath should be '{directoryPath}' for file '{files[2].FileName}'");

            // check absolute paths
            Assert.True(files[0].AbsoluteFilePath == Format.PathMergeForwardSlashes(directoryPath, "bytes.bin"),
                $"FullPath should equal '{Format.PathMergeForwardSlashes(directoryPath, "bytes.bin")}'");
            Assert.True(files[1].AbsoluteFilePath == Format.PathMergeForwardSlashes(directoryPath, "bytes2.bin"),
                $"FullPath should equal '{Format.PathMergeForwardSlashes(directoryPath, "bytes2.bin")}'");
            Assert.True(files[2].AbsoluteFilePath == Format.PathMergeForwardSlashes(directoryPath, "bytes3.bin"),
                $"FullPath should equal '{Format.PathMergeForwardSlashes(directoryPath, "bytes3.bin")}'");

            // check file sizes
            Assert.True(files[0].Size == size1, $"Size of bytes.bin should be {size1}");
            Assert.True(files[1].Size == size2, $"Size of bytes2.bin should be {size2}");
            Assert.True(files[2].Size == size3, $"Size of bytes3.bin should be {size3}");

            // check last modified date
            foreach (var f in files)
            {
                Assert.True((startTimeOffset - f.LastModified).TotalMinutes < 1,
                    $"File modified: {f.LastModified} !>= {startTimeOffset}");
            }

            // check the extensions
            foreach (var f in files)
            {
                // Ensure the file extension is correct
                var expectedExtension = ".bin"; // default expected extension for the test files
                Assert.True(f.Extension.EqualsCaseInsensitive(expectedExtension),
                    $"FileExtension should be '{expectedExtension}' for file '{f.FileName}'");
            }

            foreach (var f in files)
            {
                var individualFile = await _fileService.GetFileMetadataAsync(f.AbsoluteFilePath);
                Assert.True(f.FileName == individualFile.FileName,
                    $"The file name '{f.FileName}' from ListFilesWithMetadataAsync should match the file name '{individualFile.FileName}' from GetFileMetadataAsync");
            }

            await _fileService.DeleteDirectoryAndContentsAsync(directoryPath);
        }

        // ---- Protections shared by every provider ----

        [Theory]
        [InlineData("../outside.txt")]
        [InlineData("testcontainer/../../outside.txt")]
        [InlineData("testcontainer/a/../b.txt")]
        [InlineData("testcontainer\\..\\..\\outside.txt")]
        [InlineData("testcontainer/./a.txt")]
        public async Task DotSegmentsAreRejected(string path)
        {
            await Assert.ThrowsAsync<FriendlyArgumentException>(() => _fileService.WriteAllTextAsync(path, "x"));
            await Assert.ThrowsAsync<FriendlyArgumentException>(() => _fileService.ReadAllTextAsync(path));
            await Assert.ThrowsAsync<FriendlyArgumentException>(() => _fileService.ExistsAsync(path));
            await Assert.ThrowsAsync<FriendlyArgumentException>(() => _fileService.DeleteAsync(path));
            await Assert.ThrowsAsync<FriendlyArgumentException>(() => _fileService.DeleteDirectoryAndContentsAsync(path));
        }

        [Fact]
        public async Task NullArgumentsAreRejected()
        {
            await Assert.ThrowsAsync<ArgumentNullException>(() => _fileService.ExistsAsync(null!));
            await Assert.ThrowsAsync<ArgumentNullException>(() => _fileService.ReadAllBytesAsync(null!));
            await Assert.ThrowsAsync<ArgumentNullException>(() => _fileService.WriteAllBytesAsync($"{TEST_CONTAINER_NAME}/n/x.bin", null!));
            await Assert.ThrowsAsync<ArgumentNullException>(() => _fileService.WriteAllTextAsync($"{TEST_CONTAINER_NAME}/n/x.txt", null!));
            await Assert.ThrowsAsync<ArgumentNullException>(() => _fileService.WriteStreamAsync($"{TEST_CONTAINER_NAME}/n/x.bin", null!));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public async Task InvalidBufferSizeIsRejected(int bufferSize)
        {
            using var stream = new MemoryStream(new byte[] { 1, 2, 3 });
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _fileService.WriteStreamAsync($"{TEST_CONTAINER_NAME}/buffer/x.bin", stream, bufferSize));
        }

        [Fact]
        public async Task DeleteDirectoryLeavesSiblingsWithSamePrefix()
        {
            var basePath = $"{TEST_CONTAINER_NAME}/PrefixSiblings";
            await _fileService.WriteAllTextAsync($"{basePath}/2024/a.txt", "a");
            await _fileService.WriteAllTextAsync($"{basePath}/2024-archive/b.txt", "b");
            await _fileService.WriteAllTextAsync($"{basePath}/2024.txt", "c");

            await _fileService.DeleteDirectoryAndContentsAsync($"{basePath}/2024");

            Assert.False(await _fileService.ExistsAsync($"{basePath}/2024/a.txt"));
            Assert.True(await _fileService.ExistsAsync($"{basePath}/2024-archive/b.txt"));
            Assert.True(await _fileService.ExistsAsync($"{basePath}/2024.txt"));

            await _fileService.DeleteDirectoryAndContentsAsync(basePath);
        }

        [Fact]
        public async Task GetFileMetadataMatchesListedMetadata()
        {
            var directoryPath = $"{TEST_CONTAINER_NAME}/MetadataMatch/inner";
            await _fileService.WriteAllBytesAsync($"{directoryPath}/data.json", GenerateRandomBytes(64));

            var listed = Assert.Single(await _fileService.ListFilesWithMetadataAsync(directoryPath));
            var single = await _fileService.GetFileMetadataAsync($"{directoryPath}/data.json");

            Assert.Equal(directoryPath, single.AbsoluteDirectoryPath, ignoreCase: true);
            Assert.Equal($"{directoryPath}/data.json", single.AbsoluteFilePath, ignoreCase: true);
            Assert.Equal(listed.AbsoluteDirectoryPath, single.AbsoluteDirectoryPath);
            Assert.Equal(listed.AbsoluteFilePath, single.AbsoluteFilePath);
            Assert.Equal("data.json", single.FileName);
            Assert.Equal(".json", single.Extension);
            Assert.Equal(64, single.Size);

            await _fileService.DeleteDirectoryAndContentsAsync($"{TEST_CONTAINER_NAME}/MetadataMatch");
        }

        [Fact]
        public async Task MissingFilesThrowDataNotFound()
        {
            var path = $"{TEST_CONTAINER_NAME}/Missing/nothing-here.bin";
            await Assert.ThrowsAsync<DataNotFoundException>(() => _fileService.GetFileMetadataAsync(path));
            await Assert.ThrowsAsync<DataNotFoundException>(() => _fileService.ReadAllBytesAsync(path));
            await Assert.ThrowsAsync<DataNotFoundException>(() => _fileService.GetStreamAsync(path));
            await Assert.ThrowsAsync<DataNotFoundException>(() => _fileService.DeleteAsync(path));
        }

        [Fact]
        public async Task NonAsciiFileNamesRoundTrip()
        {
            var path = $"{TEST_CONTAINER_NAME}/Unicode/résumé.txt";
            await _fileService.WriteAllTextAsync(path, "hello");
            Assert.Equal("hello", await _fileService.ReadAllTextAsync(path));

            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes("streamed")))
            {
                await _fileService.WriteStreamAsync(path, stream, 4);
            }
            Assert.Equal("streamed", await _fileService.ReadAllTextAsync(path));

            await _fileService.DeleteDirectoryAndContentsAsync($"{TEST_CONTAINER_NAME}/Unicode");
        }

        [Fact]
        public async Task SmallBufferStreamWriteRoundTrips()
        {
            var bytes = GenerateRandomBytes(1000);
            var path = $"{TEST_CONTAINER_NAME}/SmallBuffer/data.bin";
            using (var stream = new MemoryStream(bytes))
            {
                await _fileService.WriteStreamAsync(path, stream, 333);
            }
            Assert.True(bytes.SequenceEqual(await _fileService.ReadAllBytesAsync(path)));
            await _fileService.DeleteAsync(path);
        }

        [Fact]
        public async Task CancelledTokenStopsOperations()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var path = $"{TEST_CONTAINER_NAME}/Cancelled/x.txt";
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _fileService.WriteAllTextAsync(path, "x", cts.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _fileService.ExistsAsync(path, cts.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _fileService.ListFilesAsync(TEST_CONTAINER_NAME, cts.Token));
        }

        [Fact]
        public async Task GetStreamReadsTheWholeFile()
        {
            var bytes = GenerateRandomBytes(5 * 1024 * 1024 + 17);
            var path = $"{TEST_CONTAINER_NAME}/Streamed/data.bin";
            await _fileService.WriteAllBytesAsync(path, bytes);

            using (var stream = await _fileService.GetStreamAsync(path))
            using (var copy = new MemoryStream())
            {
                Assert.True(stream.CanRead);
                await stream.CopyToAsync(copy);
                Assert.True(bytes.SequenceEqual(copy.ToArray()));
            }

            // The stream was disposed, so the file can be deleted (it would stay locked on Windows otherwise).
            await _fileService.DeleteAsync(path);
        }

        [Fact]
        public void ObsoleteMetadataNameStillWorks()
        {
#pragma warning disable CS0618 // the obsolete alias is what this test checks
            IFileMetadata metadata = new FileMetdataBase { FileName = "a.txt" };
#pragma warning restore CS0618
            Assert.IsAssignableFrom<FileMetadata>(metadata);
        }

        private sealed class FailingStream : Stream
        {
            private readonly int _failAfter;
            private int _position;
            public FailingStream(int failAfter) => _failAfter = failAfter;
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => _position; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_position >= _failAfter) throw new IOException("Simulated network failure");
                var n = Math.Min(count, _failAfter - _position);
                Array.Fill(buffer, (byte)7, offset, n);
                _position += n;
                return n;
            }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        [Fact]
        public async Task FailedStreamWriteKeepsThePreviousFile()
        {
            var directory = $"{TEST_CONTAINER_NAME}/AtomicWrite";
            var path = $"{directory}/data.txt";
            await _fileService.WriteAllTextAsync(path, "original");

            await Assert.ThrowsAsync<IOException>(() => _fileService.WriteStreamAsync(path, new FailingStream(1000), 256));

            Assert.Equal("original", await _fileService.ReadAllTextAsync(path));
            Assert.Equal(new[] { "data.txt" }, await _fileService.ListFilesAsync(directory));
            await _fileService.DeleteDirectoryAndContentsAsync(directory);
        }

        #region helpers

        public byte[] GenerateRandomBytes(int bytes = 256)
        {
            byte[] randomBytes = new byte[bytes];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(randomBytes);
            }
            return randomBytes;
        }

        #endregion

    }
}