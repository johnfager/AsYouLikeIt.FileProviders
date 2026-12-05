using System.Security.Claims;
using AsYouLikeIt.FileProviders.Explorer.Explorer;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace AsYouLikeIt.FileProviders.Explorer.Pages;

public class LoginModel : PageModel
{
    private readonly AuthOptions _auth;
    private readonly IWebHostEnvironment _environment;

    public LoginModel(AuthOptions auth, IWebHostEnvironment environment)
    {
        _auth = auth;
        _environment = environment;
    }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public bool GoogleConfigured => _auth.GoogleConfigured;

    public bool LocalSignInAvailable => _auth.AllowLocalDeveloperSignIn && _environment.IsDevelopment() && ExplorerPolicies.IsLocalRequest(HttpContext);

    public bool HasAllowedEmails => _auth.AllowedEmails.Any(e => !string.IsNullOrWhiteSpace(e));

    public void OnGet() { }

    public IActionResult OnPostGoogle()
    {
        if (!GoogleConfigured) return Page();
        return Challenge(new AuthenticationProperties { RedirectUri = SafeReturnUrl() }, GoogleDefaults.AuthenticationScheme);
    }

    public async Task<IActionResult> OnPostLocalAsync()
    {
        if (!LocalSignInAvailable) return Forbid();
        var identity = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Name, "Local developer"),
            new Claim(ClaimTypes.Email, "developer@localhost"),
            new Claim(ExplorerPolicies.LocalDeveloperClaim, "true")
        }, CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
        return LocalRedirect(SafeReturnUrl());
    }

    public async Task<IActionResult> OnPostLogoutAsync()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToPage("/Login");
    }

    private string SafeReturnUrl() => !string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl) ? ReturnUrl : "/";
}
