using Microsoft.AspNetCore.SignalR;
using PartyBox.Api.Hubs;

namespace PartyBox.Api.Services;

// Ticket #13: owns the QueueUpdated emit path. Subscribes to the playback seam at
// startup and broadcasts the current queue snapshot to every connected client.
// Feature tickets add further emit triggers (add, skip, playback state changes)
// and wire the real queue store in as the snapshot source (ticket #5).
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

    private void OnPlaybackStopped(object? sender, PlaybackStoppedEventArgs e) =>
        _ = _hubs.Clients.All.SendAsync("QueueUpdated", _snapshotSource());
}
