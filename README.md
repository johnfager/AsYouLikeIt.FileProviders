# AsYouLikeIt.FileProvider
## The As You Like It File Provider
Abstractions on locations for files and file systems that allow for cloud and local physical file access.
- Configures via DI to work with files on the physical file system for CRUD operations.

### IFileService
An interface to handle file sytem CRUD operations.

### FileSystemService
An implementation for physical file systems

### AzureBlobFileService
An implementation for Azure Blob Storage file systems.

### Configuration

Register the provider from configuration, then inject `IFileService`:

```csharp
builder.Services.AddFileProviders(builder.Configuration);
```

```json
{
  "FileProviders": {
    "Provider": "AzureBlob",
    "FileSystem": {
      "ContentRootPath": "/var/app/files",
      "AllowedRootPaths": [ "\\\\nas\\shared", "/mnt/exports" ]
    },
    "AzureBlob": {
      "StorageAccountName": "myaccount",
      "AccessKey": "...",
      "UseLowerCase": true
    }
  }
}
```

Set `Provider` to `FileSystem` in development and `AzureBlob` in production (for example in `appsettings.Development.json` and an environment variable `FileProviders__Provider`).

- `FileSystemService` resolves every path under `ContentRootPath`. A full path is accepted only when it falls under one of `AllowedRootPaths`. Paths with `.` or `..` segments are rejected, and a root itself cannot be deleted.
- `AzureBlobFileService` takes paths as `container/folder/file.ext`. Set `ConnectionString` instead of the account name and key to use a full connection string, or `UseDevelopmentStorage=true` for Azurite.

### Running the tests

The Azure tests need storage. Either start Azurite (`npx azurite-blob`), set `FILEPROVIDERS_TEST_AZURE_CONNECTION_STRING`, or copy `appsettings.template.json` to `appsettings.development.json` with your account details. Then run `dotnet test` from `src`.

To try the library by hand, run the Explorer web app in `src/AsYouLikeIt.FileProviders.Explorer` (see its README).

See `CHANGELOG.md` for changes and `RELEASING.md` for publishing to NuGet.

***

## Version History

### 1.2.0.1
- Added support for listing directories.

### 1.2.1.0
- Added support for lower case conversion in Azure paths and more blob name safety checking
- Added support for different EndpointSuffix to StorageAccountConfig
- Clean up project folder structure