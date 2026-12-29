---
label: ready-for-agent
title: Party Box MVP - LAN music queue controlled by guests, played via Kodi
created: 2026-12-29
source: grilling session 2026-12-29 (Hermes)
---

# Spec: Party Box MVP

## Problem Statement

When Dan hosts people at his house, multiple guests want to control the music, but there is no easy way for them to choose what plays. Today music control means handing around a remote or asking Dan. Dan wants guests to be able to pick music themselves from his house network, with him keeping ultimate control (skip/remove, play/pause) as the admin.

## Solution

A website hosted on Dan's Windows Server, reachable only from the house LAN. Guests open it on their phones, search YouTube from within the site, and add videos to a queue tagged with their name. The queue plays automatically, in order, on Kodi running on Raspberry Pi 4 boxes in the house, output via HDMI to the room's speakers/TV. Playback is ad-free via the SendToKodi Kodi addon (yt-dlp based). A simple admin panel lets Dan (and other admins) skip and remove queued items and pause/play. Everyone sees the current queue and what is playing, updated live.

## User Stories

1. As a guest, I want to open a website on my phone from the house WiFi, so that I can choose music without needing any app or account.
2. As a guest, I want to search YouTube by text from within the website, so that I don't have to leave the site or copy URLs.
3. As a guest, I want to see search results with thumbnail, title, duration and channel, so that I can pick the right video.
4. As a guest, I want to enter my name once (or per action) so that my queued videos are attributed to me.
5. As a guest, I want to add a video to the queue with one tap, so that queuing music is effortless.
6. As a guest, I want to see the current queue with the currently playing item highlighted, so that I know what is playing and what is coming up.
7. As a guest, I want the queue view to update live without refreshing, so that I see new additions and playback changes immediately.
8. As a guest, I want to see who added each queued video, so that attribution is visible.
9. As a guest, I want the music to start playing automatically when I add the first video to an empty queue, so that the party doesn't stall.
10. As a guest, I want videos to advance automatically in queue order, so that no one has to babysit playback.
11. As a guest, I want videos to play without pre-roll or mid-roll advertisements, so that the experience is clean.
12. As a guest, I want to see a friendly "queue is empty - add something!" message when nothing is queued, so that I know the system is ready.
13. As a guest, I want the site to be usable on a small phone screen, so that everyone can participate.
14. As an admin, I want a separate admin area protected by a simple password, so that regular guests cannot misuse controls.
15. As an admin, I want to skip the currently playing video, so that I can move the party along.
16. As an admin, I want to remove any video from the queue, so that I can cut inappropriate or unwanted requests.
17. As an admin, I want to pause and resume playback, so that I can take control when needed.
18. As an admin, I want guests to be unable to pause, resume, skip or remove (add only), so that control stays with admins.
19. As an admin, I want to see who added each queued item, so that I can make informed skip/remove decisions.
20. As an admin, I want failed videos (unavailable, region-blocked, extraction errors) to be skipped automatically and logged, so that playback never stalls on a bad item.
21. As a host, I want the whole system to work with no accounts, no sign-up and no payment, so that setup and use are friction-free.
22. As a host, I want the queue to reset between parties (ephemeral state), so that each event starts fresh.
23. As a host, I want the site accessible only from my local network, so that strangers on the internet cannot touch my music system.
24. As a host, I want playback to continue correctly even if a guest's phone disconnects, so that the party isn't tied to any one device.
25. As a developer/agent, I want the YouTube search and Kodi playback isolated behind interfaces, so that they can be faked in tests and swapped later.
26. As a developer/agent, I want a documented Kodi JSON-RPC contract (play URL, pause, resume, stop, Player.OnStop notification handling), so that the playback integration is testable without a real Pi.
27. As a future maintainer, I want multi-room selection to be a natural extension of the current single-room design, so that adding a second speaker system later is cheap.

## Implementation Decisions

