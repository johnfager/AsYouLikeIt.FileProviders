using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace AsYouLikeIt.FileProviders.Explorer.Tests;

public class ExplorerAppTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "explorer-tests-" + Guid.NewGuid().ToString("N"));

    private WebApplicationFactory<Program> CreateFactory(bool allowLocalSignIn = true, string environment = "Development", bool google = false) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b => b
            .UseEnvironment(environment)
            .UseSetting("Authentication:Google:ClientId", google ? "test-client-id" : "")
            .UseSetting("Authentication:Google:ClientSecret", google ? "test-client-secret" : "")
            .UseSetting("Authentication:AllowLocalDeveloperSignIn", allowLocalSignIn ? "true" : "false")
            .UseSetting("Explorer:DefaultProfile", "Test")
            .UseSetting("Explorer:Profiles:Test:Provider", "FileSystem")
            .UseSetting("Explorer:Profiles:Test:FileSystem:ContentRootPath", _root));

    private static HttpClient Client(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static async Task<string> TokenFromAsync(HttpClient client, string url)
    {
        var html = await client.GetStringAsync(url);
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"");
        Assert.True(match.Success, "No antiforgery token on " + url);
        return match.Groups[1].Value;
    }

    private static async Task SignInAsLocalDeveloperAsync(HttpClient client)
    {
        var token = await TokenFromAsync(client, "/Login");
        var response = await client.PostAsync("/Login?handler=Local", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    [Fact]
    public async Task AnonymousUsersAreSentToLogin()
    {
        using var factory = CreateFactory();
        var response = await Client(factory).GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Login", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task LocalSignInIsRefusedWhenTurnedOff()
    {
        // Google is configured only so the page has a form (and an antiforgery token) to post with.
        using var factory = CreateFactory(allowLocalSignIn: false, google: true);
        var client = Client(factory);
        var html = await client.GetStringAsync("/Login");
        Assert.DoesNotContain("Continue as local developer", html);
        Assert.Contains("Sign in with Google", html);

        var token = await TokenFromAsync(client, "/Login");
        var response = await client.PostAsync("/Login?handler=Local", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        Assert.NotEqual("/", response.Headers.Location?.OriginalString);

        // Still not signed in.
        var home = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, home.StatusCode);
        Assert.StartsWith("/Login", home.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task LocalSignInIsRefusedOutsideDevelopment()
    {
        using var factory = CreateFactory(environment: "Production");
        var html = await Client(factory).GetStringAsync("/Login");
        Assert.DoesNotContain("Continue as local developer", html);
    }

    [Fact]
    public async Task SignedInDeveloperCanCreateListAndDeleteFiles()
    {
        using var factory = CreateFactory();
        var client = Client(factory);
        await SignInAsLocalDeveloperAsync(client);

        var token = await TokenFromAsync(client, "/?profile=Test");
        var create = await client.PostAsync("/?handler=NewFile&profile=Test&path=", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["name"] = "docs/hello.txt",
            ["content"] = "hi there"
        }));
        Assert.Equal(HttpStatusCode.Redirect, create.StatusCode);
        Assert.Equal("hi there", File.ReadAllText(Path.Combine(_root, "docs", "hello.txt")));

        Assert.Contains("Created docs/hello.txt.", await client.GetStringAsync("/?profile=Test")); // status shown once after redirect
        var listing = await client.GetStringAsync("/?profile=Test&path=docs");
        Assert.Contains("hello.txt", listing);

        token = await TokenFromAsync(client, "/?profile=Test&path=docs");
        await client.PostAsync("/?handler=Delete&profile=Test&path=docs", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["name"] = "hello.txt"
        }));
        Assert.False(File.Exists(Path.Combine(_root, "docs", "hello.txt")));
    }

    [Fact]
    public async Task TraversalIsRefusedWithTheReason()
    {
        using var factory = CreateFactory();
        var client = Client(factory);
        await SignInAsLocalDeveloperAsync(client);

        var token = await TokenFromAsync(client, "/?profile=Test");
        await client.PostAsync("/?handler=NewFile&profile=Test&path=", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["name"] = "../escape.txt",
            ["content"] = "x"
        }));
        var page = await client.GetStringAsync("/?profile=Test");
        Assert.Contains("must not contain", page);
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(_root)!, "escape.txt")));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
