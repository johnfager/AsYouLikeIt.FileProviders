# AsYouLikeIt.FileProviders Explorer

A local web app for trying the library by hand: browse folders, upload, download, edit, rename and delete files, and see each file's metadata, on the local file system or Azure Blob Storage. It references the library project directly, so a change to the library shows up on the next run. It is not packaged or published.

## Run it

```
cd src/AsYouLikeIt.FileProviders.Explorer
cp appsettings.Development.template.json appsettings.Development.json   # git ignores this file
dotnet run
```

Then open https://localhost:7180.

## Sign-in

Only the Google accounts listed in `Authentication:AllowedEmails` get in. An empty list lets nobody in.

1. In the [Google Cloud console](https://console.cloud.google.com/apis/credentials), create an **OAuth client ID** of type **Web application**.
2. Add the redirect URI `https://localhost:7180/signin-google`.
3. Store the credentials as user secrets, outside the repo:

   ```
   dotnet user-secrets set "Authentication:Google:ClientId" "<client id>"
   dotnet user-secrets set "Authentication:Google:ClientSecret" "<client secret>"
   ```

4. Put your address in `Authentication:AllowedEmails` in `appsettings.Development.json`.

To skip Google while developing, set `Authentication:AllowLocalDeveloperSignIn` to `true`. The login page then shows **Continue as local developer**. It works only in the Development environment and only for requests from the same machine.

## Test accounts and API keys

For testing without Google, configure fake identities. Both work only in the Development environment, unless `Authentication:AllowTestIdentitiesOutsideDevelopment` is `true` (for example on a shared test server). Configured identities are let in without being listed in `AllowedEmails`.

Keep the names in `appsettings.Development.json` and the secrets in user secrets:

```
dotnet user-secrets set "Authentication:TestAccounts:0:UserName" "tester"
dotnet user-secrets set "Authentication:TestAccounts:0:Password" "<at least 8 characters>"
dotnet user-secrets set "Authentication:ApiKeys:0:Name" "claude-agent"
dotnet user-secrets set "Authentication:ApiKeys:0:Key" "<at least 16 characters>"
```

Generate a key with `openssl rand -base64 32`. An entry with a shorter password or key is ignored, and the app logs a warning at startup.

- **Test accounts** sign in with a user name and password on the login page. `Email` and `DisplayName` are optional.
- **API keys** authenticate any request that sends the key in the `X-Explorer-Api-Key` header. Change the header name with `Authentication:ApiKeyHeader`. Requests with the header skip the antiforgery check, because a browser can't add that header to a cross-site request. That lets agents post the page forms directly.

### JSON API for agents

All paths are relative to the profile's `RootPath`. Errors come back as `application/problem+json` with the library's reason.

| Request | Does |
| --- | --- |
| `GET /api/whoami` | Shows who the key or cookie signs in as |
| `GET /api/profiles` | Lists the profiles |
| `GET /api/{profile}/folder?path=docs` | Lists sub-folders and files with metadata |
| `GET /api/{profile}/metadata?path=docs/a.txt` | Gets one file's metadata |
| `GET /api/{profile}/file?path=docs/a.txt` | Downloads a file |
| `PUT /api/{profile}/file?path=docs/a.txt` | Creates or replaces a file from the request body |
| `DELETE /api/{profile}/file?path=docs/a.txt` | Deletes a file |
| `DELETE /api/{profile}/folder?path=docs` | Deletes a folder and its contents |

```
curl -H "X-Explorer-Api-Key: $KEY" "https://localhost:7180/api/Local/folder?path="
curl -X PUT -H "X-Explorer-Api-Key: $KEY" --data-binary @notes.md "https://localhost:7180/api/Local/file?path=docs/notes.md"
```

Status codes: 401 for a missing or wrong key, 404 for a missing file or profile, 400 for a rejected path (such as `..`), and 502 when the storage service can't be reached.

## Storage profiles

Each entry under `Explorer:Profiles` is one storage location, picked from the drop-down at the top of the page. A profile takes the library's own `FileProviderOptions` settings (`Provider`, `FileSystem`, `AzureBlob`), plus:

- `RootPath`: the top folder shown. For Azure this is the container name and is required.
- `Description`: text shown next to the profile name.

```json
"Explorer": {
  "DefaultProfile": "Local",
  "Profiles": {
    "Local":   { "Provider": "FileSystem", "FileSystem": { "ContentRootPath": "App_Data/files" } },
    "Share":   { "Provider": "FileSystem", "FileSystem": { "ContentRootPath": "D:\\Shared\\Test" } },
    "Azurite": { "Provider": "AzureBlob", "RootPath": "explorer",
                 "AzureBlob": { "ConnectionString": "UseDevelopmentStorage=true", "UseLowerCase": true } },
    "AzureTest": { "Provider": "AzureBlob", "RootPath": "explorer",
                   "AzureBlob": { "StorageAccountName": "mytestaccount", "UseLowerCase": true } }
  }
}
```

- A relative `ContentRootPath` is resolved under the app's folder. `App_Data/` is git-ignored.
- **Azurite** is the local Azure Storage emulator. Start it with `npx azurite-blob --skipApiVersionCheck`.
- For a **test storage account**, keep the key out of the repo. Either set it as a user secret (`dotnet user-secrets set "Explorer:Profiles:AzureTest:AzureBlob:AccessKey" "<key>"`), or leave `AccessKey` empty to sign in with your Azure account (`az login`). That needs the **Storage Blob Data Contributor** role on the account.

## What each action calls

| Action | `IFileService` method |
| --- | --- |
| Open a folder | `ListSubDirectoriesAsync`, `ListFilesWithMetadataAsync` |
| File details | `ExistsAsync`, `GetFileMetadataAsync` |
| Upload | `WriteStreamAsync` |
| New text file, Edit | `WriteAllTextAsync`, `ReadAllBytesAsync` |
| Download | `GetStreamAsync` |
| Rename | `GetStreamAsync`, `WriteStreamAsync`, `DeleteAsync` (the interface has no rename) |
| Delete, Delete folder | `DeleteAsync`, `DeleteDirectoryAndContentsAsync` |

Errors from the library, such as a rejected `..` path or a missing file, are shown on the page as the library reports them. So is unreachable storage, such as Azurite not running.