- **Repositories**: two repos. This repo (Party-Box) hosts the backend; the frontend lives in a separate repo. Both are consumed together on the Windows Server.
- **Backend**: latest .NET (10+, or whatever is current at build time) Web API. No ASP.NET Core branding concerns - just current .NET.
- **Frontend**: latest React with TypeScript, served as an SPA.
- **Real-time**: SignalR hub broadcasting queue changes (added, removed, skipped), now-playing changes, and playback state (playing/paused/stopped).
- **YouTube search**: yt-dlp invoked via the Ytdlp.NET NuGet wrapper (search only, e.g. `ytsearch` flat-playlist metadata queries). No YouTube Data API - its free tier (100 searches/day) is too small for a party. No API keys, no quota, no payment.
- **YouTube playback**: Kodi on Raspberry Pi 4 plays via the SendToKodi addon, which uses yt-dlp stream extraction and yields ad-free playback. The backend does NOT stream or download media itself; it only tells Kodi which video to play.
- **Kodi integration**: JSON-RPC over HTTP (default port 8080, configurable per device). Backend sends PlayItem with the YouTube URL to SendToKodi. Kodi's web server/JSON-RPC must be enabled in Kodi settings.
- **Queue advancement**: subscribe to Kodi's `Player.OnStop` notification (with `end: true`) over the JSON-RPC notification channel (or poll `Player.GetProperties`/`Player.GetActivePlayers` as fallback). On natural end, the backend triggers the next queue item. Admin skip uses Player.Stop/PlayNext semantics then queues the next item.
- **Queue model**: in-memory only, no persistence. Server restart clears the queue (acceptable: queue is per-party). Queue is a simple ordered list of items: video id/URL, title, thumbnail, duration, added-by name, added-at timestamp, status (queued/playing/done/failed).
- **Admin auth**: no user accounts anywhere. Admin area gated by a single shared password (configured via app settings). Admin actions: skip, remove, pause, resume. Everyone (including guests) can add to queue and view.
- **Guest identity**: free-text name entered in the UI, attached to queued items. No sessions, no accounts.
- **Failure handling**: if a video fails to play or extract, log it, mark it failed, and auto-advance to the next item.
- **Empty queue**: UI shows an empty-state message; nothing plays.
- **Deployment**: Windows Server (shared with other services), bound to LAN interface, HTTP only (no TLS). Local network access only; no port forwarding.
- **Single room for MVP**: one Kodi endpoint configured. Design the Kodi client and queue to accept an endpoint/target so multi-room is a config addition later, not a redesign.
- **Volume control**: out of software - handled by existing physical remotes on the speakers.

## Testing Decisions

- Good tests exercise external behavior only: given an HTTP request or a SignalR event, what does the system return/broadcast? No testing of private methods, no mocking of the framework.
- **Primary seam**: the backend's HTTP/SignalR API surface. Integration tests spin up the app (e.g. via WebApplicationFactory) and drive real endpoints/hub, asserting responses and broadcast messages.
- **Edge seams (the only fakes)**: `IYouTubeSearch` (stands in for yt-dlp/Ytdlp.NET) and `IKodiPlayer` (stands in for the Kodi JSON-RPC client, including raising simulated `Player.OnStop` events). Everything else runs for real in tests.
- **Queue logic**: tested through the API seam - add/skip/remove/advance behaviors and failure auto-advance are asserted via API responses and SignalR broadcasts, not by poking queue internals.
- **Frontend**: component-level tests for the queue view and search flow against mocked API/SignalR; no e2e browser tests in MVP.
- Prior art: none (greenfield repo). Establish the integration-test harness as the pattern for all future backend tests.
- Manual verification step before build-out: install SendToKodi on a real Pi, confirm ad-free playback of a few music videos and that JSON-RPC play control works from a test script. This de-risks the biggest assumption.

## Out of Scope

- Multi-room / per-room queue selection (single configured Kodi endpoint for MVP; design must not preclude it).
- User accounts, authentication beyond the shared admin password, guest sessions.
- Queue persistence or restoration after server restart.
- Video-on-screen features beyond what Kodi/HDMI already does natively; no in-browser video playback.
- YouTube URL pasting (in-site search only - guests' technical level shouldn't require copying URLs).
- SponsorBlock integration (music videos; revisit later).
- Volume control in software.
- QR codes / onboarding flows for guests.
- Internet exposure, HTTPS, reverse proxy, remote access.
- YouTube Data API integration of any kind.
- Playlist saving, reordering, or sharing between parties.

## Further Notes

- This project doubles as a test of Dan's "software factory" / agent-driven development approach: the spec and tickets should be detailed enough for an agent to implement without further interviews.
- Riskiest assumption (validate first, manually): SendToKodi ad-free playback on the Pis + JSON-RPC control from .NET. Everything else is conventional.
- The official Kodi YouTube addon (with self-supplied Google API keys) is the fallback if SendToKodi proves unreliable; ad-free-ness there depends on API configuration.
- Kodi JSON-RPC notification transport: HTTP POST works for requests; for server-pushed notifications the raw TCP transport (or websocket-style HTTP long-poll via the same endpoint) should be checked during the Pi validation step. Polling `Player.GetActivePlayers` is an acceptable MVP fallback.
- Ytdlp.NET requires yt-dlp (and possibly Deno for recent YouTube extraction) installed on the server; deployment must include these binaries.
