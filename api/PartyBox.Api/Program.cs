using System.Text.Json.Serialization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.FileProviders;
using PartyBox.Api;
using PartyBox.Api.Hubs;
using PartyBox.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// External seams. Ticket #35: YouTube search now uses the real yt-dlp-backed
// implementation (YtdlpYouTubeSearch, ticket #34). The yt-dlp binary is a
// deployment dependency resolved via YouTube:YtdlpPath (deployment docs arrive
// with work item 6 of #4). Ticket #56: Kodi playback follows the same pattern —
// the real seam (KodiJsonRpcPlayer, ticket #53) is registered here, configured
// from the Kodi:* section (blank endpoint = silent degradation; credentials and
// env overrides documented in docs/DEPLOYMENT.md). NoOpKodiPlayer is no longer
// registered in production; the class stays for the test harness's fake swap.
builder.Services.AddSingleton<IYouTubeSearch, YtdlpYouTubeSearch>();
builder.Services.AddSingleton<IKodiPlayer>(sp => new KodiJsonRpcPlayer(
    sp.GetRequiredService<IConfiguration>(),
    sp.GetRequiredService<ILogger<KodiJsonRpcPlayer>>()));

// Ticket #63 (#47 part 2): the in-memory queue store is the single source of
// truth behind POST /api/v1/queue and the GET snapshot. Registered as a
// singleton so every request shares one store instance (thread-safe via the
// store's own lock). Ticket #69 (#48 part 2): QueueCoordinator's snapshot
// source now reads from this store (see the registration below).
builder.Services.AddSingleton<QueueStore>();

// Ticket #63: serialize enums as strings on the wire. #47's contract requires
// "status": "Queued" (not a numeric enum) on QueueItem. Done via
// ConfigureHttpJsonOptions (not an attribute on the enum) because Contracts.cs
// is off-limits for this ticket. This does not change camelCase property names
// and does not touch the SignalR protocol.
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// Ticket #13: real-time path. SignalR ships with the ASP.NET Core shared
// framework, so no extra package is needed. The coordinator is constructed
// eagerly below so its PlaybackStopped subscription is live from startup;
// ticket #69 (#48 part 2) points its snapshot source at the real QueueStore
// singleton registered above — the same instance the queue endpoints write to.
builder.Services.AddSignalR();
builder.Services.AddSingleton<QueueCoordinator>(sp => new QueueCoordinator(
    sp.GetRequiredService<IHubContext<PartyHub>>(),
    sp.GetRequiredService<IKodiPlayer>(),
    sp.GetRequiredService<QueueStore>().GetSnapshot));

// Ticket #19: Swagger UI for testing the versioned API. AddEndpointsApiExplorer
// lets Swashbuckle discover the minimal-API endpoints (the apiV1 group below);
// AddSwaggerGen generates the OpenAPI document served at /swagger/v1/swagger.json.
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

// Ticket #19: serve the OpenAPI document and the Swagger UI. Registered before
// the SPA static-files/fallback below (ticket #18) so /swagger/* is handled here
// and never swallowed by the SPA fallback. UseSwagger serves the document at
// /swagger/v1/swagger.json; UseSwaggerUI serves /swagger/index.html and redirects
// /swagger to it. Swashbuckle is pinned to 10.3.1 (see csproj) to preserve the
// Microsoft.OpenApi 2.7.5 security pin.
app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "Party Box API v1");
});

// Ticket #12: URL major-version versioning (expand phase of an expand-contract
// move). Current major version is 1: every endpoint is mapped under
// /api/v1/... via the apiV1 group. Future endpoints adopt versioning by
// mapping their handler on apiV1 (e.g. apiV1.MapPost("/queue", AddToQueue));
// a future major version is a new app.MapGroup("/api/v2") with its own
// handlers. Unknown majors (e.g. /api/v2/...) are simply unmapped and 404.
// The unversioned /api/... routes below are legacy aliases bound to the same
// handlers - they stay byte-identical until the later contract ticket removes
// them; do not remove them here.
var apiV1 = app.MapGroup("/api/v1");

