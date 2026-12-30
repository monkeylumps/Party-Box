using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using PartyBox.Api;

namespace PartyBox.IntegrationTests;

// Ticket #17 (sub-issue of #2): end-to-end proof of the skeleton's SignalR wiring.
// A real Microsoft.AspNetCore.SignalR.Client connects to the harness app's
// /hubs/party; when FakeKodiPlayer raises PlaybackStopped, QueueCoordinator must
// broadcast QueueUpdated with the current (empty) snapshot.
public class BroadcastTests
{
    [Fact]
    public async Task PlaybackStopped_BroadcastsQueueUpdated_EmptySnapshot()
    {
        await using var factory = new PartyBoxApiFactory();

        // Hub URL comes from the factory's server itself — never a hardcoded
        // port. WebApplicationFactory hosts an in-memory TestServer with no TCP
        // listener, so the client's HTTP is routed through the server's own
        // handler, and long polling is used because there is no socket to
        // upgrade to WebSockets.
        var hubUrl = new Uri(factory.Server.BaseAddress, "hubs/party");
        var received = new TaskCompletionSource<QueueSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var connection = new HubConnectionBuilder()
            .WithUrl(hubUrl, options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
            })
            .Build();

        connection.On<QueueSnapshot>("QueueUpdated", snapshot => received.TrySetResult(snapshot));

        await connection.StartAsync();

        // Simulate Kodi reporting the track ended — the coordinator's only
        // broadcast trigger in the skeleton.
        factory.Kodi.RaisePlaybackStopped(true);

        var snapshot = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(snapshot.Items);
        Assert.Null(snapshot.CurrentItemId);
    }
}