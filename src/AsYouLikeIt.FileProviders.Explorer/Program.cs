using System.Net;
using System.Security.Claims;
using AsYouLikeIt.FileProviders.Explorer.Explorer;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Http.Features;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<ExplorerOptions>(builder.Configuration.GetSection(ExplorerOptions.SectionName));
var explorerOptions = builder.Configuration.GetSection(ExplorerOptions.SectionName).Get<ExplorerOptions>() ?? new ExplorerOptions();
var authOptions = builder.Configuration.GetSection(AuthOptions.SectionName).Get<AuthOptions>() ?? new AuthOptions();
var localSignInAllowed = authOptions.AllowLocalDeveloperSignIn && builder.Environment.IsDevelopment();

builder.Services.AddSingleton(authOptions);
builder.Services.AddSingleton<ProfileRegistry>();

// Uploads go through WriteStreamAsync, so allow large bodies.
var maxUploadBytes = (long)explorerOptions.MaxUploadMegabytes * 1024 * 1024;
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = maxUploadBytes);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = maxUploadBytes);

var authentication = builder.Services
    .AddAuthentication(o =>
    {
        o.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        o.DefaultChallengeScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    })
    .AddCookie(o =>
    {
        o.LoginPath = "/Login";
        o.AccessDeniedPath = "/AccessDenied";
        o.Cookie.Name = "explorer.auth";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.ExpireTimeSpan = TimeSpan.FromHours(8);
    });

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

if (!authOptions.GoogleConfigured && !localSignInAllowed)
{
    app.Logger.LogWarning("Google sign-in is not configured and local developer sign-in is off, so nobody can sign in. See the Explorer README.");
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