// Ticket #11/#63: queue read side. GET returns the store's snapshot (empty on a
// fresh store); POST /api/v1/queue adds an item. Both GET mappings share
// GetQueueSnapshot, so the versioned route and the legacy alias stay
// byte-identical. The POST is versioned ONLY - no legacy /api/queue alias,
// because the alias pattern exists solely for pre-versioning endpoints (#12);
// new endpoints are versioned from the start (same precedent as SearchYouTube).
apiV1.MapGet("/queue", GetQueueSnapshot);
app.MapGet("/api/queue", GetQueueSnapshot); // legacy alias (expand phase)
apiV1.MapPost("/queue", AddToQueue);

// Ticket #35: YouTube search - the real seam (YtdlpYouTubeSearch via yt-dlp).
// Versioned only, NO legacy alias: the /api/... alias pattern exists solely for
// endpoints that predate versioning (#12); new endpoints are versioned from the
// start. Guest-facing: returns the ranked search results as a camelCase array.
apiV1.MapGet("/search", SearchYouTube);

// Ticket #13: connectable hub for the shared queue view.
app.MapHub<PartyHub>("/hubs/party");

// Ticket #18: single-process LAN deployment - serve the built SPA from the
// same port as the API. The fallback endpoint below only fires when no
// API/hub endpoint matched the request, and it additionally 404s unmatched
// /api and /hubs paths instead of serving index.html - that guard (not the
// registration order) is what keeps /api and /hubs from being swallowed.
// The dist location comes from configuration ("Ui:DistPath" in
// appsettings.json), resolved relative to the content root, so nothing is
// hardcoded to a dev checkout path. If the key is missing, malformed, or the
// directory does not exist (e.g. the UI was never built), the API still runs
// without the SPA and a warning is logged.
var configuredDist = app.Configuration["Ui:DistPath"];
string? uiDistPath = null;
if (!string.IsNullOrWhiteSpace(configuredDist))
{
    try
    {
        uiDistPath = Path.IsPathRooted(configuredDist)
            ? configuredDist
            : Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, configuredDist));
    }
    catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
    {
        app.Logger.LogWarning("Ui:DistPath '{ConfiguredDist}' is not a valid path; serving API only.", configuredDist);
    }
}

if (uiDistPath is not null && Directory.Exists(uiDistPath))
{
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(uiDistPath),
    });

    var indexFile = Path.Combine(uiDistPath, "index.html");
    app.MapFallback(async context =>
    {
        var path = context.Request.Path;
        // Keep unmatched /api and /hubs paths out of the SPA fallback: they
        // are API/hub surface, so a miss there is a 404, not index.html.
        // (Segment-boundary match: "/apifoo" does not start with "/api".)
        if (path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs") || !File.Exists(indexFile))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        context.Response.ContentType = "text/html";
        await context.Response.SendFileAsync(indexFile);
    });
}
else
{
    app.Logger.LogWarning("UI dist directory not found at {UiDistPath}; serving API only (run 'npm run build' in ui/ or set Ui:DistPath).", uiDistPath ?? configuredDist);
}

// Construct the coordinator now (not on first resolve) so the
// PlaybackStopped subscription exists from startup.
_ = app.Services.GetRequiredService<QueueCoordinator>();

app.Run();

static QueueSnapshot GetQueueSnapshot(QueueStore store) => store.GetSnapshot();

