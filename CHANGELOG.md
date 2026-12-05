# Changelog

All notable changes to this package are documented here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

Every pull request adds one line under `Unreleased`. At release time, `Unreleased` is renamed to the version and date.

## [Unreleased]

## [2.0.0] - 2026-12-05

### Added
- Azure without a stored key: with `StorageAccountName` (or `ServiceUri`) and no `AccessKey`, `AzureBlobFileService` uses Microsoft Entra ID through `DefaultAzureCredential` (managed identity in Azure, developer sign-in locally). `ManagedIdentityClientId` picks a user-assigned identity, and a constructor overload takes any `TokenCredential`.
- `AsYouLikeIt.FileProviders.Explorer`, a local web app in the solution for browsing and changing files through `IFileService`, with Google sign-in, configurable test accounts, API-key header sign-in and a JSON API for agents, switchable local and Azure profiles, and a background file report that lists every file below a folder with image thumbnails. It is not packaged.
- `FileServiceFactory.Create(FileProviderOptions)` builds a provider directly, for apps that need several storage locations at once.
- `services.AddFileProviders(configuration)` registers the `IFileService` named by `FileProviders:Provider` (`FileSystem` or `AzureBlob`), so each environment picks its storage in configuration. An overload takes an `Action<FileProviderOptions>`.
- `ContentTypes.FromFileName`, and Azure uploads now set `Content-Type` from the file extension.
- `EnvironmentContext.AllowedRootPaths`: extra folders, such as a shared drive or a mount, that callers may address with a full path.
- `StorageAccountConfig.ConnectionString`, used as is when set (for example `UseDevelopmentStorage=true` for Azurite).
- CI on Linux and Windows, with the Azure tests running against Azurite, and a tag-driven release workflow that publishes to nuget.org. See `RELEASING.md`.

### Changed
- **Breaking:** Every `IFileService` method takes an optional `CancellationToken`. Callers compile unchanged; classes that implement `IFileService` must add the parameter.
- **Breaking:** `GetStreamAsync` returns a stream over the file or blob instead of a `MemoryStream` with the whole content. Callers must dispose it; on Windows the file stays locked for writing until they do.
- **Breaking:** `FileMetdataBase` is renamed `FileMetadata`. The old name remains as an `[Obsolete]` subclass and is no longer `partial`.
- **Breaking:** Depends on `Azure.Storage.Blobs` 12.30.2 and `Microsoft.Extensions.*.Abstractions` 10.0.15 (was 12.16.0 and 7.0.0).
- **Breaking:** `FileSystemService` rejects paths that resolve outside `ContentRootPath` and the allowed roots, and refuses to delete a root itself.
- **Breaking:** Both services reject paths with `.` or `..` segments, null paths and null content, with `FriendlyArgumentException` or `ArgumentNullException`.
- **Breaking:** `AzureBlobFileService` validates container names against Azure's rules before calling Azure.
- **Breaking:** `EnvironmentContext.UseForwardSlashes` no longer affects disk access. Paths accept either slash and use the platform separator.
- `FileSystemService` writes through a hidden temporary file in the same folder and then swaps it into place, so a failed or cancelled write never leaves a half-written file. Listings skip those temporary files.
- `FileSystemService` lists files and folders sorted by name, so results are the same on every platform.
- `AzureBlobFileService` reuses one `BlobServiceClient`, creates each container once per instance, and no longer creates containers on reads.
- Not-found errors report the caller's path instead of the server's disk path.
- Depends on `AsYouLikeIt.Sdk.Common` 5.0.0.

### Fixed
- `FileSystemService` writes go to a temporary file that is swapped into place, so a failed or interrupted write keeps the previous file and readers never see a partial one.
- `FileSystemService` on Linux and macOS joined paths with `\`, writing one flat file instead of folders.
- `AzureBlobFileService.DeleteDirectoryAndContentsAsync("a/2024")` also deleted `a/2024-archive/...` and `a/2024.txt`.
- `AzureBlobFileService` writes wiped `ContentType` and could leave a blob without its hash or metadata. Headers and metadata now go in the same request as the content.
- `AzureBlobFileService` failed to write files with non-ASCII names, because metadata values must be ASCII. They are now percent-encoded.
- `AzureBlobFileService.GetFileMetadataAsync` put the file name in `AbsoluteDirectoryPath`, left a trailing `/` on `AbsoluteFilePath`, never set `Extension`, and threw Azure's `RequestFailedException` for a missing blob instead of `DataNotFoundException`.
- `AzureBlobFileService.DirectoryExistsAsync` always returned false for folders.
- `AzureBlobFileService.WriteStreamAsync` staged short blocks when the source stream returned partial reads, and logged `%%`.
- The test project's reference to the library failed on case-sensitive file systems.
