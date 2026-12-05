using System.Text;
using AsYouLikeIt.FileProviders.Explorer.Explorer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace AsYouLikeIt.FileProviders.Explorer.Pages;

public class EditModel : ExplorerPageModel
{
    private readonly ExplorerOptions _options;

    public EditModel(ProfileRegistry profiles, IOptions<ExplorerOptions> options, ILogger<EditModel> logger) : base(profiles, logger)
    {
        _options = options.Value;
    }

    [BindProperty(SupportsGet = true)]
    public string Name { get; set; } = string.Empty;

    [BindProperty]
    public string? FileContent { get; set; }

    public string? LoadError { get; private set; }
    public bool CanEdit { get; private set; }
    public string FilePath => PathHelper.Combine(CurrentPath, Name);

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ResolveProfileAndPath()) return RedirectToPage("/Index");
        try
        {
            var metadata = await Service.GetFileMetadataAsync(FilePath, cancellationToken);
            if (metadata.Size > _options.MaxEditKilobytes * 1024L)
            {
                LoadError = $"This file is {PathHelper.FormatSize(metadata.Size)}. The editor opens files up to {_options.MaxEditKilobytes} KB; download it instead.";
                return Page();
            }
            var bytes = await Service.ReadAllBytesAsync(FilePath, cancellationToken);
            if (Array.IndexOf(bytes, (byte)0) >= 0)
            {
                LoadError = "This looks like a binary file, so it can't be edited as text. Download it instead, or upload a replacement.";
                return Page();
            }
            FileContent = Encoding.UTF8.GetString(bytes);
            CanEdit = true;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            LoadError = Describe(ex);
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ResolveProfileAndPath()) return RedirectToPage("/Index");
        var saved = await TryAsync(() => Service.WriteAllTextAsync(FilePath, FileContent ?? string.Empty, cancellationToken), $"Saved {Name}.");
        return saved ? BackToFolder() : RedirectToPage("/Edit", new { profile = ProfileName, path = CurrentPath, name = Name });
    }
}
