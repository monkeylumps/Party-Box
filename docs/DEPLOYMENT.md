# Deployment Notes

Running notes for putting Party Box on the house server. Ticket #9 (deploy to
Windows Server) owns the full procedure; this file records the external
dependencies discovered while implementing the feature tickets.

## YouTube search dependencies (ticket #4)

YouTube search shells out to the [yt-dlp](https://github.com/yt-dlp/yt-dlp)
binary through the Ytdlp.NET wrapper — there is no YouTube Data API, so no API
keys or quotas, but the binary must be present on the server:

1. **yt-dlp binary** — download the standalone `yt-dlp.exe` release
   (<https://github.com/yt-dlp/yt-dlp/releases>) and put it somewhere on the
   server (e.g. `C:\PartyBox\tools\`). Configure its location via:

   ```json
   "YouTube": { "YtdlpPath": "C:\\PartyBox\\tools\\yt-dlp.exe" }
   ```

   (appsettings.json / environment `YouTube__YtdlpPath`). The default is
   `"yt-dlp"`, resolved from `PATH` — fine for a dev machine with yt-dlp
   installed, but prefer an absolute path on a server. Keep yt-dlp updated:
   YouTube changes its extraction regularly and old builds break.

2. **JavaScript runtime (Deno), if extraction requires it** — recent yt-dlp
   builds may require a JS runtime (Deno) to solve YouTube's signature
   challenges. If searches fail with JS-challenge errors, install Deno
   (<https://deno.com>) and ensure `deno` is on the server's `PATH`
   (yt-dlp finds it automatically). Verify with a live search after install.

**Verification after deploy:** with the server running, a successful search is:

```
curl "http://<server>:<port>/api/v1/search?q=daft+punk"
```

expect `200` and a JSON array of results (title, thumbnailUrl, durationSeconds,
channel). A missing/broken yt-dlp answers `502` — that is the endpoint
distinguishing "search upstream failed" from "no results" (`200` + `[]`).