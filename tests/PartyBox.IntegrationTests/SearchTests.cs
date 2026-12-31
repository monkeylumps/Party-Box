using System.Net;
using System.Text.Json;
using PartyBox.Api;

namespace PartyBox.IntegrationTests;

// Ticket #36 (work item 4/6 of #4): the search endpoint's contract through the
// WebApplicationFactory harness, driven entirely through the FakeYouTubeSearch
// seam — success shape, blank-query guard, no-results case, and the upstream
// failure path (502) a dead yt-dlp binary would produce.
public class SearchTests
{
    [Fact]
    public async Task Search_Returns_CamelCase_Results()
    {
        await using var factory = new PartyBoxApiFactory();
        var client = factory.CreateClient();

        factory.Search.Results.Add(new YouTubeSearchResult(
            "dQw4w9WgXcQ", "Daft Punk - Around the World",
            "https://i.ytimg.com/vi/dQw4w9WgXcQ/mqdefault.jpg", 222, "Daft Punk"));
        factory.Search.Results.Add(new YouTubeSearchResult(
            "kXYiU_JCYtU", "Daft Punk - Get Lucky",
            "https://i.ytimg.com/vi/kXYiU_JCYtU/mqdefault.jpg", 360, "Daft Punk"));

        var response = await client.GetAsync("/api/v1/search?q=daft+punk");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Read the raw JSON to prove the wire names are camelCase on every
        // item: EnumerateObject reads property names exactly as written, so
        // the check involves no case-sensitivity assumption.
        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(JsonValueKind.Array, root.ValueKind);
        Assert.Equal(2, root.GetArrayLength());

        var first = root[0];
        Assert.Equal("dQw4w9WgXcQ", first.GetProperty("videoId").GetString());
        Assert.Equal("Daft Punk - Around the World", first.GetProperty("title").GetString());
        Assert.Equal("https://i.ytimg.com/vi/dQw4w9WgXcQ/mqdefault.jpg", first.GetProperty("thumbnailUrl").GetString());
        Assert.Equal(222, first.GetProperty("durationSeconds").GetInt32());
        Assert.Equal("Daft Punk", first.GetProperty("channel").GetString());

        // Every item's wire property names are exactly the camelCase contract.
        var expectedNames = new[] { "videoId", "title", "thumbnailUrl", "durationSeconds", "channel" };
        foreach (var item in root.EnumerateArray())
        {
            var names = item.EnumerateObject().Select(p => p.Name).ToArray();
            Assert.Equal(expectedNames.Length, names.Length);
            foreach (var name in expectedNames)
            {
                Assert.Contains(name, names);
            }
        }

        // The seam saw the query ('+' decodes to a space in the query string).
        Assert.Equal("daft punk", factory.Search.LastQuery);
    }

    [Fact]
    public async Task Blank_Query_Returns_400_Without_Touching_Seam()
    {
        await using var factory = new PartyBoxApiFactory();
        var client = factory.CreateClient();

        var empty = await client.GetAsync("/api/v1/search?q=");
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        // The acceptance criterion names whitespace q explicitly: %20 decodes
        // to a space, which the guard must also reject before the seam.
        var whitespace = await client.GetAsync("/api/v1/search?q=%20");
        Assert.Equal(HttpStatusCode.BadRequest, whitespace.StatusCode);

        var missing = await client.GetAsync("/api/v1/search");
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

        // The guard must reject before the seam is touched.
        Assert.Null(factory.Search.LastQuery);
    }

    [Fact]
    public async Task No_Results_Returns_Empty_Array()
    {
        await using var factory = new PartyBoxApiFactory();
        var client = factory.CreateClient();

        // Results left empty — the "nothing matched" case.
        var response = await client.GetAsync("/api/v1/search?q=zzz+no+such+video");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
        Assert.Equal(0, doc.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task Search_Failure_Returns_502()
    {
        await using var factory = new PartyBoxApiFactory();
        var client = factory.CreateClient();

        // Exactly what a dead/missing yt-dlp binary does: throw from the seam.
        factory.Search.Failure = new InvalidOperationException("missing binary");

        var response = await client.GetAsync("/api/v1/search?q=daft+punk");
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
        Assert.True(doc.RootElement.TryGetProperty("error", out var error),
            "502 body must carry an 'error' property");
        Assert.False(string.IsNullOrWhiteSpace(error.GetString()));
    }
}