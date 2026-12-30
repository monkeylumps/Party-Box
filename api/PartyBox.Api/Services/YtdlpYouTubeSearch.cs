using ManuHub.Ytdlp.NET;

namespace PartyBox.Api.Services;

// Ticket #4: the real IYouTubeSearch seam — yt-dlp YouTube search via the
// Ytdlp.NET wrapper (spec: "No YouTube Data API - no API keys, no quota").
//
// Mechanism: yt-dlp's built-in `ytsearch<N>:<query>` search URL, probed with
// Ytdlp.NET's GetMetadataAsync, which runs
//   --dump-single-json --simulate --skip-download --flat-playlist --lazy-playlist
// i.e. the flat-playlist metadata query the ticket specifies: one metadata
// entry per result (id, title, duration, channel, thumbnails) without
// extracting each video — fast enough for a party phone UI.
//
// Deployment dependency (ticket #4 AC): the yt-dlp binary must exist on the
// server — "YouTube:YtdlpPath" in appsettings configures its location
// (default "yt-dlp", resolved from PATH). Recent YouTube extraction may also
// require a JavaScript runtime (Deno); see docs/DEPLOYMENT.md.
public sealed class YtdlpYouTubeSearch : IYouTubeSearch
{
    /// <summary>Results returned per search — a phone-friendly page length.</summary>
    private const int ResultCount = 10;

    private readonly Ytdlp _ytdlp;
    private readonly ILogger<YtdlpYouTubeSearch> _logger;

    public YtdlpYouTubeSearch(IConfiguration configuration, ILogger<YtdlpYouTubeSearch> logger)
    {
        _logger = logger;
        var configured = configuration["YouTube:YtdlpPath"];
        // Ytdlp.NET's own default is "yt-dlp" (PATH resolution); keep the same
        // default so an unconfigured server behaves like a bare `yt-dlp` install.
        var ytdlpPath = string.IsNullOrWhiteSpace(configured) ? "yt-dlp" : configured;
        _logger.LogInformation("YouTube search configured with yt-dlp at '{YtdlpPath}'.", ytdlpPath);
        _ytdlp = new Ytdlp(ytdlpPath, new YtdlpNetLogger(logger));
    }

    public async Task<IReadOnlyList<YouTubeSearchResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        var trimmed = query.Trim();

        var metadata = await _ytdlp.GetMetadataAsync($"ytsearch{ResultCount}:{trimmed}", ct);
        if (metadata is null)
        {
            // Ytdlp.NET swallows cancellation internally and also returns null
            // when the probe fails (binary missing, extraction error). Re-check
            // the token first so a cancelled request surfaces as
            // OperationCanceledException — the endpoint aborts it quietly
            // instead of logging an upstream failure and answering 502.
            ct.ThrowIfCancellationRequested();
            throw new InvalidOperationException(
                $"yt-dlp search probe failed for query '{trimmed}' (missing binary or extraction error).");
        }

        var entries = metadata.Entries;
        if (entries is null || entries.Count == 0)
            return Array.Empty<YouTubeSearchResult>();

        return entries
            .Where(e => !string.IsNullOrWhiteSpace(e.Id))
            .Select(ToResult)
            .ToList();
    }

    private static YouTubeSearchResult ToResult(Entry entry)
    {
        // Flat ytsearch entries may carry the channel under either field.
        var channel = !string.IsNullOrWhiteSpace(entry.Channel) ? entry.Channel : entry.Uploader;

        return new(
            // The caller's Where filter guarantees a non-blank Id; the compiler
            // just can't see through it.
            VideoId: entry.Id!,
            Title: entry.Title ?? string.Empty,
            ThumbnailUrl: PickThumbnailUrl(entry.Thumbnails),
            DurationSeconds: entry.Duration is { } duration ? (int)Math.Round(duration) : 0,
            Channel: channel ?? string.Empty);
    }

    // Flat ytsearch entries carry several thumbnail resolutions. Prefer
    // mqdefault (~320x180): legible on a phone, cheap to load; fall back to
    // the widest available so a missing mqdefault never blanks the list.
    private static string? PickThumbnailUrl(List<ThumbnailMetadata>? thumbnails)
    {
        if (thumbnails is null || thumbnails.Count == 0) return null;

        var mqDefault = thumbnails.FirstOrDefault(t => t.Url?.Contains("mqdefault", StringComparison.OrdinalIgnoreCase) == true);
        if (mqDefault is not null) return mqDefault.Url;

        return thumbnails
            .Where(t => !string.IsNullOrWhiteSpace(t.Url))
            .OrderByDescending(t => t.Width ?? 0)
            .Select(t => t.Url)
            .FirstOrDefault();
    }

    /// <summary>
    /// Routes Ytdlp.NET's own logging into the app's ILogger pipeline so
    /// extraction problems are diagnosable alongside everything else.
    /// </summary>
    private sealed class YtdlpNetLogger : ManuHub.Ytdlp.NET.ILogger
    {
        private readonly Microsoft.Extensions.Logging.ILogger _logger;

        public YtdlpNetLogger(Microsoft.Extensions.Logging.ILogger logger) => _logger = logger;

        public void Log(LogType type, string message)
        {
            switch (type)
            {
                case LogType.Error:
                    _logger.LogError("{YtdlpMessage}", message);
                    break;
                case LogType.Warning:
                    _logger.LogWarning("{YtdlpMessage}", message);
                    break;
                case LogType.Information:
                    _logger.LogInformation("{YtdlpMessage}", message);
                    break;
                default:
                    _logger.LogDebug("{YtdlpMessage}", message);
                    break;
            }
        }
    }
}