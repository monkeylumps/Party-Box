using System.Net;
using System.Text.Json;
using PartyBox.Api;

namespace PartyBox.IntegrationTests;

// Ticket #4: YouTube search end-to-end, driven through the WebApplicationFactory
// harness with the fake IYouTubeSearch seam (spec: Testing Decisions — the fake
// stands in for yt-dlp/Ytdlp.NET; everything else runs for real).
//
// Contract under test (agreed here, enforced by these tests):
//   GET /api/v1/search?q=<query>
//     200 -> JSON array of { videoId, title, thumbnailUrl, durationSeconds, channel }
//     400 -> q missing or whitespace-only (nothing to search for)
//     502 -> the search seam failed (dead yt-dlp binary, extraction error)
public class SearchTests
{
    private static YouTubeSearchResult Sample(string videoId, string title) =>
        new(videoId, title, $"https://i.ytimg.com/vi/{videoId}/mqdefault.jpg", 212, "Some Channel");

    [Fact]
    public async Task Search_ReturnsResults_WithThumbnailTitleDurationAndChannel()
    {
        await using var factory = new PartyBoxApiFactory();
        factory.Search.Results.Add(Sample("dQw4w9WgXcQ", "Never Gonna Give You Up"));
        factory.Search.Results.Add(Sample("9bZkp7q19f0", "Gangnam Style"));
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/search?q=never+gonna+give+up");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // The trimmed query reaches the seam verbatim — the endpoint does not
        // rewrite or truncate what the guest typed.
        Assert.Equal("never gonna give up", factory.Search.LastQuery);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var results = doc.RootElement;
        Assert.Equal(JsonValueKind.Array, results.ValueKind);
        Assert.Equal(2, results.GetArrayLength());

        var first = results[0];
        Assert.Equal("dQw4w9WgXcQ", first.GetProperty("videoId").GetString());
        Assert.Equal("Never Gonna Give You Up", first.GetProperty("title").GetString());
        Assert.Equal("https://i.ytimg.com/vi/dQw4w9WgXcQ/mqdefault.jpg", first.GetProperty("thumbnailUrl").GetString());
        Assert.Equal(212, first.GetProperty("durationSeconds").GetInt32());
        Assert.Equal("Some Channel", first.GetProperty("channel").GetString());
    }

    [Fact]
    public async Task Search_WithoutAQuery_ReturnsBadRequest()
    {
        await using var factory = new PartyBoxApiFactory();
        var client = factory.CreateClient();

        var missing = await client.GetAsync("/api/v1/search");
        var whitespace = await client.GetAsync("/api/v1/search?q=%20%20");

        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, whitespace.StatusCode);
        // Rejected before touching the seam: no yt-dlp process for a blank query.
        Assert.Null(factory.Search.LastQuery);
    }

    [Fact]
    public async Task Search_WithNoMatches_ReturnsEmptyArray()
    {
        await using var factory = new PartyBoxApiFactory();
        // FakeYouTubeSearch.Results is empty by default — YouTube answered,
        // nothing matched. That is a successful empty search, not a failure.
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/search?q=xyzzy+no+such+song");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
        Assert.Equal(0, doc.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task Search_WhenTheSearchSeamFails_ReturnsBadGateway()
    {
        await using var factory = new PartyBoxApiFactory();
        // Simulates the real dependency failing (yt-dlp missing/extraction
        // error): the endpoint must surface a clean 502, not a 500 stack trace
        // and not an empty-but-successful result list.
        factory.Search.Failure = new InvalidOperationException("yt-dlp binary not found");
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/search?q=any+query");

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
    }
}