namespace AsYouLikeIt.FileProviders.Explorer.Explorer;

/// <summary>The "Authentication" configuration section.</summary>
public class AuthOptions
{
    public const string SectionName = "Authentication";

    public const int MinimumPasswordLength = 8;
    public const int MinimumApiKeyLength = 16;

    public GoogleOptions Google { get; set; } = new();

    /// <summary>Google accounts allowed in. Everyone else is refused, and an empty list refuses everyone.</summary>
    public List<string> AllowedEmails { get; set; } = new();

    /// <summary>
    /// Shows a "Continue as local developer" button that skips Google. Honoured only in the Development
    /// environment and only for requests from this machine.
    /// </summary>
    public bool AllowLocalDeveloperSignIn { get; set; }

    /// <summary>
    /// Fake accounts that sign in with a user name and password on the login page, for manual testing.
    /// Put the passwords in user secrets, not in appsettings files.
    /// </summary>
    public List<TestAccount> TestAccounts { get; set; } = new();

    /// <summary>
    /// Keys that authenticate a request sent with the <see cref="ApiKeyHeader"/> header, for scripts and AI agents.
    /// Put the keys in user secrets, not in appsettings files.
    /// </summary>
    public List<ApiKeyEntry> ApiKeys { get; set; } = new();

    /// <summary>The request header that carries an API key. Defaults to "X-Explorer-Api-Key".</summary>
    public string ApiKeyHeader { get; set; } = "X-Explorer-Api-Key";

    /// <summary>
    /// Test accounts and API keys work only in the Development environment unless this is true
    /// (for example on a shared test server).
    /// </summary>
    public bool AllowTestIdentitiesOutsideDevelopment { get; set; }

    public bool GoogleConfigured => !string.IsNullOrWhiteSpace(Google.ClientId) && !string.IsNullOrWhiteSpace(Google.ClientSecret);

    /// <summary>Test accounts with a user name and a password of at least <see cref="MinimumPasswordLength"/> characters.</summary>
    public IEnumerable<TestAccount> UsableTestAccounts =>
        TestAccounts.Where(a => !string.IsNullOrWhiteSpace(a.UserName) && (a.Password?.Length ?? 0) >= MinimumPasswordLength);

    /// <summary>API keys with a name and a key of at least <see cref="MinimumApiKeyLength"/> characters.</summary>
    public IEnumerable<ApiKeyEntry> UsableApiKeys =>
        ApiKeys.Where(k => !string.IsNullOrWhiteSpace(k.Name) && (k.Key?.Length ?? 0) >= MinimumApiKeyLength);

    public class GoogleOptions
    {
        public string? ClientId { get; set; }
        public string? ClientSecret { get; set; }
    }

    public class TestAccount
    {
        public string? UserName { get; set; }
        public string? Password { get; set; }
        /// <summary>Optional; defaults to "{UserName}@test.local".</summary>
        public string? Email { get; set; }
        public string? DisplayName { get; set; }
    }

    public class ApiKeyEntry
    {
        /// <summary>Who the key is for, such as "claude-agent". Shown as the signed-in name.</summary>
        public string? Name { get; set; }
        public string? Key { get; set; }
        /// <summary>Optional; defaults to "{Name}@agents.local".</summary>
        public string? Email { get; set; }
    }
}
