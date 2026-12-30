namespace PartyBox.Api;

public enum QueueItemStatus { Queued, Playing, Done, Failed }
public enum PlaybackState { Stopped, Playing, Paused }

public record QueueItem(
    Guid Id, string VideoId, string Title, string? ThumbnailUrl,
    int DurationSeconds, string AddedBy, DateTimeOffset AddedAtUtc,
    QueueItemStatus Status);

public record QueueSnapshot(IReadOnlyList<QueueItem> Items, Guid? CurrentItemId);

public record YouTubeSearchResult(
    string VideoId, string Title, string? ThumbnailUrl,
    int DurationSeconds, string Channel);

public interface IYouTubeSearch
{
    Task<IReadOnlyList<YouTubeSearchResult>> SearchAsync(string query, CancellationToken ct = default);
}

public record PlaybackStoppedEventArgs(bool EndOfStream);

public interface IKodiPlayer
{
    Task PlayAsync(string videoUrl, CancellationToken ct = default);
    Task PauseAsync(CancellationToken ct = default);
    Task ResumeAsync(CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);
    event EventHandler<PlaybackStoppedEventArgs>? PlaybackStopped;
}
