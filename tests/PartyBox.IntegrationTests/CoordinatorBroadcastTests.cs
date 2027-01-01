using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using PartyBox.Api;
using PartyBox.Api.Services;

namespace PartyBox.IntegrationTests;

// Ticket #69 (#48 part 2): QueueCoordinator's snapshot source must be the real
// QueueStore, and the emit path must be a single public method that both the
// playback-stopped handler and endpoint callers share. Proof: add an item over
// HTTP, then broadcast — the received snapshot carries the added item, not an
// empty list. Same SignalR-over-TestServer client pattern as BroadcastTests
// (long polling through the server's own handler, no hardcoded ports).
public class CoordinatorBroadcastTests
{
    private const string VideoId = "dQw4w9WgXcQ";
    private const string Title = "Daft Punk - Around the World";
    private const string AddedBy = "dan";

    [Fact]
    public async Task BroadcastQueueUpdatedAsync_AfterAdd_CarriesTheAddedItem()
    {
        await using var factory = new PartyBoxApiFactory();
        var client = factory.CreateClient();
        var received = NewReceiver();

        await using var connection = Connect(factory);
        connection.On<QueueSnapshot>("QueueUpdated", snapshot => received.TrySetResult(snapshot));
        await connection.StartAsync();

        // Setup only — the add's 201 shape is asserted in QueueAddTests; here
        // the POST just needs to land in the store the coordinator reads from.
        var addResponse = await client.PostAsync("/api/v1/queue", AddContent());
        Assert.Equal(HttpStatusCode.Created, addResponse.StatusCode);

        // The public emit path: endpoint callers await it directly.
        var coordinator = factory.Services.GetRequiredService<QueueCoordinator>();
        await coordinator.BroadcastQueueUpdatedAsync();

        var snapshot = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // The real QueueStore's content, not the old placeholder's empty list.
        AssertCarriesTheAddedItem(snapshot);
    }

    [Fact]
    public async Task PlaybackStopped_AfterAdd_CarriesTheAddedItem()
    {
        await using var factory = new PartyBoxApiFactory();
        var client = factory.CreateClient();
        var received = NewReceiver();

        await using var connection = Connect(factory);
        connection.On<QueueSnapshot>("QueueUpdated", snapshot => received.TrySetResult(snapshot));
        await connection.StartAsync();

        var addResponse = await client.PostAsync("/api/v1/queue", AddContent());
        Assert.Equal(HttpStatusCode.Created, addResponse.StatusCode);

        // The playback-stopped trigger shares the same emit path as the public
        // method above — it must see the real store too (fire-and-forget: the
        // handler is not async, so we wait on the received snapshot).
        factory.Kodi.RaisePlaybackStopped(true);

        var snapshot = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));

        AssertCarriesTheAddedItem(snapshot);
    }

    // Shared assertion tail (QueueAddTests precedent: extract repeated shapes
    // into private helpers so the two tests can't drift apart): the received
    // snapshot must carry exactly the added item, nothing else.
    private static void AssertCarriesTheAddedItem(QueueSnapshot snapshot)
    {
        var item = Assert.Single(snapshot.Items);
        Assert.Equal(VideoId, item.VideoId);
        Assert.Equal(Title, item.Title);
        Assert.Equal(AddedBy, item.AddedBy);
        // Ticket #70 repin — outside #70's declared write scope, forced by its
        // "full suite green" acceptance criterion: the first add auto-starts,
        // so the added item IS the current item. This pin asserted the
        // pre-auto-start behaviour (#69 landed before auto-start did).
        Assert.Equal(item.Id, snapshot.CurrentItemId);
    }

    // Hand-built wire JSON for POST /api/v1/queue (QueueAddTests pattern): the
    // request body is part of the contract under test, so property names are
    // written exactly as #47 defines them. Fixture values contain no embedded
    // quotes or backslashes, so plain interpolation is safe.
    private static string AddJson() =>
        $"{{\"videoId\": \"{VideoId}\", \"title\": \"{Title}\", \"durationSeconds\": 222, \"addedBy\": \"{AddedBy}\"}}";

    private static StringContent AddContent() =>
        new(AddJson(), Encoding.UTF8, "application/json");

    private static TaskCompletionSource<QueueSnapshot> NewReceiver() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    // BroadcastTests pattern: hub URL from the factory's own server (never a
    // hardcoded port), long polling through the TestServer's handler.
    private static HubConnection Connect(PartyBoxApiFactory factory) =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "hubs/party"), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
            })
            .Build();
}