// Ticket #63 (#47 part 2): guest add-to-queue. Minimal-API parameter binding
// injects the QueueStore singleton and deserializes the camelCase JSON body into
// AddToQueueRequest (declared at the bottom of this file; Contracts.cs must not
// change). Blank/missing videoId, title or addedBy - or a negative
// durationSeconds - is rejected with a 400 { error } body, mirroring the
// blank-q guard in SearchYouTube. A missing durationSeconds binds to 0 and is
// accepted (#47 does not list it as a 400 case). On success the created
// QueueItem is returned as 201; a Location header is not part of the contract.
//
// Ticket #70 (#48 part 3): the first add on an idle queue auto-starts
// playback — ClaimCurrent's success IS the gate, never a GetSnapshot re-check
// (two simultaneous first adds must not both play) — and every state-changing
// add broadcasts exactly one QueueUpdated through the coordinator (the 400
// guard returns before any broadcast). A PlayAsync failure releases the claim
// so the item stays "Queued" (never vanishing or half-starting), logs, and
// returns a 502 { error } body, mirroring SearchYouTube's cancellation + 502
// pattern. Client cancellation is rethrown, not converted into a 502.
static async Task<IResult> AddToQueue(
    QueueStore store, AddToQueueRequest request,
    IKodiPlayer player, QueueCoordinator coordinator,
    ILogger<Program> logger, CancellationToken ct)
{
    if (string.IsNullOrWhiteSpace(request.VideoId)
        || string.IsNullOrWhiteSpace(request.Title)
        || string.IsNullOrWhiteSpace(request.AddedBy)
        || request.DurationSeconds < 0)
    {
        return Results.BadRequest(new { error = "videoId, title and addedBy are required, and durationSeconds must not be negative." });
    }

    var stored = store.Add(
        request.VideoId!,
        request.Title!,
        request.ThumbnailUrl,
        request.DurationSeconds,
        request.AddedBy!);

    // Ticket #70: non-null only when nothing was playing before this add —
    // that null-check is the auto-start gate (ClaimCurrent, #68).
    var claimed = store.ClaimCurrent(stored.Id);

    if (claimed is not null)
    {
        try
        {
            await player.PlayAsync($"https://www.youtube.com/watch?v={stored.VideoId}", ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Client disconnected mid-play: not an error - rethrow quietly,
            // no 502, no error log (SearchYouTube pattern).
            throw;
        }
        catch (Exception ex)
        {
            // Kodi refused to play: hand the claim back so the item returns
            // to "Queued" and currentItemId clears, log, and surface a 502.
            // The add was still state-changing (the item is queued), so this
            // path broadcasts too.
            store.ReleaseCurrent(stored.Id);
            logger.LogError(ex, "Kodi playback failed to start for queue item '{ItemId}' (video '{VideoId}').",
                stored.Id, stored.VideoId);
            await coordinator.BroadcastQueueUpdatedAsync(ct);
            // No Results.BadGateway helper exists and Results.StatusCode takes
            // no body, so the 502 + JSON error body goes through Results.Json.
            return Results.Json(
                new { error = "Playback failed; the item stays in the queue." },
                statusCode: StatusCodes.Status502BadGateway);
        }
    }

    // Ticket #70: exactly one QueueUpdated per state-changing add. The
    // coordinator owns the emit path — no direct _hubs.Clients use here.
    await coordinator.BroadcastQueueUpdatedAsync(ct);

    // The 201 body is the claimed item (status "Playing") when auto-start
    // fired; the plain stored item ("Queued") when the claim was refused.
    return Results.Json(claimed ?? stored, statusCode: StatusCodes.Status201Created);
}

// Ticket #35: standalone handler (same pattern as GetQueueSnapshot); minimal-API
// parameter binding injects IYouTubeSearch, ILogger and the request CancellationToken
// from DI. Blank/missing q is rejected before the seam is touched; a seam failure
// (anything but client cancellation) is logged and surfaced as a 502 so guests can
// tell "upstream broken" apart from "no results".
static async Task<IResult> SearchYouTube(
    string? q, IYouTubeSearch search, ILogger<Program> logger, CancellationToken ct)
{
    if (string.IsNullOrWhiteSpace(q))
    {
        return Results.BadRequest(new { error = "Query parameter 'q' is required." });
    }

    try
    {
        var results = await search.SearchAsync(q, ct);
        return Results.Ok(results); // serializes camelCase via the default JSON options
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested)
    {
        // Client disconnected mid-search: not an error - rethrow quietly, no 502,
        // no error log.
        throw;
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "YouTube search failed for query '{Query}'.", q);
        // No Results.BadGateway helper exists and Results.StatusCode takes no body,
        // so the 502 + JSON error body goes through Results.Json.
        return Results.Json(
            new { error = "Search failed; please try again." },
            statusCode: StatusCodes.Status502BadGateway);
    }
}

// Ticket #63: request binding record for POST /api/v1/queue (declared here,
// next to the Program class, because Contracts.cs is off-limits). Wire JSON is
// camelCase: { videoId, title, thumbnailUrl, durationSeconds, addedBy }.
record AddToQueueRequest(string? VideoId, string? Title, string? ThumbnailUrl, int DurationSeconds, string? AddedBy);

// Ticket #16: makes the top-level-statements Program class public so
// WebApplicationFactory<Program> in the integration tests can reference it.
public partial class Program { }
