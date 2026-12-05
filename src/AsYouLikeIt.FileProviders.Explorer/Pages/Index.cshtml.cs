using AsYouLikeIt.FileProviders;
using AsYouLikeIt.FileProviders.Explorer.Explorer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace AsYouLikeIt.FileProviders.Explorer.Pages;

public class IndexModel : ExplorerPageModel
{
    // IFileService has no "write only if absent", so renames in this app are serialized to stop two
    // renames to the same name from both passing the exists check and overwriting each other.
    private static readonly SemaphoreSlim RenameLock = new(1, 1);

    private readonly ExplorerOptions _options;

    public IndexModel(ProfileRegistry profiles, IOptions<ExplorerOptions> options, ILogger<IndexModel> logger) : base(profiles, logger)
    {
        _options = options.Value;
    }

    public List<string> Folders { get; private set; } = new();
    public List<IFileMetadata> Files { get; private set; } = new();
    public string? LoadError { get; private set; }
    public IReadOnlyCollection<string> ProfileNames => Profiles.Names;
    public int MaxUploadMegabytes => _options.MaxUploadMegabytes;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ResolveProfileAndPath())
        {
            return Page();
        }
        try
        {
            Folders = await Service.ListSubDirectoriesAsync(CurrentPath!, cancellationToken);
            Files = await Service.ListFilesWithMetadataAsync(CurrentPath!, cancellationToken);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Logger.LogInformation(ex, "Listing failed");
            LoadError = Describe(ex, ProfileName);
        }
        return Page();
    }

    public async Task<IActionResult> OnPostUploadAsync(List<IFormFile> uploads, CancellationToken cancellationToken)
    {
        if (!ResolveProfileAndPath()) return BackToFolder();
        if (uploads.Count == 0)
        {
            ErrorMessage = "Choose one or more files to upload.";
            return BackToFolder();
        }
        await TryAsync(async () =>
        {
            foreach (var upload in uploads)
            {
                await using var stream = upload.OpenReadStream();
                await Service.WriteStreamAsync(PathHelper.Combine(CurrentPath, Path.GetFileName(upload.FileName)), stream, cancellationToken: cancellationToken);
            }
        }, $"Uploaded {uploads.Count} file(s).");
        return BackToFolder();
    }

    public async Task<IActionResult> OnPostNewFileAsync(string name, CancellationToken cancellationToken)
    {
        // Read the raw form value: model binding turns whitespace-only text into null.
        var content = Request.HasFormContentType ? Request.Form["content"].ToString() : string.Empty;
        if (!ResolveProfileAndPath()) return BackToFolder();
        if (string.IsNullOrWhiteSpace(name))
        {
            ErrorMessage = "Enter a file name. Use a/b/c.txt to create folders at the same time.";
            return BackToFolder();
        }
        await TryAsync(() => Service.WriteAllTextAsync(PathHelper.Combine(CurrentPath, name), content, cancellationToken), $"Created {name}.");
        return BackToFolder();
    }

    public async Task<IActionResult> OnPostDeleteAsync(string name, CancellationToken cancellationToken)
    {
        if (!ResolveProfileAndPath()) return BackToFolder();
        await TryAsync(() => Service.DeleteAsync(PathHelper.Combine(CurrentPath, name), cancellationToken), $"Deleted {name}.");
        return BackToFolder();
    }

    public async Task<IActionResult> OnPostDeleteFolderAsync(string name, CancellationToken cancellationToken)
    {
        if (!ResolveProfileAndPath()) return BackToFolder();
        await TryAsync(() => Service.DeleteDirectoryAndContentsAsync(PathHelper.Combine(CurrentPath, name), cancellationToken), $"Deleted folder {name} and everything in it.");
        return BackToFolder();
    }

    /// <summary>IFileService has no rename, so this copies the file through a stream and deletes the original.</summary>
    public async Task<IActionResult> OnPostRenameAsync(string name, string newName, CancellationToken cancellationToken)
    {
        if (!ResolveProfileAndPath()) return BackToFolder();
        if (string.IsNullOrWhiteSpace(newName) || newName == name)
        {
            ErrorMessage = "Enter a different name.";
            return BackToFolder();
        }
        var from = PathHelper.Combine(CurrentPath, name);
        var to = PathHelper.Combine(CurrentPath, newName);
        await TryAsync(async () =>
        {
            await RenameLock.WaitAsync(cancellationToken);
            try
            {
                if (await Service.ExistsAsync(to, cancellationToken))
                {
                    throw new InvalidOperationException($"{newName} already exists.");
                }
                await using (var source = await Service.GetStreamAsync(from, cancellationToken))
                {
                    await Service.WriteStreamAsync(to, source, cancellationToken: cancellationToken);
                }
                await Service.DeleteAsync(from, cancellationToken);
            }
            finally
            {
                RenameLock.Release();
            }
        }, $"Renamed {name} to {newName}.");
        return BackToFolder();
    }

    public async Task<IActionResult> OnGetDownloadAsync(string name, CancellationToken cancellationToken)
    {
        if (!ResolveProfileAndPath()) return NotFound();
        var path = PathHelper.Combine(CurrentPath, name);
        try
        {
            var stream = await Service.GetStreamAsync(path, cancellationToken);
            return new FileStreamResult(stream, Services.ContentTypes.FromFileName(name)) { FileDownloadName = Path.GetFileName(name), EnableRangeProcessing = stream.CanSeek };
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            ErrorMessage = Describe(ex, ProfileName);
            return BackToFolder();
        }
    }
}
