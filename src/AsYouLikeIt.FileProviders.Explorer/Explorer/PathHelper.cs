namespace AsYouLikeIt.FileProviders.Explorer.Explorer;

public static class PathHelper
{
    /// <summary>Joins path segments with '/', ignoring empty ones.</summary>
    public static string Combine(params string?[] parts) =>
        string.Join('/', parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Replace('\\', '/').Trim('/')).Where(p => p.Length > 0));

    /// <summary>The folder above <paramref name="path"/>, or null at <paramref name="rootPath"/>.</summary>
    public static string? Parent(string path, string rootPath)
    {
        var normalized = Combine(path);
        if (string.Equals(normalized, Combine(rootPath), StringComparison.Ordinal) || normalized.Length == 0)
        {
            return null;
        }
        var i = normalized.LastIndexOf('/');
        return i < 0 ? string.Empty : normalized[..i];
    }

    /// <summary>
    /// True when <paramref name="path"/> is <paramref name="rootPath"/> or below it. Case-sensitive, because on
    /// Linux "Private" and "private" are different folders, so a case change must not step outside the root.
    /// </summary>
    public static bool IsWithin(string path, string rootPath)
    {
        var p = Combine(path);
        var r = Combine(rootPath);
        return r.Length == 0 || p.Equals(r, StringComparison.Ordinal) || p.StartsWith(r + "/", StringComparison.Ordinal);
    }

    /// <summary>Breadcrumb links from the profile root down to <paramref name="path"/>.</summary>
    public static IEnumerable<(string Name, string Path)> Breadcrumbs(string path, string rootPath)
    {
        var root = Combine(rootPath);
        yield return (root.Length == 0 ? "(root)" : root, root);
        var rest = Combine(path);
        if (rest.Length <= root.Length) yield break;
        var current = root;
        foreach (var segment in rest[(root.Length == 0 ? 0 : root.Length + 1)..].Split('/'))
        {
            current = Combine(current, segment);
            yield return (segment, current);
        }
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.##} GB"
    };
}
