using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using AsYouLikeIt.FileProviders.Services;
using Microsoft.Extensions.Options;

namespace AsYouLikeIt.FileProviders.Explorer.Explorer;

/// <summary>One file found by a report.</summary>
public sealed record ReportEntry(
    string FilePath,
    string Folder,
    string FileName,
    string Extension,
    long Size,
    DateTimeOffset LastModified,
    int Depth,
    int MetadataCount);

public enum ReportStatus { Running, Completed, Failed, Cancelled }

/// <summary>A report crawl running in the background, and its results once done.</summary>
public sealed class ReportJob
{
    private readonly ConcurrentQueue<ReportEntry> _found = new();
    private readonly Stopwatch _clock = new();

    internal ReportJob(string profile, string startPath, string owner)
    {
        Profile = profile;
        StartPath = startPath;
        Owner = owner;
        StartedAt = DateTimeOffset.UtcNow;
        _clock.Start();
    }

    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string Profile { get; }
    public string StartPath { get; }
    public string Owner { get; }
    public DateTimeOffset StartedAt { get; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public ReportStatus Status { get; private set; } = ReportStatus.Running;
    public string? Error { get; private set; }
    public int FoldersScanned;
    public int FilesFound;
    public string? CurrentFolder { get; internal set; }
    public bool Truncated { get; internal set; }
    public TimeSpan Elapsed => _clock.Elapsed;

    /// <summary>Files found so far, sorted by path once the job is done.</summary>
    public IReadOnlyList<ReportEntry> Entries { get; private set; } = Array.Empty<ReportEntry>();

    internal CancellationTokenSource Cancellation { get; } = new();

    internal void Add(ReportEntry entry)
    {
        _found.Enqueue(entry);
        Interlocked.Increment(ref FilesFound);
    }

    internal void Finish(ReportStatus status, string? error = null)
    {
        _clock.Stop();
        Entries = _found.OrderBy(e => e.FilePath, StringComparer.OrdinalIgnoreCase).ToList();
        Error = error;
        FinishedAt = DateTimeOffset.UtcNow;
        Status = status;
    }

    public long TotalBytes => Entries.Sum(e => e.Size);
    public int DeepestLevel => Entries.Count == 0 ? 0 : Entries.Max(e => e.Depth);
}

/// <summary>Settings for reports, under Explorer:Report.</summary>
public class ReportOptions
{
    /// <summary>The crawl stops after this many files, so one huge store can't fill memory.</summary>
    public int MaxFiles { get; set; } = 25_000;

    /// <summary>How many folders are listed at the same time.</summary>
    public int Parallelism { get; set; } = 4;

    /// <summary>Images larger than this get an icon instead of a thumbnail.</summary>
    public int MaxThumbnailMegabytes { get; set; } = 8;

    /// <summary>Finished reports are dropped after this long.</summary>
    public int KeepMinutes { get; set; } = 60;
}

/// <summary>Starts report crawls in the background and keeps their results for a while, in memory.</summary>
public class ReportJobStore
{
    private readonly ConcurrentDictionary<string, ReportJob> _jobs = new();
    private readonly ProfileRegistry _profiles;
    private readonly ReportOptions _options;
    private readonly ILogger<ReportJobStore> _logger;
    private readonly CancellationToken _stopping;

    public ReportJobStore(ProfileRegistry profiles, IOptions<ReportOptions> options, ILogger<ReportJobStore> logger, IHostApplicationLifetime lifetime)
    {
        _profiles = profiles;
        _options = options.Value;
        _logger = logger;
        _stopping = lifetime.ApplicationStopping;
    }

    public ReportOptions Options => _options;

    /// <summary>Starts crawling <paramref name="startPath"/> and everything below it. Returns at once.</summary>
    public ReportJob Start(string profile, string startPath, string owner)
    {
        RemoveExpired();
        var service = _profiles.Get(profile);
        var job = new ReportJob(profile, startPath, owner);
        _jobs[job.Id] = job;
        var token = CancellationTokenSource.CreateLinkedTokenSource(job.Cancellation.Token, _stopping).Token;
        _ = Task.Run(() => RunAsync(job, service, token));
        return job;
    }

