using System.Net;
using System.Security.Claims;
using AsYouLikeIt.FileProviders.Explorer.Explorer;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<ExplorerOptions>(builder.Configuration.GetSection(ExplorerOptions.SectionName));
var explorerOptions = builder.Configuration.GetSection(ExplorerOptions.SectionName).Get<ExplorerOptions>() ?? new ExplorerOptions();
var authOptions = builder.Configuration.GetSection(AuthOptions.SectionName).Get<AuthOptions>() ?? new AuthOptions();
var localSignInAllowed = authOptions.AllowLocalDeveloperSignIn && builder.Environment.IsDevelopment();
var testIdentitiesAllowed = builder.Environment.IsDevelopment() || authOptions.AllowTestIdentitiesOutsideDevelopment;

builder.Services.AddSingleton(authOptions);
builder.Services.AddSingleton<ProfileRegistry>();
builder.Services.Configure<ReportOptions>(builder.Configuration.GetSection(ExplorerOptions.SectionName + ":Report"));
builder.Services.AddSingleton<ReportJobStore>();
builder.Services.AddScoped<ConditionalAntiforgeryFilter>();

// Uploads go through WriteStreamAsync, so allow large bodies.
var maxUploadBytes = (long)explorerOptions.MaxUploadMegabytes * 1024 * 1024;
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = maxUploadBytes);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = maxUploadBytes);

var authentication = builder.Services
    .AddAuthentication(o =>
    {
        // The selector sends requests that carry the API key header to the API key handler,
        // and everything else to the sign-in cookie.
        o.DefaultScheme = ExplorerAuth.SelectorScheme;
        o.DefaultChallengeScheme = ExplorerAuth.SelectorScheme;
        o.DefaultSignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    })
    .AddPolicyScheme(ExplorerAuth.SelectorScheme, "Cookie or API key", o =>
    {
        o.ForwardDefaultSelector = ctx => ctx.Request.Headers.ContainsKey(authOptions.ApiKeyHeader)
            ? ExplorerAuth.ApiKeyScheme
            : CookieAuthenticationDefaults.AuthenticationScheme;
    })
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ExplorerAuth.ApiKeyScheme, null)
    .AddCookie(o =>
    {
        o.LoginPath = "/Login";
        o.AccessDeniedPath = "/AccessDenied";
        o.Cookie.Name = "explorer.auth";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.ExpireTimeSpan = TimeSpan.FromHours(8);
        // The JSON API answers 401/403 instead of redirecting to the login page.
        o.Events.OnRedirectToLogin = ctx => ApiAwareRedirect(ctx, StatusCodes.Status401Unauthorized);
        o.Events.OnRedirectToAccessDenied = ctx => ApiAwareRedirect(ctx, StatusCodes.Status403Forbidden);
    });

static Task ApiAwareRedirect(RedirectContext<CookieAuthenticationOptions> ctx, int status)
{
    if (ctx.Request.Path.StartsWithSegments("/api"))
    {
        ctx.Response.StatusCode = status;
    }
    else
    {
        ctx.Response.Redirect(ctx.RedirectUri);
    }
    return Task.CompletedTask;
}

if (authOptions.GoogleConfigured)
{
    authentication.AddGoogle(o =>
    {
        o.ClientId = authOptions.Google.ClientId!;
        o.ClientSecret = authOptions.Google.ClientSecret!;
        o.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    });
}

var allowedEmails = new HashSet<string>(authOptions.AllowedEmails.Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => e.Trim()), StringComparer.OrdinalIgnoreCase);

builder.Services.AddAuthorization(o =>
{
    o.AddPolicy(ExplorerPolicies.AllowedUser, p => p
        .RequireAuthenticatedUser()
        .RequireAssertion(ctx =>
        {
            if (localSignInAllowed && ctx.User.HasClaim(ExplorerPolicies.LocalDeveloperClaim, "true"))
            {
                return true;
            }
            // Test accounts and API keys are allowed by being configured.
            if (testIdentitiesAllowed && ctx.User.HasClaim(c => c.Type == ExplorerAuth.ConfiguredIdentityClaim))
            {
                return true;
            }
            var email = ctx.User.FindFirstValue(ClaimTypes.Email);
            return email != null && allowedEmails.Contains(email);
        }));
});

builder.Services.AddRazorPages(o =>
{
    o.Conventions.AuthorizeFolder("/", ExplorerPolicies.AllowedUser);
    o.Conventions.AllowAnonymousToPage("/Login");
    o.Conventions.AllowAnonymousToPage("/AccessDenied");
    o.Conventions.AllowAnonymousToPage("/Error");
    // Antiforgery still applies to browser form posts; see ConditionalAntiforgeryFilter.
    o.Conventions.ConfigureFilter(new IgnoreAntiforgeryTokenAttribute());
    o.Conventions.ConfigureFilter(new ServiceFilterAttribute(typeof(ConditionalAntiforgeryFilter)));
});

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.MapRazorPages();
app.MapExplorerApi();

foreach (var (name, profile) in explorerOptions.Profiles.Where(p => ProfileRegistry.UsesAzureSignIn(p.Value)))
{
    app.Logger.LogWarning("Profile '{Profile}' has no AzureBlob:AccessKey or ConnectionString, so it signs in with your Azure account (az login). To use a key instead, run: dotnet user-secrets set \"Explorer:Profiles:{Profile}:AzureBlob:AccessKey\" \"<key>\"", name, name);
}

if (!testIdentitiesAllowed && (authOptions.UsableTestAccounts.Any() || authOptions.UsableApiKeys.Any()))
{
    app.Logger.LogWarning("Test accounts and API keys are configured but ignored outside Development. Set Authentication:AllowTestIdentitiesOutsideDevelopment to use them here.");
}
foreach (var account in authOptions.TestAccounts.Except(authOptions.UsableTestAccounts))
{
    app.Logger.LogWarning("Test account '{UserName}' is ignored: it needs a user name and a password of at least {Length} characters.", account.UserName, AuthOptions.MinimumPasswordLength);
}
foreach (var key in authOptions.ApiKeys.Except(authOptions.UsableApiKeys))
{
    app.Logger.LogWarning("API key '{Name}' is ignored: it needs a name and a key of at least {Length} characters.", key.Name, AuthOptions.MinimumApiKeyLength);
}
if (!authOptions.GoogleConfigured && !localSignInAllowed && !(testIdentitiesAllowed && (authOptions.UsableTestAccounts.Any() || authOptions.UsableApiKeys.Any())))
{
    app.Logger.LogWarning("No sign-in method is configured, so nobody can sign in. See the Explorer README.");
}

app.Run();

/// <summary>Names shared by the auth setup and the pages.</summary>
public static class ExplorerPolicies
{
    public const string AllowedUser = "AllowedUser";
    public const string LocalDeveloperClaim = "explorer:local-developer";

    /// <summary>True when the request comes from this machine.</summary>
    public static bool IsLocalRequest(HttpContext context)
    {
        var remote = context.Connection.RemoteIpAddress;
        return remote == null || IPAddress.IsLoopback(remote) || remote.Equals(context.Connection.LocalIpAddress);
    }
}

/// <summary>Lets integration tests start the app.</summary>
public partial class Program { }
