using System.Security.Claims;
using System.Text;
using AsYouLikeIt.FileProviders.Explorer.Explorer;
using AsYouLikeIt.FileProviders.Services;
using Microsoft.AspNetCore.Mvc;

namespace AsYouLikeIt.FileProviders.Explorer.Pages;

/// <summary>
/// Crawls a folder and everything below it in the background, then shows every file in one table,
/// with thumbnails for images and icons for common document types.
/// </summary>
public class ReportModel : ExplorerPageModel
{
    private readonly ReportJobStore _jobs;

    public ReportModel(ProfileRegistry profiles, ReportJobStore jobs, ILogger<ReportModel> logger) : base(profiles, logger)
    {
        _jobs = jobs;
    }

    [BindProperty(SupportsGet = true, Name = "job")]
    public string? JobId { get; set; }

    public ReportJob? Job { get; private set; }
    public ReportOptions Options => _jobs.Options;
    public long MaxThumbnailBytes => (long)Options.MaxThumbnailMegabytes * 1024 * 1024;

    public static string OwnerOf(ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.Email) ?? user.Identity?.Name ?? string.Empty;

    public IActionResult OnGet()
    {
        if (!ResolveProfileAndPath()) return RedirectToPage("/Index");
        if (JobId != null)
        {
            Job = _jobs.Get(JobId, OwnerOf(User));
            if (Job == null)
            {
                ErrorMessage = "That report has expired or belongs to someone else. Start a new one.";
                return RedirectToPage("/Report", new { profile = ProfileName, path = CurrentPath });
            }
        }
        return Page();
    }

    public IActionResult OnPostStart()
    {
        if (!ResolveProfileAndPath()) return RedirectToPage("/Index");
        try
        {
            var job = _jobs.Start(ProfileName!, CurrentPath!, OwnerOf(User));
            return RedirectToPage("/Report", new { profile = ProfileName, path = CurrentPath, job = job.Id });
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            ErrorMessage = Describe(ex, ProfileName);
            return RedirectToPage("/Report", new { profile = ProfileName, path = CurrentPath });
        }
    }

    public IActionResult OnPostCancel()
    {
        var job = _jobs.Get(JobId, OwnerOf(User));
        if (job != null) _jobs.Cancel(job);
        return RedirectToPage("/Report", new { profile = ProfileName, path = CurrentPath, job = JobId });
    }

    /// <summary>Progress for the waiting screen, polled by its script.</summary>
    public IActionResult OnGetStatus()
    {
        var job = _jobs.Get(JobId, OwnerOf(User));
        if (job == null) return NotFound();
        return new JsonResult(new
        {
            status = job.Status.ToString(),
            folders = job.FoldersScanned,
            files = job.FilesFound,
            currentFolder = job.CurrentFolder,
            seconds = Math.Round(job.Elapsed.TotalSeconds, 1)
        });
    }

    public IActionResult OnGetCsv()
    {
        var job = _jobs.Get(JobId, OwnerOf(User));
        if (job == null || job.Status == ReportStatus.Running) return NotFound();
        var name = $"file-report-{job.Profile}-{job.StartedAt:yyyyMMdd-HHmmss}.csv";
        return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(ReportJobStore.ToCsv(job))).ToArray(), "text/csv", name);
    }

    /// <summary>Serves an image for a thumbnail. Only image types, only inside the profile, and only up to the size limit.</summary>
    public async Task<IActionResult> OnGetThumbnailAsync(string? file, CancellationToken cancellationToken)
    {
        if (!ResolveProfileAndPath() || string.IsNullOrWhiteSpace(file)) return NotFound();
        var path = PathHelper.Combine(file);
        if (!PathHelper.IsWithin(path, RootPath) || !FileKinds.For(Path.GetExtension(path)).IsImage) return NotFound();
        try
        {
            var metadata = await Service.GetFileMetadataAsync(path, cancellationToken);
            if (metadata.Size > MaxThumbnailBytes) return NotFound();
            var stream = await Service.GetStreamAsync(path, cancellationToken);
            // An SVG opened directly could run script; sandbox it and stop the browser guessing other types.
            Response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            Response.Headers["Cache-Control"] = "private, max-age=300";
            return new FileStreamResult(stream, ContentTypes.FromFileName(path));
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return NotFound();
        }
    }
}
