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

    // A 1x1 transparent PNG.
    private static readonly byte[] TinyPng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");

    private void CreateReportTree()
    {
        Directory.CreateDirectory(Path.Combine(_root, "docs", "x", "y", "z"));
        Directory.CreateDirectory(Path.Combine(_root, "img"));
        File.WriteAllText(Path.Combine(_root, "top.txt"), "top");
        File.WriteAllText(Path.Combine(_root, "docs", "guide.pdf"), "%PDF-1.4");
        File.WriteAllText(Path.Combine(_root, "docs", "letter.docx"), "doc");
        File.WriteAllText(Path.Combine(_root, "docs", "x", "y", "z", "deep.json"), "{}");
        File.WriteAllBytes(Path.Combine(_root, "img", "pic.png"), TinyPng);
    }

    private static async Task WaitForReportAsync(HttpClient client, string statusUrl)
    {
        for (var i = 0; i < 100; i++)
        {
            var json = await client.GetStringAsync(statusUrl);
            if (!json.Contains("\"Running\"")) return;
            await Task.Delay(100);
        }
        Assert.Fail("The report did not finish.");
    }

    [Fact]
    public async Task ReportCrawlsEveryLevelAndShowsThumbnailsAndIcons()
    {
        CreateReportTree();
        using var factory = CreateFactory();
        var client = Client(factory);
        await SignInAsLocalDeveloperAsync(client);

        var splash = await client.GetStringAsync("/Report?profile=Test&path=");
        Assert.Contains("Start report", splash);
        Assert.Contains("It only reads", splash);

        var token = await TokenFromAsync(client, "/Report?profile=Test&path=");
        var start = await client.PostAsync("/Report?handler=Start&profile=Test&path=", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        var job = Regex.Match(start.Headers.Location!.ToString(), "job=([0-9a-f]{32})").Groups[1].Value;
        Assert.NotEmpty(job);

        await WaitForReportAsync(client, $"/Report?handler=Status&profile=Test&path=&job={job}");
        var html = await client.GetStringAsync($"/Report?profile=Test&path=&job={job}");

        foreach (var name in new[] { "top.txt", "guide.pdf", "letter.docx", "deep.json", "pic.png" })
        {
            Assert.Contains(name, html);
        }
        Assert.Contains("docs/x/y/z", html);
        Assert.Matches("<span class=\"stat\">5</span><span class=\"muted\">files</span>", html);
        Assert.Matches("<span class=\"stat\">4</span><span class=\"muted\">levels deep</span>", html);
        Assert.Contains("handler=Thumbnail", html);
        Assert.Contains("aria-label=\"PDF file\"", html);
        Assert.Contains("aria-label=\"Word file\"", html);
        Assert.Contains("aria-label=\"Text file\"", html);
        Assert.Contains("aria-label=\"JSON file\"", html);

        var csv = await client.GetStringAsync($"/Report?handler=Csv&profile=Test&path=&job={job}");
        Assert.Contains("docs/x/y/z/deep.json", csv);
    }

    [Fact]
    public async Task ThumbnailsServeOnlyImagesInsideTheProfile()
    {
        CreateReportTree();
        using var factory = CreateFactory();
        var client = Client(factory);
        await SignInAsLocalDeveloperAsync(client);

        var image = await client.GetAsync("/Report?handler=Thumbnail&profile=Test&file=img/pic.png");
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal("image/png", image.Content.Headers.ContentType!.MediaType);
        Assert.Equal(TinyPng, await image.Content.ReadAsByteArrayAsync());
        Assert.Contains("sandbox", image.Headers.GetValues("Content-Security-Policy").Single());

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Report?handler=Thumbnail&profile=Test&file=docs/guide.pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Report?handler=Thumbnail&profile=Test&file=../pic.png")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Report?handler=Thumbnail&profile=Test&file=img/missing.png")).StatusCode);
    }

    [Fact]
    public async Task ReportApiRunsInTheBackgroundAndIsPrivateToItsStarter()
    {
        CreateReportTree();
        using var factory = CreateFactory();
        var agent = Client(factory);
        agent.DefaultRequestHeaders.Add(ApiKeyHeader, ApiKey);

        var start = await agent.PostAsync("/api/Test/report?path=docs", null);
        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
        var id = Regex.Match(await start.Content.ReadAsStringAsync(), "\"id\":\"([0-9a-f]{32})\"").Groups[1].Value;

        await WaitForReportAsync(agent, $"/api/report/{id}");
        var done = await agent.GetStringAsync($"/api/report/{id}");
        Assert.Contains("\"status\":\"Completed\"", done);
        Assert.Contains("deep.json", done);
        Assert.DoesNotContain("top.txt", done); // outside the starting folder

        var someoneElse = Client(factory);
        await SignInAsLocalDeveloperAsync(someoneElse);
        Assert.Equal(HttpStatusCode.NotFound, (await someoneElse.GetAsync($"/api/report/{id}")).StatusCode);
    }

    [Fact]
    public void ReportCsvNeutralizesSpreadsheetFormulas()
    {
        var job = new ReportJob("Test", "", "me");
        job.Add(new ReportEntry("=cmd|calc.txt", "", "=cmd|calc.txt", ".txt", 1, DateTimeOffset.UnixEpoch, 0, 0));
        job.Finish(ReportStatus.Completed);
        var csv = ReportJobStore.ToCsv(job);
        Assert.Contains("'=cmd|calc.txt", csv);
        Assert.DoesNotContain(",=cmd", csv);
    }

    [Fact]
    public async Task AzureProfileWithoutAKeyFailsFastWithTheFix()
    {
        // Regression: with no key, sign-in probed for managed identity and the page spun for minutes with no message.
        using var factory = CreateFactory().WithWebHostBuilder(b => b
            .UseSetting("Explorer:Profiles:NoKey:Provider", "AzureBlob")
            .UseSetting("Explorer:Profiles:NoKey:RootPath", "profiles")
            .UseSetting("Explorer:Profiles:NoKey:AzureBlob:StorageAccountName", "explorertestnokey"));
        var client = Client(factory);
        client.DefaultRequestHeaders.Add(ApiKeyHeader, ApiKey);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var response = await client.GetAsync("/api/NoKey/folder");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(45), $"Took {clock.Elapsed}");
        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains("Explorer:Profiles:NoKey:AzureBlob:AccessKey", await response.Content.ReadAsStringAsync());

        Assert.Contains("No access key: using Azure sign-in", await client.GetStringAsync("/?profile=NoKey"));
    }

    [Fact]
    public async Task DetailsPageShowsImagesButNotOtherFiles()
    {
        CreateReportTree();
        using var factory = CreateFactory();
        var client = Client(factory);
        await SignInAsLocalDeveloperAsync(client);

        var image = await client.GetStringAsync("/Details?profile=Test&path=img&name=pic.png");
        Assert.Contains("class=\"image-preview\"", image);
        Assert.Contains("handler=Thumbnail", image);

        var pdf = await client.GetStringAsync("/Details?profile=Test&path=docs&name=guide.pdf");
        Assert.DoesNotContain("image-preview", pdf);

        // The report's pop-up loads the page without the site layout.
        var modal = await client.GetStringAsync("/Details?profile=Test&path=docs&name=guide.pdf&modal=true");
        Assert.Contains("guide.pdf", modal);
        Assert.DoesNotContain("class=\"topbar\"", modal);
        Assert.DoesNotContain("Back to", modal);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
