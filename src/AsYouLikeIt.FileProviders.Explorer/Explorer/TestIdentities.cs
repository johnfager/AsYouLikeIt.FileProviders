using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace AsYouLikeIt.FileProviders.Explorer.Explorer;

public static class ExplorerAuth
{
    public const string ApiKeyScheme = "ApiKey";
    public const string SelectorScheme = "ExplorerSelector";

    /// <summary>Set on identities that come from configuration (test accounts, API keys, local developer).</summary>
    public const string ConfiguredIdentityClaim = "explorer:configured-identity";

    /// <summary>Compares secrets in constant time, so response timing does not reveal how much of a guess matched.</summary>
    public static bool SecretEquals(string? expected, string? actual)
    {
        if (expected == null || actual == null) return false;
        var a = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var b = SHA256.HashData(Encoding.UTF8.GetBytes(actual));
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    public static ClaimsPrincipal Principal(string authenticationType, string name, string email, string source) =>
        new(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Name, name),
            new Claim(ClaimTypes.Email, email),
            new Claim(ConfiguredIdentityClaim, source)
        }, authenticationType));
}

/// <summary>
/// Authenticates a request whose API key header matches one of <see cref="AuthOptions.ApiKeys"/>.
/// A missing header is "no result", so the request falls back to the sign-in cookie.
/// </summary>
public class ApiKeyAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private readonly AuthOptions _auth;
    private readonly bool _enabled;

    public ApiKeyAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
        AuthOptions auth, IWebHostEnvironment environment) : base(options, logger, encoder)
    {
        _auth = auth;
        _enabled = environment.IsDevelopment() || auth.AllowTestIdentitiesOutsideDevelopment;
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(_auth.ApiKeyHeader, out var values) || string.IsNullOrEmpty(values.ToString()))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }
        if (!_enabled)
        {
            return Task.FromResult(AuthenticateResult.Fail("API keys are turned off outside Development."));
        }

        var presented = values.ToString().Trim();
        // Check every key, so the time taken does not depend on which one matched.
        AuthOptions.ApiKeyEntry? match = null;
        foreach (var entry in _auth.UsableApiKeys)
        {
            if (ExplorerAuth.SecretEquals(entry.Key, presented)) match = entry;
        }
        if (match == null)
        {
            Logger.LogWarning("Rejected an invalid API key from {RemoteIp}", Context.Connection.RemoteIpAddress);
            return Task.FromResult(AuthenticateResult.Fail("Invalid API key."));
        }

        var principal = ExplorerAuth.Principal(ExplorerAuth.ApiKeyScheme, match.Name!, match.Email ?? $"{match.Name}@agents.local", "api-key:" + match.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, ExplorerAuth.ApiKeyScheme)));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = $"{ExplorerAuth.ApiKeyScheme} header=\"{_auth.ApiKeyHeader}\"";
        return Task.CompletedTask;
    }
}

/// <summary>
/// Validates antiforgery tokens on form posts, except for requests authenticated by API key header.
/// A browser cannot add that header to a cross-site request, so those requests are not open to CSRF,
/// and agents can post forms without first scraping a token.
/// </summary>
public class ConditionalAntiforgeryFilter : IAsyncAuthorizationFilter
{
    private readonly IAntiforgery _antiforgery;

    public ConditionalAntiforgeryFilter(IAntiforgery antiforgery) => _antiforgery = antiforgery;

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var request = context.HttpContext.Request;
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method) || HttpMethods.IsTrace(request.Method))
        {
            return;
        }
        if (context.HttpContext.User.Identity is { IsAuthenticated: true, AuthenticationType: ExplorerAuth.ApiKeyScheme })
        {
            return;
        }
        try
        {
            await _antiforgery.ValidateRequestAsync(context.HttpContext);
        }
        catch (AntiforgeryValidationException)
        {
            context.Result = new AntiforgeryValidationFailedResult();
        }
    }
}
