using AsYouLikeIt.FileProviders;
using AsYouLikeIt.FileProviders.Explorer.Explorer;
using Microsoft.AspNetCore.Mvc;

namespace AsYouLikeIt.FileProviders.Explorer.Pages;

public class DetailsModel : ExplorerPageModel
{
    public DetailsModel(ProfileRegistry profiles, ILogger<DetailsModel> logger) : base(profiles, logger) { }

    [BindProperty(SupportsGet = true)]
    public string Name { get; set; } = string.Empty;

    public IFileMetadata? Metadata { get; private set; }
    public bool Exists { get; private set; }
    public string? LoadError { get; private set; }
    public string FilePath => PathHelper.Combine(CurrentPath, Name);

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ResolveProfileAndPath()) return RedirectToPage("/Index");
        try
        {
            Exists = await Service.ExistsAsync(FilePath, cancellationToken);
            Metadata = await Service.GetFileMetadataAsync(FilePath, cancellationToken);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            LoadError = Describe(ex, ProfileName);
        }
        return Page();
    }
}
