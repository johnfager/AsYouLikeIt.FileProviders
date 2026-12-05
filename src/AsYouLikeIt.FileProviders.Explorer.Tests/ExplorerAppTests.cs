using System.Net;
using System.Text.RegularExpressions;
using AsYouLikeIt.FileProviders.Explorer.Explorer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace AsYouLikeIt.FileProviders.Explorer.Tests;

public class ExplorerAppTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "explorer-tests-" + Guid.NewGuid().ToString("N"));

    private const string ApiKey = "test-agent-key-0123456789";
    private const string ApiKeyHeader = "X-Explorer-Api-Key";

    private WebApplicationFactory<Program> CreateFactory(bool allowLocalSignIn = true, string environment = "Development", bool google = false) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b => b
            .UseEnvironment(environment)
            .UseSetting("Authentication:TestAccounts:0:UserName", "tester")
            .UseSetting("Authentication:TestAccounts:0:Password", "correct-horse")
            .UseSetting("Authentication:TestAccounts:0:Email", "tester@test.local")
            .UseSetting("Authentication:TestAccounts:1:UserName", "shortpw")
            .UseSetting("Authentication:TestAccounts:1:Password", "short")
            .UseSetting("Authentication:ApiKeys:0:Name", "claude-agent")
            .UseSetting("Authentication:ApiKeys:0:Key", ApiKey)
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

    private static async Task<HttpResponseMessage> PasswordSignInAsync(HttpClient client, string userName, string password)
    {
        var token = await TokenFromAsync(client, "/Login");
        return await client.PostAsync("/Login?handler=Password", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["UserName"] = userName,
            ["Password"] = password
        }));
    }

    [Fact]
    public async Task TestAccountSignsInWithTheConfiguredPassword()
    {
        using var factory = CreateFactory(allowLocalSignIn: false);
        var client = Client(factory);

        var wrong = await PasswordSignInAsync(client, "tester", "wrong-password");
        Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
        Assert.Contains("The user name or password is incorrect.", await wrong.Content.ReadAsStringAsync());

        var right = await PasswordSignInAsync(client, "TESTER", "correct-horse");
        Assert.Equal(HttpStatusCode.Redirect, right.StatusCode);
        Assert.Contains("tester@test.local", await client.GetStringAsync("/?profile=Test"));
    }

    [Fact]
    public async Task TestAccountWithAShortPasswordIsIgnored()
    {
        using var factory = CreateFactory(allowLocalSignIn: false);
        var response = await PasswordSignInAsync(Client(factory), "shortpw", "short");
        Assert.Contains("The user name or password is incorrect.", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TestAccountsAreOffOutsideDevelopment()
    {
        using var factory = CreateFactory(environment: "Production", google: true);
        var client = Client(factory);
        Assert.DoesNotContain("Test account", await client.GetStringAsync("/Login"));

        var request = new HttpRequestMessage(HttpMethod.Get, "/api/whoami");
        request.Headers.Add(ApiKeyHeader, ApiKey);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task ApiKeyHeaderAuthenticatesAgents()
    {
        using var factory = CreateFactory();
        var client = Client(factory);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/whoami")).StatusCode);

        var bad = new HttpRequestMessage(HttpMethod.Get, "/api/whoami");
        bad.Headers.Add(ApiKeyHeader, "not-the-right-key-at-all");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(bad)).StatusCode);

        client.DefaultRequestHeaders.Add(ApiKeyHeader, ApiKey);
        var who = await client.GetStringAsync("/api/whoami");
        Assert.Contains("claude-agent", who);
        Assert.Contains("ApiKey", who);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/?profile=Test")).StatusCode);
    }

    [Fact]
    public async Task ApiReadsWritesAndDeletesFiles()
    {
        using var factory = CreateFactory();
        var client = Client(factory);
        client.DefaultRequestHeaders.Add(ApiKeyHeader, ApiKey);

        var put = await client.PutAsync("/api/Test/file?path=agent/notes.md", new StringContent("# from an agent"));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Contains("\"fileName\":\"notes.md\"", await put.Content.ReadAsStringAsync());

        var folder = await client.GetStringAsync("/api/Test/folder?path=agent");
        Assert.Contains("notes.md", folder);
        Assert.Equal("# from an agent", await client.GetStringAsync("/api/Test/file?path=agent/notes.md"));

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/Test/file?path=agent/notes.md")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/Test/file?path=agent/notes.md")).StatusCode);

        var traversal = await client.PutAsync("/api/Test/file?path=../escape.txt", new StringContent("x"));
        Assert.Equal(HttpStatusCode.BadRequest, traversal.StatusCode);
        Assert.Contains("must not contain", await traversal.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/Nope/folder")).StatusCode);
    }

    [Fact]
    public async Task ApiKeyRequestsCanPostFormsWithoutAntiforgeryButCookiesCannot()
    {
        using var factory = CreateFactory();

        var agent = Client(factory);
        agent.DefaultRequestHeaders.Add(ApiKeyHeader, ApiKey);
        var byAgent = await agent.PostAsync("/?handler=NewFile&profile=Test&path=", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["name"] = "agent-form.txt",
            ["content"] = "ok"
        }));
        Assert.Equal(HttpStatusCode.Redirect, byAgent.StatusCode);
        Assert.True(File.Exists(Path.Combine(_root, "agent-form.txt")));

        var browser = Client(factory);
        await SignInAsLocalDeveloperAsync(browser);
        var byCookie = await browser.PostAsync("/?handler=NewFile&profile=Test&path=", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["name"] = "no-token.txt",
            ["content"] = "x"
        }));
        Assert.Equal(HttpStatusCode.BadRequest, byCookie.StatusCode);
        Assert.False(File.Exists(Path.Combine(_root, "no-token.txt")));
    }

    [Theory]
    [InlineData("Private/notes", "private", false)]
    [InlineData("private/notes", "private", true)]
    [InlineData("private", "private", true)]
    [InlineData("privateer", "private", false)]
    public void IsWithinIsCaseSensitive(string path, string root, bool expected)
    {
        // Regression: a case-insensitive check let "Private/..." count as inside the "private" root on Linux.
        Assert.Equal(expected, PathHelper.IsWithin(path, root));
    }

    [Fact]
    public void AzureProfileWithoutARootIsRefused()
    {
        var options = Options.Create(new ExplorerOptions());
        options.Value.Profiles["Az"] = new ExplorerProfile { Provider = "AzureBlob", RootPath = " " };
        var registry = new ProfileRegistry(options, NullLoggerFactory.Instance, new HostingEnvironment { EnvironmentName = "Development", ContentRootPath = _root });
        var ex = Assert.Throws<InvalidOperationException>(() => registry.Get("Az"));
        Assert.Contains("RootPath", ex.Message);
    }

    [Fact]
    public async Task DeleteConfirmationDoesNotRunFileNamesAsScript()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "it's.txt"), "x");
        using var factory = CreateFactory();
        var client = Client(factory);
        await SignInAsLocalDeveloperAsync(client);

        var html = await client.GetStringAsync("/?profile=Test");
        Assert.Contains("onsubmit=\"return confirm(this.dataset.confirm)\"", html);
        Assert.DoesNotContain("confirm('", html);
    }

    [Fact]
    public async Task EditorKeepsWhitespaceOnlyContent()
    {
        using var factory = CreateFactory();
        var client = Client(factory);
        await SignInAsLocalDeveloperAsync(client);
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "blank.txt"), "x");

        var token = await TokenFromAsync(client, "/Edit?profile=Test&path=&name=blank.txt");
        var save = await client.PostAsync("/Edit?profile=Test&path=&name=blank.txt", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["FileContent"] = "   \n"
        }));
        Assert.Equal(HttpStatusCode.Redirect, save.StatusCode);
        Assert.Equal("   \n", File.ReadAllText(Path.Combine(_root, "blank.txt")));

        token = await TokenFromAsync(client, "/?profile=Test");
        await client.PostAsync("/?handler=NewFile&profile=Test&path=", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["name"] = "spaces.txt",
            ["content"] = "  "
        }));
        Assert.Equal("  ", File.ReadAllText(Path.Combine(_root, "spaces.txt")));
    }

    [Fact]
    public async Task EditorRefusesFilesThatAreNotUtf8()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(Path.Combine(_root, "latin1.txt"), new byte[] { (byte)'c', (byte)'a', (byte)'f', 0xE9 });
        using var factory = CreateFactory();
        var client = Client(factory);
        await SignInAsLocalDeveloperAsync(client);

        var html = await client.GetStringAsync("/Edit?profile=Test&path=&name=latin1.txt");
        Assert.Contains("not valid UTF-8", html);
        Assert.DoesNotContain("<textarea", html);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
