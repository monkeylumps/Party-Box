namespace PartyBox.Api.Services;

// No-op stand-ins for the external seams (spec: Testing Decisions — these are the
// only faked boundaries). The real implementations replace these in the feature tickets.
// IYouTubeSearch's no-op was removed with ticket #4, which lands the real
// YtdlpYouTubeSearch (yt-dlp via Ytdlp.NET) implementation.

public sealed class NoOpKodiPlayer : IKodiPlayer
{
    // Never raised by the no-op implementation (ticket #10); the CS0067 suppression
    // is deliberate — the event exists to satisfy IKodiPlayer, not to be used here.
#pragma warning disable CS0067
    public event EventHandler<PlaybackStoppedEventArgs>? PlaybackStopped;
#pragma warning restore CS0067

    public Task PlayAsync(string videoUrl, CancellationToken ct = default) => Task.CompletedTask;

    public Task PauseAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task ResumeAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
}
