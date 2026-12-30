using PartyBox.Api;
using PartyBox.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// External seams registered as no-op singletons so the app boots end to end.
// The real implementations (yt-dlp search via Ytdlp.NET, Kodi JSON-RPC player)
// replace these in the feature tickets (#4-#9).
builder.Services.AddSingleton<IYouTubeSearch, NoOpYouTubeSearch>();
builder.Services.AddSingleton<IKodiPlayer, NoOpKodiPlayer>();

var app = builder.Build();

// Ticket #11: queue read side - trivially empty until the in-memory queue
// store lands with ticket #5. The handler returns the QueueSnapshot contract
// directly (serializes camelCase: items/currentItemId); it is a standalone
// method so the versioning ticket can re-map it under /api/v1.
app.MapGet("/api/queue", GetQueueSnapshot);

app.Run();

static QueueSnapshot GetQueueSnapshot() => new([], null);
