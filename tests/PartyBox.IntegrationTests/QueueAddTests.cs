using System.Net;
using System.Text;
using System.Text.Json;

namespace PartyBox.IntegrationTests;

// Ticket #64 (work item 3/3 of #47): end-to-end proof that a guest's pick
// becomes a queued item through the real WebApplicationFactory harness —
// POST /api/v1/queue → 201 with the created QueueItem, the item shows up on
// GET /api/v1/queue with server-assigned fields (non-empty Guid id,
// addedAtUtc timestamp, string status), the legacy /api/queue alias stays
// byte-identical, insertion order is preserved across adds, and invalid input
// is rejected with a 400 { error } body.
//
// Ticket #70 (#48 part 3) repin: a fresh store's first add auto-starts
// playback, so the POST body and the GET snapshot now report the item as
// "Playing" with currentItemId set to its id — these assertions used to pin
// the pre-auto-start "Queued"/null pair.
//
// No new fakes: QueueStore is real in-memory state, not a faked seam — one
// fresh store per factory instance, running for real inside the app exactly
// as in production (ticket #62/#63 wiring).
public class QueueAddTests
{
    private const string ValidVideoId = "dQw4w9WgXcQ";
    private const string ValidTitle = "Daft Punk - Around the World";
    private const string ValidThumbnailUrl = "https://i.ytimg.com/vi/dQw4w9WgXcQ/mqdefault.jpg";
    private const string ValidAddedBy = "dan";
    // Single source of truth for the fixture duration: the wire JSON default
    // AND the echoed-value assertion, so the two can never drift apart.
    private const string ValidDurationSecondsJson = "222";

    [Fact]
    public async Task Post_ValidBody_Returns_201_With_CreatedItem()
    {
        await using var factory = new PartyBoxApiFactory();
        var client = factory.CreateClient();

        var response = await client.PostAsync("/api/v1/queue", JsonContent(QueueAddJson()));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        // The response body is the created QueueItem itself (no wrapper):
        // every echoed field plus the server-assigned pair.
        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(JsonValueKind.Object, root.ValueKind);

        Assert.Equal(ValidVideoId, root.GetProperty("videoId").GetString());
        Assert.Equal(ValidTitle, root.GetProperty("title").GetString());
        Assert.Equal(ValidThumbnailUrl, root.GetProperty("thumbnailUrl").GetString());
        Assert.Equal(int.Parse(ValidDurationSecondsJson), root.GetProperty("durationSeconds").GetInt32());
        Assert.Equal(ValidAddedBy, root.GetProperty("addedBy").GetString());
        // Ticket #70: the first add on an idle queue auto-starts, so the 201
        // body is the CLAIMED item — status "Playing", not "Queued".
        AssertStringStatus(root, "Playing");
        AssertServerAssignedFields(root);

        // The wire shape is exactly the camelCase QueueItem contract — no
        // extra, no missing properties. EnumerateObject reads property names
        // exactly as written, so the check involves no case assumption
        // (SearchTests pattern).
        var expectedNames = new[]
        {
            "id", "videoId", "title", "thumbnailUrl", "durationSeconds",
            "addedBy", "addedAtUtc", "status",
        };
        var names = root.EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Equal(expectedNames.Length, names.Length);
        foreach (var name in expectedNames)
        {
            Assert.Contains(name, names);
        }
    }

    [Fact]
    public async Task GetQueue_Contains_AddedItem_With_ServerAssignedFields()
    {
        await using var factory = new PartyBoxApiFactory();
        var client = factory.CreateClient();

        // Setup only — the 201 + created-item shape is asserted in
        // Post_ValidBody_Returns_201_With_CreatedItem; here the POST just
        // needs to land in the store.
        await client.PostAsync("/api/v1/queue", JsonContent(QueueAddJson()));

        var response = await client.GetAsync("/api/v1/queue");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal(JsonValueKind.Array, root.GetProperty("items").ValueKind);
        Assert.Equal(1, root.GetProperty("items").GetArrayLength());

        var item = root.GetProperty("items")[0];

        // Ticket #70: the first add auto-started, so currentItemId is no
        // longer null — it equals the added item's id, and the item's status
        // is the string "Playing".
        var currentItemId = root.GetProperty("currentItemId");
        Assert.Equal(JsonValueKind.String, currentItemId.ValueKind);
        Assert.Equal(item.GetProperty("id").GetString(), currentItemId.GetString());

        Assert.Equal(ValidAddedBy, item.GetProperty("addedBy").GetString());
        AssertStringStatus(item, "Playing");
        AssertServerAssignedFields(item);
    }

