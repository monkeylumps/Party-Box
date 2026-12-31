# Party Box — Deployment notes

This file records the external dependencies and verification procedures
discovered while implementing the feature tickets. The full server procedure
(Windows Server install, service setup, firewall, etc.) is owned by ticket #9
(deploy to Windows Server); this file is complementary — it tells whoever puts
Party Box on the house server exactly what YouTube search needs outside the
repo, and how to verify it works after deploying.

## YouTube search dependencies

YouTube search (`GET /api/v1/search`) shells out to the **yt-dlp** binary via
the Ytdlp.NET 4.4.0 NuGet package (see `api/PartyBox.Api`). yt-dlp is not part
of the repo and is not in the publish output — it is a deployment-time external
dependency.

### 1. yt-dlp binary

- Download the standalone Windows release (`yt-dlp.exe`) from
  <https://github.com/yt-dlp/yt-dlp/releases>.
- Place it somewhere stable on the server, e.g. `C:\PartyBox\tools\yt-dlp.exe`.
- No installer needed — it is a single self-contained executable.

### 2. Configuring the binary path — `YouTube:YtdlpPath`

The app resolves yt-dlp through the `YouTube:YtdlpPath` configuration key:

- Default in `api/PartyBox.Api/appsettings.json`:
  `"YouTube": { "YtdlpPath": "yt-dlp" }` — the bare name resolves via `PATH`.
  Note: Ytdlp.NET 4.4.0's PATH lookup matches the exact file name, so on
  Windows the binary must be reachable under exactly that name (`yt-dlp`, not
  `yt-dlp.exe` found some other way).
- Preferred on the server: point the key at the full path of the binary, either
  in appsettings.json:

  ```json
  {
    "YouTube": {
      "YtdlpPath": "C:\\PartyBox\\tools\\yt-dlp.exe"
    }
  }
  ```

  or via the environment variable `YouTube__YtdlpPath` (double underscore):

  ```bat
  setx YouTube__YtdlpPath "C:\PartyBox\tools\yt-dlp.exe"
  ```

  (env overrides apply to new shells/services started after setting it).

### 3. Deno — only if searches fail with JS-challenge errors

Recent yt-dlp builds may require an external JavaScript runtime to solve
YouTube's signature challenges. The Ytdlp.NET "Required Tools" notes
(<https://github.com/manusoft/Ytdlp.NET>) state that yt-dlp needs a JS runtime
such as **deno.exe** (from denoland/deno) for platforms like YouTube.

- If searches fail with JS-challenge / extraction errors, install Deno
  (<https://deno.com>, e.g. `winget install Deno.Deno`) and ensure `deno.exe`
  is on `PATH` for the account running Party Box.
- Verify with a live search after installing (snippet below).

### 4. Keep yt-dlp updated

YouTube changes its extraction regularly and yt-dlp patches follow quickly.
If searches or metadata extraction start failing, replace the binary with the
newest `yt-dlp.exe` release — the `YouTube:YtdlpPath` configuration does not
change. Treat this as routine maintenance on the server.

## Kodi playback configuration

Playback talks to Kodi's JSON-RPC web server on the Raspberry Pi and is
configured through three keys (env overrides use double underscores):

| Key | Env override | Meaning |
| --- | --- | --- |
| `Kodi:Endpoint` | `Kodi__Endpoint` | Base URL of the Pi's Kodi web server, e.g. `http://<pi-host>:8080` |
| `Kodi:Username` | `Kodi__Username` | Web-server username (Basic auth) |
| `Kodi:Password` | `Kodi__Password` | Web-server password (Basic auth) |

`appsettings.json` ships with `"Kodi": { "Endpoint": "" }`. A blank endpoint is
a supported silent-degradation mode: the app starts normally, logs "Kodi
endpoint not configured; playback disabled" at startup, and play commands
complete without contacting Kodi. Never put real credential values in
appsettings.json — they are deployment-host secrets.

The Pi's Kodi web-server username/password are set in the Kodi UI and are
currently stored on the host in the repo-root `.env` file as
`KODI_WEB_USER`/`KODI_WEB_PASS`. .NET does not read `.env` natively, so the
API process must receive them as `Kodi__Username`/`Kodi__Password` environment
variables — either in the service's environment or via a launcher that sources
`.env` first. After setting them, restart the API: the "endpoint not
configured" warning should disappear from the startup log.

## Post-deploy verification

After deploying, run a live search against the server (dev default port is
5095; use whatever port the server deployment binds):

```bat
curl "http://<server>:<port>/api/v1/search?q=daft+punk"
```

Interpreting the response:

| Response | Meaning |
| --- | --- |
| `200` + JSON array of results | Healthy end to end — yt-dlp ran and parsed results. |
| `502` + `{"error":"Search failed; please try again."}` | The app is healthy but its upstream search dependency failed: missing or broken yt-dlp, wrong `YouTube:YtdlpPath`, or a JS-challenge failure (see Deno above). The API log carries the underlying yt-dlp error. |
| `200` + `[]` | Upstream is fine — the search ran and found no results. Rare for a common query; usually a sign the yt-dlp binary is outdated. |

The 502-vs-`[]` distinction comes from the search endpoint (work item 3 of #4):
502 means the endpoint caught a yt-dlp probe failure; `200 []` means the probe
succeeded and returned nothing. Any other status (e.g. `400` for a missing `q`)
indicates an app-level problem rather than a dependency problem.
