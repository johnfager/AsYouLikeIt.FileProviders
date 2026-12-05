using AsYouLikeIt.FileProviders;
using AsYouLikeIt.FileProviders.Explorer.Explorer;
using Microsoft.AspNetCore.Mvc;

namespace AsYouLikeIt.FileProviders.Explorer.Pages;

public class DetailsModel : ExplorerPageModel
{
    private readonly ReportOptions _reportOptions;

    public DetailsModel(ProfileRegistry profiles, Microsoft.Extensions.Options.IOptions<ReportOptions> reportOptions, ILogger<DetailsModel> logger) : base(profiles, logger)
    {
        _reportOptions = reportOptions.Value;
    }

    /// <summary>Images up to this size are shown on the page; the same limit as report thumbnails.</summary>
    public int MaxPreviewMegabytes => _reportOptions.MaxThumbnailMegabytes;
    public long MaxPreviewBytes => (long)MaxPreviewMegabytes * 1024 * 1024;

    [BindProperty(SupportsGet = true)]
    public string Name { get; set; } = string.Empty;

    /// <summary>True when the report loads this page into its pop-up, so the page renders without the site layout.</summary>
    [BindProperty(SupportsGet = true)]
    public bool Modal { get; set; }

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