    /// <summary>The job, if it exists and belongs to <paramref name="owner"/>.</summary>
    public ReportJob? Get(string? id, string owner) =>
        id != null && _jobs.TryGetValue(id, out var job) && job.Owner == owner ? job : null;

    public void Cancel(ReportJob job) => job.Cancellation.Cancel();

    private async Task RunAsync(ReportJob job, IFileService service, CancellationToken token)
    {
        try
        {
            await CrawlAsync(service, job.StartPath, _options, job, token);
            job.Finish(ReportStatus.Completed);
            _logger.LogInformation("Report {Id} on {Profile}/{Path} found {Files} files in {Folders} folders in {Elapsed}", job.Id, job.Profile, job.StartPath, job.FilesFound, job.FoldersScanned, job.Elapsed);
        }
        catch (OperationCanceledException)
        {
            job.Finish(ReportStatus.Cancelled);
        }
        catch (Exception ex) when (ExplorerPageModel.IsExpected(ex))
        {
            _logger.LogWarning(ex, "Report {Id} failed", job.Id);
            job.Finish(ReportStatus.Failed, ExplorerPageModel.Describe(ex, job.Profile));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Report {Id} failed", job.Id);
            job.Finish(ReportStatus.Failed, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Lists every file under <paramref name="startPath"/>, however deep, using only <see cref="IFileService"/> listing calls.
    /// Folders are listed a few at a time; stops at <see cref="ReportOptions.MaxFiles"/>.
    /// </summary>
    internal static async Task CrawlAsync(IFileService service, string startPath, ReportOptions options, ReportJob job, CancellationToken token)
    {
        var start = PathHelper.Combine(startPath);
        var pending = new List<(string Path, int Depth)> { (start, 0) };
        var parallelism = Math.Max(1, options.Parallelism);

        // Breadth-first, one level at a time, with up to `parallelism` folders listed at once.
        while (pending.Count > 0 && !job.Truncated)
        {
            var next = new ConcurrentBag<(string, int)>();
            await Parallel.ForEachAsync(pending, new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = token }, async (folder, ct) =>
            {
                if (job.Truncated) return;
                job.CurrentFolder = folder.Path;
                var files = await service.ListFilesWithMetadataAsync(folder.Path, ct);
                foreach (var f in files)
                {
                    if (Volatile.Read(ref job.FilesFound) >= options.MaxFiles)
                    {
                        job.Truncated = true;
                        return;
                    }
                    var filePath = PathHelper.Combine(folder.Path, f.FileName);
                    job.Add(new ReportEntry(filePath, folder.Path, f.FileName, f.Extension ?? Path.GetExtension(f.FileName),
                        f.Size, f.LastModified, folder.Depth, f.Metadata?.Count ?? 0));
                }
                foreach (var sub in await service.ListSubDirectoriesAsync(folder.Path, ct))
                {
                    next.Add((PathHelper.Combine(folder.Path, sub), folder.Depth + 1));
                }
                Interlocked.Increment(ref job.FoldersScanned);
            });
            pending = next.ToList();
        }
        job.CurrentFolder = null;
    }

    private void RemoveExpired()
    {
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-Math.Max(1, _options.KeepMinutes));
        foreach (var pair in _jobs)
        {
            if (pair.Value.FinishedAt is { } done && done < cutoff)
            {
                _jobs.TryRemove(pair.Key, out _);
            }
        }
    }

    /// <summary>The report as CSV, for opening in a spreadsheet.</summary>
    public static string ToCsv(ReportJob job)
    {
        var sb = new StringBuilder("Path,Folder,FileName,Type,Extension,SizeBytes,LastModifiedUtc,Depth,MetadataCount\r\n");
        foreach (var e in job.Entries)
        {
            sb.Append(Csv(e.FilePath)).Append(',').Append(Csv(e.Folder)).Append(',').Append(Csv(e.FileName)).Append(',')
              .Append(Csv(FileKinds.For(e.Extension).Label)).Append(',').Append(Csv(e.Extension)).Append(',')
              .Append(e.Size.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(',')
              .Append(e.LastModified.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)).Append(',')
              .Append(e.Depth.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(',')
              .Append(e.MetadataCount.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("\r\n");
        }
        return sb.ToString();
    }

    private static string Csv(string? value)
    {
        value ??= string.Empty;
        // A leading =, +, - or @ would run as a formula in a spreadsheet.
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0])) value = "'" + value;
        return value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}

/// <summary>How a file type is shown in a report: an icon label and colour, and whether it gets a thumbnail.</summary>
public sealed record FileKind(string Label, string Color, bool IsImage);

public static class FileKinds
{
    public static readonly FileKind Image = new("Image", "#0f766e", true);
    public static readonly FileKind Pdf = new("PDF", "#d93025", false);
    public static readonly FileKind Word = new("Word", "#2b579a", false);
    public static readonly FileKind Text = new("Text", "#667085", false);
    public static readonly FileKind Json = new("JSON", "#b7791f", false);
    public static readonly FileKind Other = new("File", "#98a2b3", false);

