using System.Collections.Concurrent;
using AsYouLikeIt.FileProviders.Services;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;

namespace AsYouLikeIt.FileProviders.Explorer.Explorer;

/// <summary>
/// Builds one <see cref="IFileService"/> per configured profile, on first use, with the library's factory.
/// </summary>
public class ProfileRegistry
{
    private readonly ExplorerOptions _options;
    private readonly ILoggerFactory _loggerFactory;
    private readonly IHostEnvironment _environment;
    private readonly ConcurrentDictionary<string, Lazy<IFileService>> _services = new(StringComparer.OrdinalIgnoreCase);

    public ProfileRegistry(IOptions<ExplorerOptions> options, ILoggerFactory loggerFactory, IHostEnvironment environment)
    {
        _options = options.Value;
        _loggerFactory = loggerFactory;
        _environment = environment;
        _developerCredential = new Lazy<TokenCredential?>(CreateDeveloperCredential);
    }

    private readonly Lazy<TokenCredential?> _developerCredential;

    public IReadOnlyCollection<string> Names => _options.Profiles.Keys;

    public string DefaultName =>
        !string.IsNullOrWhiteSpace(_options.DefaultProfile) && _options.Profiles.ContainsKey(_options.DefaultProfile)
            ? _options.DefaultProfile
            : _options.Profiles.Keys.FirstOrDefault() ?? string.Empty;

    public ExplorerProfile? Find(string? name) =>
        name != null && _options.Profiles.TryGetValue(name, out var profile) ? profile : null;

    public string ResolveName(string? requested) => Find(requested) != null ? _options.Profiles.Keys.First(k => k.Equals(requested, StringComparison.OrdinalIgnoreCase)) : DefaultName;

    /// <summary>Returns the profile's service, creating it on first use. Throws when the profile's settings are invalid.</summary>
    public IFileService Get(string name)
    {
        var profile = Find(name) ?? throw new InvalidOperationException($"No profile named '{name}' is configured under {ExplorerOptions.SectionName}:Profiles.");
        // Without a root, an Azure profile could reach every container in the account.
        if (Services.FileServiceFactoryNames.IsAzure(profile.Provider) && PathHelper.Combine(profile.RootPath).Length == 0)
        {
            throw new InvalidOperationException($"Profile '{name}' uses Azure, so it needs a RootPath (the container name) under {ExplorerOptions.SectionName}:Profiles:{name}:RootPath.");
        }
        return _services.GetOrAdd(name, _ => new Lazy<IFileService>(() => FileServiceFactory.Create(Prepare(profile), _loggerFactory, UsesAzureSignIn(profile) ? _developerCredential.Value : null))).Value;
    }

    /// <summary>True for an Azure profile with no access key or connection string, which signs in with an Azure account instead.</summary>
    public static bool UsesAzureSignIn(ExplorerProfile profile) =>
        Services.FileServiceFactoryNames.IsAzure(profile.Provider)
        && string.IsNullOrWhiteSpace(profile.AzureBlob?.AccessKey)
        && string.IsNullOrWhiteSpace(profile.AzureBlob?.ConnectionString);

    /// <summary>
    /// On a developer's machine, sign in with the developer's own tools (az login, azd, Visual Studio, environment variables)
    /// and skip managed identity: probing for it off Azure can stall a request for minutes while the storage client retries.
    /// Elsewhere, null lets the library use its default, which includes managed identity.
    /// </summary>
    private TokenCredential? CreateDeveloperCredential() => _environment.IsDevelopment()
        ? new DefaultAzureCredential(new DefaultAzureCredentialOptions
        {
            ExcludeManagedIdentityCredential = true,
            ExcludeWorkloadIdentityCredential = true,
            CredentialProcessTimeout = TimeSpan.FromSeconds(15)
        })
        : null;

    // A relative ContentRootPath (such as "App_Data/files") is taken relative to the app's folder.
    private FileProviderOptions Prepare(ExplorerProfile profile)
    {
        if (profile.FileSystem?.ContentRootPath is { Length: > 0 } root && !Path.IsPathRooted(root))
        {
            var full = Path.GetFullPath(Path.Combine(_environment.ContentRootPath, root));
            Directory.CreateDirectory(full);
            return new FileProviderOptions
            {
                Provider = profile.Provider,
                AzureBlob = profile.AzureBlob,
                FileSystem = new EnvironmentContext { ContentRootPath = full, AllowedRootPaths = profile.FileSystem.AllowedRootPaths }
            };
        }
        return profile;
    }
}
