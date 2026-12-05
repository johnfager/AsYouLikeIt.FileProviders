using AsYouLikeIt.FileProviders.Services;

namespace AsYouLikeIt.FileProviders.Explorer.Explorer;

/// <summary>
/// A small JSON API over each profile's <see cref="IFileService"/>, for scripts and AI agents.
/// Authenticate with the API key header (or the browser's sign-in cookie).
/// </summary>
public static class ExplorerApi
{
    public static void MapExplorerApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api").RequireAuthorization(ExplorerPolicies.AllowedUser);

        api.MapGet("/whoami", (HttpContext ctx) => Results.Ok(new
        {
            name = ctx.User.Identity?.Name,
            email = ctx.User.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value,
            authenticationType = ctx.User.Identity?.AuthenticationType
        }));

        api.MapGet("/profiles", (ProfileRegistry profiles) => Results.Ok(profiles.Names.Select(name =>
        {
            var p = profiles.Find(name)!;
            return new { name, provider = p.Provider, rootPath = PathHelper.Combine(p.RootPath), description = p.Description, isDefault = name == profiles.DefaultName };
        })));

        // GET /api/{profile}/folder?path=  -> sub-folders and files with metadata
        api.MapGet("/{profile}/folder", (string profile, string? path, ProfileRegistry profiles, CancellationToken ct) =>
            Run(profiles, profile, path, async (service, p) =>
            {
                var folders = await service.ListSubDirectoriesAsync(p, ct);
                var files = await service.ListFilesWithMetadataAsync(p, ct);
                return Results.Ok(new { path = p, folders, files });
            }));

        // GET /api/{profile}/metadata?path=folder/file.txt
        api.MapGet("/{profile}/metadata", (string profile, string? path, ProfileRegistry profiles, CancellationToken ct) =>
            Run(profiles, profile, path, async (service, p) => Results.Ok(await service.GetFileMetadataAsync(p, ct))));

        // GET /api/{profile}/file?path=folder/file.txt  -> the file's bytes
        api.MapGet("/{profile}/file", (string profile, string? path, ProfileRegistry profiles, CancellationToken ct) =>
            Run(profiles, profile, path, async (service, p) =>
                Results.Stream(await service.GetStreamAsync(p, ct), ContentTypes.FromFileName(p), Path.GetFileName(p))));

        // PUT /api/{profile}/file?path=folder/file.txt  (request body = file content)
        api.MapPut("/{profile}/file", (string profile, string? path, HttpRequest request, ProfileRegistry profiles, CancellationToken ct) =>
            Run(profiles, profile, path, async (service, p) =>
            {
                await service.WriteStreamAsync(p, request.Body, cancellationToken: ct);
                return Results.Ok(await service.GetFileMetadataAsync(p, ct));
            }));

        // DELETE /api/{profile}/file?path=folder/file.txt
        api.MapDelete("/{profile}/file", (string profile, string? path, ProfileRegistry profiles, CancellationToken ct) =>
            Run(profiles, profile, path, async (service, p) =>
            {
                await service.DeleteAsync(p, ct);
                return Results.NoContent();
            }));

        // DELETE /api/{profile}/folder?path=folder
        api.MapDelete("/{profile}/folder", (string profile, string? path, ProfileRegistry profiles, CancellationToken ct) =>
            Run(profiles, profile, path, async (service, p) =>
            {
                await service.DeleteDirectoryAndContentsAsync(p, ct);
                return Results.NoContent();
            }));
    }

    /// <summary>Resolves the profile, keeps the path under the profile's root, and maps library errors to status codes.</summary>
    private static async Task<IResult> Run(ProfileRegistry profiles, string profileName, string? path, Func<IFileService, string, Task<IResult>> action)
    {
        var profile = profiles.Find(profileName);
        if (profile == null)
        {
            return Results.Problem($"No profile named '{profileName}'.", statusCode: StatusCodes.Status404NotFound);
        }

        // Paths are relative to the profile's root, so agents can't wander into other containers or folders.
        var fullPath = PathHelper.Combine(profile.RootPath, path);
        try
        {
            return await action(profiles.Get(profileName), fullPath);
        }
        catch (Exception ex) when (ex.GetType().Name == "DataNotFoundException")
        {
            return Results.Problem(ExplorerPageModel.Describe(ex), statusCode: StatusCodes.Status404NotFound);
        }
        catch (Exception ex) when (ex is Azure.RequestFailedException or AggregateException or HttpRequestException && ExplorerPageModel.IsExpected(ex))
        {
            return Results.Problem(ExplorerPageModel.Describe(ex), statusCode: StatusCodes.Status502BadGateway);
        }
        catch (Exception ex) when (ExplorerPageModel.IsExpected(ex))
        {
            return Results.Problem(ExplorerPageModel.Describe(ex), statusCode: StatusCodes.Status400BadRequest);
        }
    }
}
