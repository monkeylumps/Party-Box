using Microsoft.AspNetCore.SignalR;
using PartyBox.Api;
using PartyBox.Api.Hubs;
using PartyBox.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// External seams registered as no-op singletons so the app boots end to end.
// The real implementations (yt-dlp search via Ytdlp.NET, Kodi JSON-RPC player)
// replace these in the feature tickets (#4-#9).
builder.Services.AddSingleton<IYouTubeSearch, NoOpYouTubeSearch>();
builder.Services.AddSingleton<IKodiPlayer, NoOpKodiPlayer>();

// Ticket #13: real-time path. SignalR ships with the ASP.NET Core shared
// framework, so no extra package is needed. The coordinator is constructed
// eagerly below so its PlaybackStopped subscription is live from startup;
// the snapshot source stays empty until the queue store lands (ticket #5).
builder.Services.AddSignalR();
builder.Services.AddSingleton<QueueCoordinator>(sp => new QueueCoordinator(
    sp.GetRequiredService<IHubContext<PartyHub>>(),
    sp.GetRequiredService<IKodiPlayer>(),
    () => new QueueSnapshot([], null)));

var app = builder.Build();

// Ticket #11: queue read side - trivially empty until the in-memory queue
// store lands with ticket #5. The handler returns the QueueSnapshot contract
// directly (serializes camelCase: items/currentItemId); it is a standalone
// method so the versioning ticket can re-map it under /api/v1.
app.MapGet("/api/queue", GetQueueSnapshot);

// Ticket #13: connectable hub for the shared queue view.
app.MapHub<PartyHub>("/hubs/party");

// Construct the coordinator now (not on first resolve) so the
// PlaybackStopped subscription exists from startup.
_ = app.Services.GetRequiredService<QueueCoordinator>();

app.Run();

static QueueSnapshot GetQueueSnapshot() => new([], null);