    private static readonly Dictionary<string, FileKind> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = Image, [".jpg"] = Image, [".jpeg"] = Image, [".gif"] = Image, [".webp"] = Image,
        [".bmp"] = Image, [".svg"] = Image, [".ico"] = Image, [".avif"] = Image,
        [".pdf"] = Pdf,
        [".doc"] = Word, [".docx"] = Word, [".rtf"] = Word, [".odt"] = Word,
        [".txt"] = Text, [".md"] = Text, [".log"] = Text, [".csv"] = Text,
        [".json"] = Json,
    };

    public static FileKind For(string? extension)
    {
        if (string.IsNullOrEmpty(extension)) return Other;
        if (!extension.StartsWith('.')) extension = "." + extension;
        return ByExtension.TryGetValue(extension, out var kind) ? kind : Other;
    }

    /// <summary>A small page-shaped SVG icon with a coloured band and the type's short name.</summary>
    public static string IconSvg(string? extension)
    {
        var kind = For(extension);
        var text = System.Net.WebUtility.HtmlEncode(IconText(extension));
        var fontSize = text.Length > 3 ? 7 : 8;
        return $"<svg class=\"file-icon\" width=\"32\" height=\"40\" viewBox=\"0 0 32 40\" role=\"img\" aria-label=\"{System.Net.WebUtility.HtmlEncode(kind.Label)} file\">"
            + "<path d=\"M3 1h18l8 8v28a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V3a2 2 0 0 1 2-2z\" fill=\"#fff\" stroke=\"#c4c9d2\"/>"
            + "<path d=\"M21 1v6a2 2 0 0 0 2 2h6\" fill=\"none\" stroke=\"#c4c9d2\"/>"
            + $"<rect x=\"1\" y=\"21\" width=\"28\" height=\"12\" rx=\"2\" fill=\"{kind.Color}\"/>"
            + $"<text x=\"15\" y=\"30\" text-anchor=\"middle\" font-family=\"system-ui,sans-serif\" font-size=\"{fontSize}\" font-weight=\"700\" fill=\"#fff\">{text}</text></svg>";
    }

    /// <summary>The short text drawn on the icon, such as PDF, DOC, TXT or JSON.</summary>
    public static string IconText(string? extension)
    {
        var kind = For(extension);
        if (kind == Word) return "DOC";
        if (kind == Image) return (extension ?? "").TrimStart('.').ToUpperInvariant() is { Length: > 0 and <= 4 } i ? i : "IMG";
        if (kind == Text) return (extension ?? "").TrimStart('.').ToUpperInvariant() is { Length: > 0 and <= 4 } e ? e : "TXT";
        if (kind == Other) return (extension ?? "").TrimStart('.').ToUpperInvariant() is { Length: > 0 and <= 4 } o ? o : "FILE";
        return kind.Label.ToUpperInvariant();
    }
}
