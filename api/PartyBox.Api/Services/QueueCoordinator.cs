using Microsoft.AspNetCore.SignalR;
using PartyBox.Api.Hubs;

namespace PartyBox.Api.Services;

// Ticket #13: owns the QueueUpdated emit path. Subscribes to the playback seam at
// startup and broadcasts the current queue snapshot to every connected client.
// Ticket #69 (#48 part 2): the emit path is a single public method — the
// playback-stopped handler and endpoint callers share it — and the snapshot
// source is wired to the real QueueStore in Program.cs.
public sealed class QueueCoordinator
{
    private readonly IHubContext<PartyHub> _hubs;
    private readonly Func<QueueSnapshot> _snapshotSource;

    public QueueCoordinator(IHubContext<PartyHub> hubs, IKodiPlayer player, Func<QueueSnapshot> snapshotSource)
    {
        _hubs = hubs;
        _snapshotSource = snapshotSource;
        player.PlaybackStopped += OnPlaybackStopped;
    }

    // Ticket #69: sends "QueueUpdated" with the current snapshot to every
    // connected client. The single emit path: OnPlaybackStopped delegates here
    // instead of calling _hubs.Clients.All directly. Returns a Task so endpoint
    // callers can await it; the playback-stopped handler stays fire-and-forget.
    public Task BroadcastQueueUpdatedAsync(CancellationToken ct = default) =>
        _hubs.Clients.All.SendAsync("QueueUpdated", _snapshotSource(), ct);

    private void OnPlaybackStopped(object? sender, PlaybackStoppedEventArgs e) =>
        _ = BroadcastQueueUpdatedAsync();
}
