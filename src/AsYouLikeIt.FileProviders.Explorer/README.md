# AsYouLikeIt.FileProviders Explorer

A local web app for trying the library by hand: browse folders, upload, download, edit, rename and delete files, and see each file's metadata, on the local file system or Azure Blob Storage. It references the library project directly, so a change to the library shows up on the next run. It is not packaged or published.

## Set up your machine

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). For a real Azure storage account, you also need its name, a container, and either an access key or the Azure CLI.

1. Create your own settings file. Git ignores it, so it holds your machine's paths and profiles:

   ```
   cd src/AsYouLikeIt.FileProviders.Explorer
   cp appsettings.Development.template.json appsettings.Development.json
   ```

2. Choose a sign-in method (see [Sign-in](#sign-in)). The quickest is to set `Authentication:AllowLocalDeveloperSignIn` to `true` in that file.
3. Add your storage profiles under `Explorer:Profiles` (see [Storage profiles](#storage-profiles)). Remove any template profiles you don't use, because a profile with placeholder values fails when you open it.
4. Store every secret with `dotnet user-secrets`, run from the Explorer folder. Never put a secret in `appsettings.json` or the template.
5. Run the app with `dotnet run` and open https://localhost:7180.

### Where settings come from

Settings are read in this order, and a later source overrides an earlier one:

1. `appsettings.json` (committed, no secrets)
2. `appsettings.Development.json` (yours, git-ignored)
3. User secrets (yours, stored outside the repo, Development only)
4. Environment variables, using `__` for `:` (for example `Explorer__Profiles__AzureTest__AzureBlob__AccessKey`)

User secrets are kept in your user profile, not the repo. On macOS and Linux they are in `~/.microsoft/usersecrets/asyoulikeit-fileproviders-explorer/secrets.json`, and on Windows in `%APPDATA%\Microsoft\UserSecrets\asyoulikeit-fileproviders-explorer\secrets.json`. To check what is set, run `dotnet user-secrets list`. The command prints the values, so don't paste its output anywhere.

### Secrets reference

| Secret | Needed for |
| --- | --- |
| `Authentication:Google:ClientId`, `Authentication:Google:ClientSecret` | Google sign-in |
| `Authentication:TestAccounts:{n}:Password` | A test account's password (8+ characters) |
| `Authentication:ApiKeys:{n}:Key` | An agent API key (16+ characters) |
| `Explorer:Profiles:{profile}:AzureBlob:AccessKey` | An Azure profile that uses an account key |
| `Explorer:Profiles:{profile}:AzureBlob:ConnectionString` | An Azure profile that uses a connection string instead |

`{profile}` must match the profile's name in `appsettings.Development.json` exactly. If it doesn't, the key is never used, and the app falls back to Azure sign-in.

### Connect to an Azure storage account

1. Add a profile to `appsettings.Development.json`. `RootPath` is the container. Set `UseLowerCase` to `false` to browse existing blobs whose names have capital letters:

   ```json
   "AzureTest": {
     "Description": "Test storage account",
     "Provider": "AzureBlob",
     "RootPath": "<container>",
     "AzureBlob": { "StorageAccountName": "<account name>", "UseLowerCase": false }
   }
   ```

2. Get the account key. In the Azure portal, open the storage account, then **Security + networking > Access keys**, and copy **key1**. Or use the CLI:

   ```
   az storage account keys list --account-name <account name> --query "[0].value" -o tsv
   ```

3. Store the key as a user secret:

   ```
   dotnet user-secrets set "Explorer:Profiles:AzureTest:AzureBlob:AccessKey" "<key>"
   ```

4. Restart the app and pick the profile from the drop-down.

To use no key at all, skip steps 2 and 3. Instead, give your Azure account the **Storage Blob Data Contributor** role on the storage account, and run `az login`. With no `AccessKey` or `ConnectionString`, the app signs in as you.

Whichever you choose, the profile reads and writes the real container. Uploads, edits, renames and deletes change live data, so use a test account or container.

### If it doesn't connect

- **"No access key: using Azure sign-in" next to the profile, or "Azure sign-in failed"**: the app found no `AccessKey` for that profile name. Set it with `dotnet user-secrets set "Explorer:Profiles:<profile>:AzureBlob:AccessKey" "<key>"`, using the exact profile name, and restart. The startup log lists every profile without a key. In Development the app skips managed identity, so a missing key fails in seconds instead of hanging.
- **403 or "AuthorizationFailure"**: the key is wrong or stored under a different profile name, or your Azure account lacks the role. Check `dotnet user-secrets list`.
- **The page reports the storage can't be reached**: the account's **Networking** settings may allow only certain networks. Add your IP address or test from an allowed network.
- **"Container name is not valid"**: container names must be 3 to 63 lowercase letters, digits and hyphens.
- **A key was shared by mistake**: rotate it in the portal (**Access keys > Rotate key**), then set the new one with `dotnet user-secrets set`.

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
| `POST /api/{profile}/report?path=docs` | Starts a file report on a folder and everything below it. Returns 202 with the report's `id` |
| `GET /api/report/{id}` | The report's progress, then every file found once `status` is `Completed` |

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

## File report

**File report**, at the top right of any folder, lists every file under that folder, however deep it goes, in one table. First a screen explains what the report does. When you press **Start report**, the crawl runs in the background, and a waiting screen shows the counts as they grow. When the crawl finishes, the page shows the table:

- Each row shows the file name with its folder, a preview, the type, size, last modified time, depth below the starting folder and the number of metadata entries.
- Images get a thumbnail. PDF, Word, text and JSON files get their own icons, and any other file shows its extension.
- You can filter by name or folder, download the table as CSV, or run the report again.

The report only reads. It uses `ListFilesWithMetadataAsync` and `ListSubDirectoriesAsync`, listing a few folders at a time. Reports are kept in memory for an hour, and only the person who started one can see it. Settings go under `Explorer:Report`:

| Setting | Default | Does |
| --- | --- | --- |
| `MaxFiles` | 25000 | Stops the crawl after this many files |
| `Parallelism` | 4 | How many folders are listed at once |
| `MaxThumbnailMegabytes` | 8 | Larger images show an icon instead of a thumbnail |
| `KeepMinutes` | 60 | How long a finished report is kept |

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
| File report | `ListFilesWithMetadataAsync`, `ListSubDirectoriesAsync` for every folder; `GetFileMetadataAsync`, `GetStreamAsync` for thumbnails |

Errors from the library, such as a rejected `..` path or a missing file, are shown on the page as the library reports them. So is unreachable storage, such as Azurite not running.
