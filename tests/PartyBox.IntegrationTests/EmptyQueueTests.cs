using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PartyBox.Api;

namespace PartyBox.IntegrationTests;

// Ticket #16: first integration test on the WebApplicationFactory harness.
// Asserts the versioned empty-queue response over real HTTP and that the
// legacy /api/queue alias stays byte-identical during the expand phase
// (guards the versioning contract removal in a later ticket).
public class EmptyQueueTests
{
    [Fact]
    public async Task GetQueue_ReturnsEmptySnapshot_OnVersionedRoute_AndLegacyAliasMatches()
    {
        await using var factory = new PartyBoxApiFactory();
        var client = factory.CreateClient();

        var versioned = await client.GetAsync("/api/v1/queue");
        var legacy = await client.GetAsync("/api/queue");

        Assert.Equal(HttpStatusCode.OK, versioned.StatusCode);
        Assert.Equal(HttpStatusCode.OK, legacy.StatusCode);

        var versionedJson = await versioned.Content.ReadAsStringAsync();
        var legacyJson = await legacy.Content.ReadAsStringAsync();
        Assert.Equal(versionedJson, legacyJson);

        using var doc = JsonDocument.Parse(versionedJson);
        var root = doc.RootElement;

        Assert.Equal(JsonValueKind.Array, root.GetProperty("items").ValueKind);
        Assert.Equal(0, root.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("currentItemId").ValueKind);
    }

    [Fact]
    public async Task Factory_ResolvesTheFakeSeams_TheAppUses()
    {
        // await using: WebApplicationFactory is IAsyncDisposable (same as the
        // HTTP test above — review normalization for #16).
        await using var factory = new PartyBoxApiFactory();

        // Same instances the app's DI container resolves — proves the factory
        // really replaced the no-op registrations rather than shadowing them.
        Assert.Same(factory.Kodi, factory.Services.GetRequiredService<IKodiPlayer>());
        Assert.Same(factory.Search, factory.Services.GetRequiredService<IYouTubeSearch>());
    }
}