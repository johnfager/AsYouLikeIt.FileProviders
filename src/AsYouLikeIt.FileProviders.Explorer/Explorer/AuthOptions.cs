namespace AsYouLikeIt.FileProviders.Explorer.Explorer;

/// <summary>The "Authentication" configuration section.</summary>
public class AuthOptions
{
    public const string SectionName = "Authentication";

    public GoogleOptions Google { get; set; } = new();

    /// <summary>Google accounts allowed in. Everyone else is refused, and an empty list refuses everyone.</summary>
    public List<string> AllowedEmails { get; set; } = new();

    /// <summary>
    /// Shows a "Continue as local developer" button that skips Google. Honoured only in the Development
    /// environment and only for requests from this machine.
    /// </summary>
    public bool AllowLocalDeveloperSignIn { get; set; }

    public bool GoogleConfigured => !string.IsNullOrWhiteSpace(Google.ClientId) && !string.IsNullOrWhiteSpace(Google.ClientSecret);

    public class GoogleOptions
    {
        public string? ClientId { get; set; }
        public string? ClientSecret { get; set; }
    }
}