    [Fact]
    public async Task Legacy_Alias_Returns_Byte_Identical_Snapshot()
    {
        await using var factory = new PartyBoxApiFactory();
        var client = factory.CreateClient();

        // Setup only (status asserted in the POST test above).
        await client.PostAsync("/api/v1/queue", JsonContent(QueueAddJson()));

        var versioned = await client.GetAsync("/api/v1/queue");
        var legacy = await client.GetAsync("/api/queue");

        Assert.Equal(HttpStatusCode.OK, versioned.StatusCode);
        Assert.Equal(HttpStatusCode.OK, legacy.StatusCode);

        var versionedJson = await versioned.Content.ReadAsStringAsync();
        var legacyJson = await legacy.Content.ReadAsStringAsync();
        Assert.Equal(versionedJson, legacyJson);

        // The compared snapshot must actually carry the added item — byte
        // identity between two empty snapshots would prove nothing
        // (EmptyQueueTests pattern, extended to a non-empty queue).
        using var doc = JsonDocument.Parse(versionedJson);
        Assert.Equal(1, doc.RootElement.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Two_Adds_Preserve_Insertion_Order()
    {
        await using var factory = new PartyBoxApiFactory();
        var client = factory.CreateClient();

        // Setup only (status asserted in the POST test above).
        await client.PostAsync("/api/v1/queue",
            JsonContent(QueueAddJson(videoId: ValidVideoId, addedBy: "alice")));
        await client.PostAsync("/api/v1/queue",
            JsonContent(QueueAddJson(videoId: "kXYiU_JCYtU", title: "Daft Punk - Get Lucky", addedBy: "bob")));

        var response = await client.GetAsync("/api/v1/queue");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var items = doc.RootElement.GetProperty("items");
        Assert.Equal(2, items.GetArrayLength());

        // First add stays first: the snapshot preserves insertion order.
        Assert.Equal(ValidVideoId, items[0].GetProperty("videoId").GetString());
        Assert.Equal("alice", items[0].GetProperty("addedBy").GetString());
        Assert.Equal("kXYiU_JCYtU", items[1].GetProperty("videoId").GetString());
        Assert.Equal("bob", items[1].GetProperty("addedBy").GetString());
        // #70 review fix: the second add never auto-starts, so it reports
        // "Queued" on the wire. Restores the wire-level "Queued" coverage
        // the #70 repin moved out of the first-add test, and gives
        // AssertStringStatus's expectedStatus parameter a second consumer.
        AssertStringStatus(items[1], "Queued");
    }

    [Fact]
    public async Task Invalid_Bodies_Return_400_With_Error_And_Queue_Stays_Empty()
    {
        await using var factory = new PartyBoxApiFactory();
        var client = factory.CreateClient();

        // Each body varies exactly one thing from the valid fixture: the
        // field is missing (property omitted), empty, or whitespace-blank —
        // or durationSeconds is negative. Mirrors SearchTests' blank-q guard
        // coverage (empty AND whitespace, not just empty).
        var invalidBodies = new (string Case, string Body)[]
        {
            ("videoId missing", QueueAddJson(videoId: null)),
            ("videoId empty", QueueAddJson(videoId: "")),
            ("videoId blank", QueueAddJson(videoId: "   ")),
            ("title missing", QueueAddJson(title: null)),
            ("title empty", QueueAddJson(title: "")),
            ("title blank", QueueAddJson(title: "   ")),
            ("addedBy missing", QueueAddJson(addedBy: null)),
            ("addedBy empty", QueueAddJson(addedBy: "")),
            ("addedBy blank", QueueAddJson(addedBy: "   ")),
            ("durationSeconds negative", QueueAddJson(durationSeconds: "-1")),
        };

        foreach (var (caseName, body) in invalidBodies)
        {
            var response = await client.PostAsync("/api/v1/queue", JsonContent(body));
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest,
                $"'{caseName}': expected 400, got {(int)response.StatusCode}");

            var json = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
            Assert.True(doc.RootElement.TryGetProperty("error", out var error),
                $"'{caseName}': 400 body must carry an 'error' property");
            Assert.False(string.IsNullOrWhiteSpace(error.GetString()),
                $"'{caseName}': the error property must be a non-empty string");
        }

        // The guard must reject before the store is written: nothing queued.
        var snapshot = await client.GetAsync("/api/v1/queue");
        var snapshotJson = await snapshot.Content.ReadAsStringAsync();
        using var snapDoc = JsonDocument.Parse(snapshotJson);
        Assert.Equal(0, snapDoc.RootElement.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Missing_DurationSeconds_Binds_To_Zero_And_Is_Accepted()
    {
        await using var factory = new PartyBoxApiFactory();
        var client = factory.CreateClient();

        // #47 does NOT list a missing durationSeconds as a 400 case: the
        // request record's non-nullable int binds it to 0 and the add is
        // accepted (AddToQueue comment in Program.cs). Pin it so a future
        // change to a nullable DurationSeconds + 400 cannot slip through.
        var response = await client.PostAsync("/api/v1/queue",
            JsonContent(QueueAddJson(durationSeconds: null)));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(0, doc.RootElement.GetProperty("durationSeconds").GetInt32());
    }

    // Hand-built wire JSON for POST /api/v1/queue: the request body is part of
    // the contract under test, so property names are written exactly as #47
    // defines them (camelCase) instead of delegating to a serializer. A null
    // argument omits the property entirely (the "missing field" cases);
    // durationSeconds is a raw JSON number literal. Fixture values contain no
    // embedded quotes or backslashes, so plain interpolation is safe.
    private static string QueueAddJson(
        string? videoId = ValidVideoId,
        string? title = ValidTitle,
        string? thumbnailUrl = ValidThumbnailUrl,
        string? durationSeconds = ValidDurationSecondsJson,
        string? addedBy = ValidAddedBy)
    {
        var fields = new List<string>();
        if (videoId is not null) fields.Add($"\"videoId\": \"{videoId}\"");
        if (title is not null) fields.Add($"\"title\": \"{title}\"");
        if (thumbnailUrl is not null) fields.Add($"\"thumbnailUrl\": \"{thumbnailUrl}\"");
        if (durationSeconds is not null) fields.Add($"\"durationSeconds\": {durationSeconds}");
        if (addedBy is not null) fields.Add($"\"addedBy\": \"{addedBy}\"");
        return "{" + string.Join(", ", fields) + "}";
    }

    private static StringContent JsonContent(string json) =>
        new(json, Encoding.UTF8, "application/json");

    // #47's contract: status is the STRING on the wire (Program.cs registers
    // a JsonStringEnumConverter for exactly this), never a numeric enum value.
    // Ticket #70 generalised the expected value into a parameter — the first
    // add on an idle queue auto-starts and reports "Playing", later adds
    // report "Queued" — but keeps the string-kind check.
    private static void AssertStringStatus(JsonElement item, string expectedStatus)
    {
        var status = item.GetProperty("status");
        Assert.Equal(JsonValueKind.String, status.ValueKind);
        Assert.Equal(expectedStatus, status.GetString());
    }

    // The server-assigned pair: id is a non-empty Guid, addedAtUtc parses as
    // a timestamp close to now — a client-sent value, a fixed constant, or a
    // default (MinValue) timestamp cannot pass the recency bound.
    private static void AssertServerAssignedFields(JsonElement item)
    {
        var id = item.GetProperty("id");
        Assert.Equal(JsonValueKind.String, id.ValueKind);
        Assert.True(Guid.TryParse(id.GetString(), out var parsedId),
            $"id must parse as a Guid, was '{id.GetString()}'");
        Assert.NotEqual(Guid.Empty, parsedId);

        var addedAtUtc = item.GetProperty("addedAtUtc");
        Assert.Equal(JsonValueKind.String, addedAtUtc.ValueKind);
        Assert.True(DateTimeOffset.TryParse(addedAtUtc.GetString(), out var parsedAddedAtUtc),
            $"addedAtUtc must parse as a timestamp, was '{addedAtUtc.GetString()}'");
        Assert.InRange(parsedAddedAtUtc,
            DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(5));
    }
}