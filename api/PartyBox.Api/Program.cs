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

// Ticket #13: real-time path. SignalR ships with the ASP.NET Core shared
// framework, so no extra package is needed. The coordinator is constructed
// eagerly below so its PlaybackStopped subscription is live from startup;
// the snapshot source stays empty until the queue store lands (ticket #5).
builder.Services.AddSignalR();
builder.Services.AddSingleton<QueueCoordinator>(sp => new QueueCoordinator(
    sp.GetRequiredService<IHubContext<PartyHub>>(),
    sp.GetRequiredService<IKodiPlayer>(),
    () => new QueueSnapshot([], null)));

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

// Ticket #11: queue read side - trivially empty until the in-memory queue
// store lands with ticket #5. The handler returns the QueueSnapshot contract
// directly (serializes camelCase: items/currentItemId); it is a standalone
// method shared by the versioned route and its legacy alias below.
apiV1.MapGet("/queue", GetQueueSnapshot);
app.MapGet("/api/queue", GetQueueSnapshot); // legacy alias (expand phase)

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

static QueueSnapshot GetQueueSnapshot() => new([], null);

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

// Ticket #16: makes the top-level-statements Program class public so
// WebApplicationFactory<Program> in the integration tests can reference it.
public partial class Program { }
