namespace AsYouLikeIt.FileProviders.Explorer.Explorer.Services;

internal static class FileServiceFactoryNames
{
    public static bool IsAzure(string? provider) =>
        string.Equals(provider?.Trim(), FileProviderOptions.AzureBlobProvider, StringComparison.OrdinalIgnoreCase)
        || string.Equals(provider?.Trim(), AsYouLikeIt.FileProviders.Services.AzureBlobFileService.IDENTIFIER, StringComparison.OrdinalIgnoreCase);
}
