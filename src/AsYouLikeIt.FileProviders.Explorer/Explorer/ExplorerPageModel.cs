using AsYouLikeIt.FileProviders.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace AsYouLikeIt.FileProviders.Explorer.Explorer;

/// <summary>Shared profile and path handling for the explorer pages.</summary>
public abstract class ExplorerPageModel : PageModel
{
    protected ExplorerPageModel(ProfileRegistry profiles, ILogger logger)
    {
        Profiles = profiles;
        Logger = logger;
    }

    protected ProfileRegistry Profiles { get; }
    protected ILogger Logger { get; }

    [BindProperty(SupportsGet = true, Name = "profile")]
    public string? ProfileName { get; set; }

    [BindProperty(SupportsGet = true, Name = "path")]
    public string? CurrentPath { get; set; }

    [TempData]
    public string? StatusMessage { get; set; }

    [TempData]
    public string? ErrorMessage { get; set; }

    public ExplorerProfile? Profile { get; private set; }

    public string RootPath => PathHelper.Combine(Profile?.RootPath);

    /// <summary>Resolves the profile and keeps the path inside the profile's root. Returns false when no profile exists.</summary>
    protected bool ResolveProfileAndPath()
    {
        ProfileName = Profiles.ResolveName(ProfileName);
        Profile = Profiles.Find(ProfileName);
        if (Profile == null)
        {
            return false;
        }
        var path = PathHelper.Combine(CurrentPath);
        CurrentPath = PathHelper.IsWithin(path, RootPath) ? path : RootPath;
        return true;
    }

    protected IFileService Service => Profiles.Get(ProfileName!);

    /// <summary>Runs a storage call and turns the library's expected failures into a message for the page.</summary>
    protected async Task<bool> TryAsync(Func<Task> action, string? success = null)
    {
        try
        {
            await action();
            if (success != null) StatusMessage = success;
            return true;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Logger.LogInformation(ex, "Storage call failed");
            ErrorMessage = Describe(ex, ProfileName);
            return false;
        }
    }

    public static bool IsExpected(Exception ex) => ex is ArgumentException or InvalidOperationException or IOException
        or UnauthorizedAccessException or Azure.RequestFailedException or Azure.Identity.AuthenticationFailedException
        or Azure.Identity.CredentialUnavailableException or HttpRequestException
        || ex.GetType().Namespace == "AsYouLikeIt.Sdk.Common.Exceptions"
        // The Azure SDK wraps repeated connection failures (storage unreachable) in an AggregateException.
        || (ex is AggregateException agg && agg.InnerExceptions.Count > 0 && agg.InnerExceptions.All(IsExpected));

    public static string Describe(Exception ex, string? profile = null) => ex switch
    {
        // With no access key, the app signs in with the developer's Azure account; say how to fix either way.
        Azure.Identity.AuthenticationFailedException or Azure.Identity.CredentialUnavailableException =>
            $"Azure sign-in failed, because this profile has no access key and the app could not sign in with your Azure account. "
            + $"Store the key with: dotnet user-secrets set \"Explorer:Profiles:{profile ?? "<profile>"}:AzureBlob:AccessKey\" \"<key>\" "
            + $"(or run az login). Details: {FirstLine(ex.Message)}",
        AggregateException agg when agg.InnerExceptions.Count > 0 =>
            $"The storage service could not be reached after {agg.InnerExceptions.Count} tries. Last error: {Describe(agg.InnerExceptions[^1], profile)}",
        Azure.RequestFailedException rfe => $"Azure returned {rfe.Status} {rfe.ErrorCode}: {FirstLine(rfe.Message)}",
        // FriendlyArgumentException keeps the specific reason in its result's error list, not in Message.
        AsYouLikeIt.Sdk.Common.Exceptions.FriendlyException fe when fe.FriendlyResult?.Errors?.Count > 0 =>
            string.Join(" ", fe.FriendlyResult.Errors.Select(e => e.Error)),
        _ => $"{ex.GetType().Name}: {FirstLine(ex.Message)}"
    };

    private static string FirstLine(string message) => message.Split('\n')[0].Trim();

    protected IActionResult BackToFolder(string? path = null) =>
        RedirectToPage("/Index", new { profile = ProfileName, path = path ?? CurrentPath });
}
