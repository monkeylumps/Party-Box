using PartyBox.Api;

namespace PartyBox.IntegrationTests;

// Ticket #16: the only faked boundaries (spec: Testing Decisions). Everything
// else in the app runs for real under WebApplicationFactory.

/// <summary>
/// Stand-in for the yt-dlp/Ytdlp.NET search seam. Tests set <see cref="Results"/>
/// before driving the API; every <c>SearchAsync</c> returns a copy of the list
/// so a test can't accidentally mutate the fixture, and records the last query.
/// </summary>
public sealed class FakeYouTubeSearch : IYouTubeSearch
{
    public List<YouTubeSearchResult> Results { get; } = new();

    public string? LastQuery { get; private set; }

    /// <summary>
    /// Ticket #4: when set, SearchAsync throws this instead of returning results —
    /// lets a test drive the endpoint's search-failure path (502) through the
    /// real IYouTubeSearch seam, exactly as a dead yt-dlp binary would.
    /// </summary>
    public Exception? Failure { get; set; }

    public Task<IReadOnlyList<YouTubeSearchResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        LastQuery = query;
        if (Failure is not null) throw Failure;
        return Task.FromResult<IReadOnlyList<YouTubeSearchResult>>(Results.ToList());
    }
}

/// <summary>
/// Stand-in for the Kodi JSON-RPC player seam. Control calls are recorded;
/// <see cref="RaisePlaybackStopped"/> simulates Kodi's Player.OnStop notification
/// (end: true signals natural end-of-track, which drives queue advancement).
/// </summary>
public sealed class FakeKodiPlayer : IKodiPlayer
{
    public List<string> PlayCalls { get; } = new();
    public List<CancellationToken> PauseCalls { get; } = new();
    public List<CancellationToken> ResumeCalls { get; } = new();
    public List<CancellationToken> StopCalls { get; } = new();

    public event EventHandler<PlaybackStoppedEventArgs>? PlaybackStopped;

    /// <summary>Fires PlaybackStopped as if Kodi reported the track ended.</summary>
    public void RaisePlaybackStopped(bool endOfStream) =>
        PlaybackStopped?.Invoke(this, new PlaybackStoppedEventArgs(endOfStream));

    public Task PlayAsync(string videoUrl, CancellationToken ct = default)
    {
        PlayCalls.Add(videoUrl);
        return Task.CompletedTask;
    }

    public Task PauseAsync(CancellationToken ct = default)
    {
        PauseCalls.Add(ct);
        return Task.CompletedTask;
    }

    public Task ResumeAsync(CancellationToken ct = default)
    {
        ResumeCalls.Add(ct);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        StopCalls.Add(ct);
        return Task.CompletedTask;
    }
}