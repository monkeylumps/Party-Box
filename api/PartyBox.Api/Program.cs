using PartyBox.Api;
using PartyBox.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// External seams registered as no-op singletons so the app boots end to end.
// The real implementations (yt-dlp search via Ytdlp.NET, Kodi JSON-RPC player)
// replace these in the feature tickets (#4-#9).
builder.Services.AddSingleton<IYouTubeSearch, NoOpYouTubeSearch>();
builder.Services.AddSingleton<IKodiPlayer, NoOpKodiPlayer>();

var app = builder.Build();

// No endpoints yet (ticket #10); the API surface lands with the feature tickets.

app.Run();
