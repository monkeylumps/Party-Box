namespace PartyBox.Api.Services;

// Ticket #34 (breakdown 2/6 of #4): the real IYouTubeSearch seam. Given a query it
// runs a single yt-dlp flat-playlist search probe via Ytdlp.NET — no YouTube Data
// API, no API keys, no quota. Not yet reachable over HTTP; the endpoint wiring is
// work item 3 of #4 (NoOpYouTubeSearch stays registered until then).
public sealed class YtdlpYouTubeSearch : IYouTubeSearch
{
    private const string DefaultYtdlpPath = "yt-dlp";
    private const int ResultCount = 10; // phone-friendly page length

    private readonly ManuHub.Ytdlp.NET.Ytdlp _ytdlp;

    public YtdlpYouTubeSearch(IConfiguration configuration, ILogger<YtdlpYouTubeSearch> logger)
    {
        var ytdlpPath = configuration["YouTube:YtdlpPath"];
        if (string.IsNullOrWhiteSpace(ytdlpPath))
        {
            // Default resolves via PATH. Note: Ytdlp.NET 4.4.0's PATH lookup matches
            // the exact file name, so on Windows the binary must be reachable under
            // this exact name — deployment should set YouTube:YtdlpPath to the full
            // path of yt-dlp.exe (deployment concern, tracked with work item 6).
            ytdlpPath = DefaultYtdlpPath;
        }

        _ytdlp = new ManuHub.Ytdlp.NET.Ytdlp(ytdlpPath, new LibraryLoggerBridge(logger));
    }

    public async Task<IReadOnlyList<YouTubeSearchResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        // yt-dlp's built-in YouTube search — no Data API involved.
        var url = $"ytsearch{ResultCount}:{query.Trim()}";

        // Flat-playlist probe: --dump-single-json --simulate --skip-download
        // --flat-playlist --lazy-playlist — one metadata entry per result, no
        // per-video extraction.
        ManuHub.Ytdlp.NET.Metadata? metadata;
        try
        {
            metadata = await _ytdlp.GetMetadataAsync(url, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidOperationException
                                       or ManuHub.Ytdlp.NET.YtdlpException)
        {
            // Verified against Ytdlp.NET 4.4.0 source: probe failures (non-zero exit,
            // empty output, deserialize errors, cancellation) return null, but
            // binary-resolution failures (yt-dlp not found, empty/corrupt binary,
            // process start failure) THROW from ProcessFactory before the probe runs.
            // Surface every probe failure the same way so work item 3's endpoint can
            // map it to a 502 — re-check the token first so cancellation stays
            // cancellation. (Ticket #34 assumed all probe failures return null; this
            // catch implements the criterion's intent for the throwing cases.)
            ct.ThrowIfCancellationRequested();
            throw new InvalidOperationException(
                $"yt-dlp probe could not run for '{url}': {ex.Message}", ex);
        }

        if (metadata is null)
        {
            // Ytdlp.NET swallows cancellation internally AND returns null on probe
            // failure; re-check the token so cancellation reports as cancellation.
            ct.ThrowIfCancellationRequested();
            throw new InvalidOperationException(
                $"yt-dlp search probe returned no metadata for '{url}'. " +
                "Is the yt-dlp binary installed and reachable (PATH or YouTube:YtdlpPath)?");
        }

        var entries = metadata.Entries;
        if (entries is null or { Count: 0 })
        {
            return Array.Empty<YouTubeSearchResult>();
        }

        var results = new List<YouTubeSearchResult>(entries.Count);
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Id))
            {
                continue; // skip malformed entries rather than fail the whole page
            }

            results.Add(new YouTubeSearchResult(
                VideoId: entry.Id!,
                Title: entry.Title ?? "",
                ThumbnailUrl: PickThumbnailUrl(entry.Thumbnails),
                DurationSeconds: entry.Duration is { } duration ? (int)Math.Round(duration) : 0,
                Channel: FirstNonBlank(entry.Channel, entry.Uploader)));
        }

        return results;
    }

    // mqdefault is 320x180 — legible on a phone, cheap to load; otherwise take the
    // widest known size (unknown widths sort as 0); otherwise no thumbnail.
    private static string? PickThumbnailUrl(List<ManuHub.Ytdlp.NET.ThumbnailMetadata>? thumbnails)
    {
        if (thumbnails is null)
        {
            return null;
        }

        foreach (var thumbnail in thumbnails)
        {
            if (thumbnail.Url is { } url && url.Contains("mqdefault", StringComparison.Ordinal))
            {
                return url;
            }
        }

        var widest = thumbnails
            .Where(t => !string.IsNullOrWhiteSpace(t.Url))
            .OrderByDescending(t => t.Width ?? 0)
            .FirstOrDefault();
        return widest?.Url;
    }

    private static string FirstNonBlank(string? first, string? second) =>
        !string.IsNullOrWhiteSpace(first) ? first
        : !string.IsNullOrWhiteSpace(second) ? second
        : "";

    // Bridges Ytdlp.NET's own logging interface into Microsoft.Extensions.Logging so
    // extraction problems are diagnosable. Both the interface and LogType are fully
    // qualified on purpose: importing ManuHub.Ytdlp.NET would make ILogger ambiguous
    // with Microsoft.Extensions.Logging.ILogger.
    private sealed class LibraryLoggerBridge : ManuHub.Ytdlp.NET.ILogger
    {
        private readonly ILogger _logger;

        public LibraryLoggerBridge(ILogger logger) => _logger = logger;

        public void Log(ManuHub.Ytdlp.NET.LogType type, string message)
        {
            switch (type)
            {
                case ManuHub.Ytdlp.NET.LogType.Error:
                    _logger.LogError("{Message}", message);
                    break;
                case ManuHub.Ytdlp.NET.LogType.Warning:
                    _logger.LogWarning("{Message}", message);
                    break;
                case ManuHub.Ytdlp.NET.LogType.Information:
                    _logger.LogInformation("{Message}", message);
                    break;
                default:
                    _logger.LogDebug("{Message}", message);
                    break;
            }
        }
    }
}
