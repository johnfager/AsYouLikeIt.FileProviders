using AsYouLikeIt.FileProviders;

namespace AsYouLikeIt.FileProviders.Explorer.Explorer;

/// <summary>The "Explorer" configuration section: the storage profiles the app can switch between.</summary>
public class ExplorerOptions
{
    public const string SectionName = "Explorer";

    /// <summary>The profile shown first. Defaults to the first profile.</summary>
    public string? DefaultProfile { get; set; }

    /// <summary>Profiles by name, for example "Local" and "Azure".</summary>
    public Dictionary<string, ExplorerProfile> Profiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Largest upload accepted, in megabytes.</summary>
    public int MaxUploadMegabytes { get; set; } = 512;

    /// <summary>Largest file opened in the text editor, in kilobytes.</summary>
    public int MaxEditKilobytes { get; set; } = 1024;
}

/// <summary>One storage location: the library's provider settings plus where browsing starts.</summary>
public class ExplorerProfile : FileProviderOptions
{
    /// <summary>
    /// The top folder shown for this profile. Required for Azure (a container name, such as "explorer"),
    /// optional for the file system (empty means the content root).
    /// </summary>
    public string RootPath { get; set; } = string.Empty;

    /// <summary>Optional text shown next to the profile name.</summary>
    public string? Description { get; set; }
}
