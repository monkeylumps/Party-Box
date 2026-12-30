#!/usr/bin/env bash
#
# Hardware validation wizard for monkeylumps/Party-Box issue #3: SendToKodi
# ad-free playback + JSON-RPC control on a real Raspberry Pi.
#
# Everything above the "STAGES" marker is the wizard library: do not hand-edit
# it. Author the per-step stages below the marker.

set -euo pipefail

# ──────────────────────────────────────────────────────────────────────────
# Wizard library: delightful, consistent UX, identical across every wizard.
# ──────────────────────────────────────────────────────────────────────────

if [[ -t 1 ]] && command -v tput >/dev/null 2>&1 && [[ "$(tput colors 2>/dev/null || echo 0)" -ge 8 ]]; then
  BOLD=$(tput bold || true); DIM=$(tput dim || printf '\033[2m'); RESET=$(tput sgr0 || true)
  BLUE=$(tput setaf 4 || true); GREEN=$(tput setaf 2 || true); YELLOW=$(tput setaf 3 || true)
else
  BOLD=""; DIM=""; RESET=""; BLUE=""; GREEN=""; YELLOW=""
fi

# Author sets this at the top of the stages section.
TOTAL_STAGES=0

_STAGE_INDEX=0
ENV_FILE="${ENV_FILE:-.env}"
WRITTEN_ENV=()    # KEYs written to ENV_FILE this run
WRITTEN_SECRET=() # secret NAMEs set this run
SKIPPED=()        # things we couldn't do (e.g. gh missing)

# _clear wipes the terminal so only the current step is on screen. No-op when
# output isn't a terminal, so piped logs stay readable.
_clear() {
  [[ -t 1 ]] || return 0
  if command -v tput >/dev/null 2>&1 && tput clear 2>/dev/null; then return 0; fi
  printf '\033[2J\033[3J\033[H'
}

# banner "Title" shows the opening frame: what this wizard does.
banner() {
  _clear
  printf '\n%s%s  %s%s\n' "$BOLD" "$BLUE" "$1" "$RESET"
  printf '%s  %s stages%s\n\n' "$DIM" "$TOTAL_STAGES" "$RESET"
  printf '%s  You drive the browser; this wizard tells you exactly what to do and\n' "$DIM"
  printf '  captures the values you copy back. Stop any time with Ctrl-C and re-run\n'
  printf '  later, since it remembers values already saved.%s\n' "$RESET"
  pause "Ready to start?"
}

# stage "Name" clears the screen, then announces a stage and shows progress.
# Clearing keeps only the current step on screen.
stage() {
  _clear
  _STAGE_INDEX=$((_STAGE_INDEX + 1))
  printf '\n%s%s▸ Stage %s/%s · %s%s\n' \
    "$BOLD" "$BLUE" "$_STAGE_INDEX" "$TOTAL_STAGES" "$1" "$RESET"
}

# say "..." prints a plain instruction line.
say()  { printf '  %s\n' "$1"; }
# step "..." is a numbered-feeling action the human takes in the browser.
step() { printf '  %s•%s %s\n' "$BLUE" "$RESET" "$1"; }
note() { printf '  %s%s%s\n' "$DIM" "$1" "$RESET"; }
warn() { printf '  %s⚠ %s%s\n' "$YELLOW" "$1" "$RESET"; }

# open_url URL opens it in the human's browser, cross-platform incl. WSL.
open_url() {
  local url="$1"
  printf '  %s↗ opening%s %s\n' "$GREEN" "$RESET" "$url"
  { if   command -v wslview     >/dev/null 2>&1; then wslview "$url"
    elif command -v explorer.exe >/dev/null 2>&1; then explorer.exe "$url"
    elif command -v xdg-open    >/dev/null 2>&1; then xdg-open "$url"
    elif command -v open        >/dev/null 2>&1; then open "$url"
    else false; fi
  } >/dev/null 2>&1 || warn "couldn't open a browser, so visit it manually: $url"
}

# pause "msg" waits for the human to confirm they've done the manual part.
pause() {
  printf '  %s%s%s ' "$DIM" "${1:-Press Enter to continue}" "$RESET"
  read -r _ || true
}

# confirm "question" is a y/N gate; returns success on yes.
confirm() {
  local reply=""
  printf '  %s? %s [y/N] ' "$YELLOW" "$1"
  read -r reply || true
  [[ "$reply" =~ ^[Yy] ]]
}

# _existing KEY: current value of KEY in ENV_FILE, if any, with write_env's single
# quotes or a plain dotenv double-quoted value undone. Returns 1 when KEY isn't
# saved, and 2 when it's saved but can't be decoded, so the caller asks again.
_existing() {
  [[ -f "$ENV_FILE" ]] || return 1
  local line value sq="'\\''"; line=$(grep -E "^${1}=" "$ENV_FILE" | tail -n1) || return 1
  value="${line#*=}"
  if [[ "$value" == \'*\' ]]; then value="${value:1:${#value}-2}"; value="${value//"$sq"/\'}"
  elif [[ "$value" == \"*\" ]]; then
    value="${value:1:${#value}-2}"
    [[ "$value" == *[\\\$\"]* ]] && return 2   # escapes, $ or ": can't decode safely; ask again
  fi
  printf '%s' "$value"
}

# ask KEY "Prompt" reads a value into $KEY. Offers the existing .env value as
# a default on re-runs (Enter keeps it). Visible input (non-secret), edited
# with Readline. Fails at EOF with no input. A saved value it can't decode must
# be typed again: a bare Enter re-prompts.
ask() {
  local key="$1" prompt="$2" current input s=$'\001' e=$'\002' p rc=0 existing_rc=0
  current=$(_existing "$key") || existing_rc=$?
  # Readline needs the colour codes wrapped in \001..\002 to place the cursor.
  p="  $s$BOLD$e$prompt$s$RESET$e "
  [[ -n "$current" ]] && p+="$s$DIM$e[Enter keeps current]$s$RESET$e "
  while :; do
    input=""
    read -e -r -p "$p" input || rc=1
    (( existing_rc == 2 && !rc )) && [[ -z "$input" ]] || break
    warn "couldn't read the saved $key in $ENV_FILE, so enter it again"
  done
  if (( rc )) && [[ -z "$input" ]]; then return 1; fi
  [[ -z "$input" && -n "$current" ]] && input="$current"
  printf -v "$key" '%s' "$input"
}

# ask_secret KEY "Prompt" is like ask, but input is hidden.
ask_secret() {
  local key="$1" prompt="$2" current input rc=0 existing_rc=0
  current=$(_existing "$key") || existing_rc=$?
  while :; do
    if [[ -n "$current" ]]; then
      printf '  %s%s%s %s[Enter keeps current]%s ' "$BOLD" "$prompt" "$RESET" "$DIM" "$RESET"
    else
      printf '  %s%s%s ' "$BOLD" "$prompt" "$RESET"
    fi
    input=""
    read -rs input || rc=1
    printf '\n'
    (( existing_rc == 2 && !rc )) && [[ -z "$input" ]] || break
    warn "couldn't read the saved $key in $ENV_FILE, so enter it again"
  done
  if (( rc )) && [[ -z "$input" ]]; then return 1; fi
  [[ -z "$input" && -n "$current" ]] && input="$current"
  printf -v "$key" '%s' "$input"
}

# write_env KEY VALUE upserts KEY='VALUE' into ENV_FILE (replaces any existing
# line) and sets $KEY. Idempotent. Creates ENV_FILE at mode 0600; writes through
# a symlink and keeps an existing file's mode.
write_env() {
  local key="$1" value="$2" tmp sq="'\\''"
  [[ -e "$ENV_FILE" ]] || (umask 077 && : > "$ENV_FILE")
  tmp=$(mktemp)
  grep -vE "^${key}=" "$ENV_FILE" > "$tmp" || true
  printf "%s='%s'\n" "$key" "${value//\'/$sq}" >> "$tmp"
  cat "$tmp" > "$ENV_FILE"
  rm -f "$tmp"
  printf -v "$key" '%s' "$value"
  WRITTEN_ENV+=("$key")
  printf '  %s✓ wrote%s %s → %s\n' "$GREEN" "$RESET" "$key" "$ENV_FILE"
}

# set_secret NAME VALUE sets a GitHub Actions repo secret via gh. Falls back
# to a warning (and records it) if gh is unavailable or unauthenticated.
set_secret() {
  local name="$1" value="$2"
  if command -v gh >/dev/null 2>&1 && gh auth status >/dev/null 2>&1; then
    if printf '%s' "$value" | gh secret set "$name" >/dev/null 2>&1; then
      WRITTEN_SECRET+=("$name")
      printf '  %s✓ set%s GitHub secret %s\n' "$GREEN" "$RESET" "$name"
      return
    fi
  fi
  SKIPPED+=("GitHub secret $name (set it manually: gh secret set $name)")
  warn "skipped GitHub secret $name: gh not ready; set it later"
}

# set_var NAME VALUE sets a GitHub Actions repo variable (non-secret).
set_var() {
  local name="$1" value="$2"
  if command -v gh >/dev/null 2>&1 && gh auth status >/dev/null 2>&1; then
    if gh variable set "$name" --body "$value" >/dev/null 2>&1; then
      printf '  %s✓ set%s GitHub variable %s\n' "$GREEN" "$RESET" "$name"
      return
    fi
  fi
  SKIPPED+=("GitHub variable $name")
  warn "skipped GitHub variable $name, gh not ready; set it later"
}

# finish clears, then shows a closing summary of everything configured.
finish() {
  _clear
  printf '\n%s%s  ✓ Setup complete%s\n' "$BOLD" "$GREEN" "$RESET"
  (( ${#WRITTEN_ENV[@]} ))    && note "wrote ${#WRITTEN_ENV[@]} value(s) to $ENV_FILE: ${WRITTEN_ENV[*]}"
  (( ${#WRITTEN_SECRET[@]} )) && note "set ${#WRITTEN_SECRET[@]} GitHub secret(s): ${WRITTEN_SECRET[*]}"
  if (( ${#SKIPPED[@]} )); then
    printf '\n'; warn "still to do by hand:"
    for s in "${SKIPPED[@]}"; do note "  - $s"; done
  fi
  printf '\n'
}

# ──────────────────────────────────────────────────────────────────────────
# STAGES: author this section. One stage() per step the human takes.
# Replace the example below. Set TOTAL_STAGES to match the stages you write.
# Keep every stage inside run_wizard and the last line as is: bash then parses
# the whole file before the first prompt, so an edit mid-run can't break it.
# ──────────────────────────────────────────────────────────────────────────

run_wizard() {

TOTAL_STAGES=7

banner "Party Box hardware validation (issue #3)"

say "This validates the riskiest assumptions before we build the Kodi integration:"
say "  1. SendToKodi plays YouTube music videos with no pre-roll or mid-roll ads"
say "  2. JSON-RPC can play, pause, resume and stop playback"
say "  3. Player.OnStop arrives over a known transport (or polling is the confirmed fallback)"
note ""
note "You'll need: the Pi powered on and on the same LAN, SSH reachable from this PC,"
note "and the Kodi UI visible on the TV. This wizard runs here and talks to the Pi"
note "over SSH; you do the Kodi UI steps on the TV."

# ── Stage 1: connect to the Pi ───────────────────────────────────────────────
stage "Connect to the Raspberry Pi"
ask PI_HOST "Pi hostname or IP (e.g. partybox.local or 192.168.1.50):" || true
while :; do
  if [[ -n "$PI_HOST" ]]; then break; fi
  ask PI_HOST "Pi hostname or IP (e.g. partybox.local or 192.168.1.50):" || true
done
ask PI_USER "SSH username [pi]:"
PI_USER="${PI_USER:-pi}"
pi_ssh() { ssh "${PI_USER}@${PI_HOST}" "$@"; }
if ! pi_ssh "echo connected" >/dev/null; then
  warn "SSH connection failed. Check:"
  note "  - the Pi is powered on and on the same network as this PC"
  note "  - SSH is enabled: sudo raspi-config > Interface Options > SSH"
  note "  - the hostname/IP and username are correct"
  exit 1
fi
say "SSH connection works."
note "Tip: run 'ssh-copy-id ${PI_USER}@${PI_HOST}' once so later steps don't ask for a password."
write_env PI_HOST "$PI_HOST"
write_env PI_USER "$PI_USER"

# ── Stage 2: Kodi installed, version 20+ ─────────────────────────────────────
stage "Kodi installed (and version 20+)"
say "SendToKodi requires Kodi 20 (Nexus) or newer."
if pi_ssh "command -v kodi" >/dev/null 2>&1; then
  say "Kodi binary found on the Pi."
else
  warn "Kodi does not appear to be installed on the Pi."
  note ""
  note "Install it one of two ways:"
  note "  A) Raspberry Pi OS (if the Pi already runs it):"
  note "       sudo apt update && sudo apt install -y kodi"
  note "  B) LibreELEC (dedicated Kodi OS, often smoother for playback):"
  note "       https://libreelec.tv > Downloads > Raspberry Pi 4, flash the image"
  note "       to an SD card or USB drive with Raspberry Pi Imager or balenaEtcher,"
  note "       boot the Pi from it, and complete the first-run setup."
  note ""
  pause "Once Kodi is installed and has run at least once, press Enter to re-check"
  if ! pi_ssh "command -v kodi" >/dev/null 2>&1; then
    warn "Still no Kodi found. Install it, then re-run this wizard."
    exit 1
  fi
fi
KODI_VERSION=$(pi_ssh "kodi --version 2>/dev/null | grep -oE '[0-9]+\.[0-9]+' | head -n1" || true)
if [[ -z "$KODI_VERSION" ]]; then
  say "Could not read the version over SSH. The version shows on Kodi's startup splash"
  note "screen; note it down and continue."
  KODI_VERSION=""
  while :; do
    ask KODI_VERSION "Enter the Kodi version you see (e.g. 20.5):" || true
    if [[ -n "$KODI_VERSION" ]]; then break; fi
    warn "please enter the version"
  done
else
  say "Kodi version: $KODI_VERSION"
fi
KODI_MAJOR="${KODI_VERSION%%.*}"
if [[ "$KODI_MAJOR" =~ ^[0-9]+$ ]] && (( KODI_MAJOR < 20 )); then
  warn "Kodi $KODI_VERSION is older than 20, so SendToKodi will not work. Update Kodi first."
  exit 1
fi
write_env KODI_VERSION "$KODI_VERSION"

# ── Stage 3: enable JSON-RPC ─────────────────────────────────────────────────
stage "Enable Kodi's JSON-RPC web server"
say "Kodi ships with remote control switched OFF. On the TV, enable it:"
note ""
step "Settings (gear icon) > Services > Control"
step "Under 'Web server': turn ON 'Allow remote control via HTTP'"
step "Leave the port at 8080 unless you already changed it"
step "(Optional, recommended) turn ON 'Require authentication' and set a user/password"
step "Also turn ON 'Allow remote control from applications on this system'"
note "(if the Party Box backend will run on a DIFFERENT machine, also turn ON"
note " 'Allow remote control from applications on other systems' — LAN only.)"
note ""
note "The web server (port 8080) carries the control commands this wizard sends; the last"
note "setting opens the notification port (9090) we test in stage 7. Never expose these"
note "ports to the internet, only your LAN."
if ! pi_ssh "command -v curl" >/dev/null 2>&1; then
  warn "curl is missing on the Pi. RPi OS: 'sudo apt install -y curl'; LibreELEC: 'installpkg curl'."
  pause "Install curl, then press Enter to re-check"
  if ! pi_ssh "command -v curl" >/dev/null 2>&1; then
    warn "Still no curl. Install it, then re-run this wizard."
    exit 1
  fi
fi
ask KODI_PORT "Kodi web server port [8080]:"
KODI_PORT="${KODI_PORT:-8080}"
KODI_WEB_USER=""
KODI_WEB_PASS=""
if confirm "Did you set a username/password for the web server?"; then
  ask KODI_WEB_USER "Web server username:"
  ask_secret KODI_WEB_PASS "Web server password:"
fi
write_env KODI_PORT "$KODI_PORT"
if [[ -n "$KODI_WEB_USER" ]]; then
  write_env KODI_WEB_USER "$KODI_WEB_USER"
  write_env KODI_WEB_PASS "$KODI_WEB_PASS"
fi
KODI_RPC="http://localhost:${KODI_PORT}/jsonrpc"
rpc() {
  local payload="$1"
  if [[ -n "$KODI_WEB_USER" ]]; then
    pi_ssh "curl -s -X POST '${KODI_RPC}' -u '${KODI_WEB_USER}:${KODI_WEB_PASS}' -H 'Content-Type: application/json' -d '${payload}'"
  else
    pi_ssh "curl -s -X POST '${KODI_RPC}' -H 'Content-Type: application/json' -d '${payload}'"
  fi
}
say "Testing the JSON-RPC endpoint..."
PROPS=$(rpc '{"jsonrpc":"2.0","method":"Application.GetProperties","params":{"properties":["name","version"]},"id":1}' || true)
if [[ "$PROPS" == *'"result"'* ]]; then
  say "JSON-RPC works. Kodi reports: $PROPS"
else
  warn "No JSON-RPC response. Check:"
  note "  - 'Allow remote control via HTTP' is ON and the port is right"
  note "  - the Pi's firewall allows the port (sudo ufw allow ${KODI_PORT}/tcp, or disable ufw)"
  exit 1
fi

# ── Stage 4: install SendToKodi ──────────────────────────────────────────────
stage "Install the SendToKodi add-on"
say "SendToKodi is NOT in the official Kodi add-on repository."
say "Install it from its own repository so Kodi can keep it up to date."
note ""
note "Add-on source repo : https://github.com/firsttris/plugin.video.sendtokodi"
note "Install docs       : https://firsttris.github.io/plugin.video.sendtokodi/installation.html"
note "Repository ZIP     : https://github.com/firsttris/repository.sendtokodi/raw/refs/heads/master/repository.sendtokodi-1.0.0.zip"
note "As a file source   : https://firsttris.github.io/plugin.video.sendtokodi/repo/"
note ""
open_url "https://firsttris.github.io/plugin.video.sendtokodi/installation.html"
step "On the TV: Settings > System > Add-ons, turn ON 'Unknown sources' if prompted"
step "Settings > File manager > Add source > <None>"
step "Enter the path: https://firsttris.github.io/plugin.video.sendtokodi/repo/"
step "Name it: SendToKodi, then select OK"
step "Add-ons > Install from zip file > SendToKodi"
step "Pick repository.sendtokodi-1.0.0.zip and wait for the 'installed' notification"
step "Add-ons > Install from repository > SendToKodi Repository > Video add-ons"
step "Pick SendToKodi > Install (its dependencies install automatically)"
note ""
note "On first playback the add-on downloads yt-dlp and Deno (one-time, needs internet,"
note "can take a minute). If the Pi runs a 32-bit OS and YouTube fails, check:"
note "https://firsttris.github.io/plugin.video.sendtokodi/troubleshooting.html"
note ""
SENDTOKODI_VERSION=""
ask SENDTOKODI_VERSION "SendToKodi version (Add-ons > My add-ons > SendToKodi > Info) [Enter to skip]:" || true
if confirm "Is SendToKodi installed and enabled?"; then
  if [[ -n "$SENDTOKODI_VERSION" ]]; then
    write_env SENDTOKODI_VERSION "$SENDTOKODI_VERSION"
  fi
else
  warn "Stopping before the add-on is in place. Install it, then re-run this wizard."
  exit 1
fi

# ── Stage 5: ad-free playback ────────────────────────────────────────────────
stage "Test ad-free YouTube playback"
say "We'll play a music video through SendToKodi; you confirm there are no ads."
note "Pick a SHORT song (< 3 min) if you can, so it reaches its end in stage 7."
TEST_VIDEO_URL=""
while :; do
  ask TEST_VIDEO_URL "YouTube URL of the test video:" || true
  if [[ -n "$TEST_VIDEO_URL" ]]; then break; fi
  warn "please paste a YouTube URL"
done
if ! command -v python3 >/dev/null 2>&1; then
  warn "python3 is needed on this PC to URL-encode the video link. Install Python 3 and re-run."
  exit 1
fi
ENCODED_URL=$(python3 -c 'import urllib.parse,sys; print(urllib.parse.quote(sys.argv[1], safe=""))' "$TEST_VIDEO_URL")
PLUGIN_URL="plugin://plugin.video.sendtokodi/?url=${ENCODED_URL}"
say "Starting playback via JSON-RPC..."
OPEN_RESP=$(rpc "{\"jsonrpc\":\"2.0\",\"method\":\"Player.Open\",\"params\":{\"item\":{\"file\":\"${PLUGIN_URL}\"}},\"id\":10}" || true)
if [[ "$OPEN_RESP" == *'"result"'* ]]; then
  say "Player.Open accepted. Now watch the TV:"
else
  warn "Player.Open did not return a result: ${OPEN_RESP:-<nothing>}"
  note "Is SendToKodi enabled? Is the Pi online? First play downloads yt-dlp/Deno."
fi
note ""
step "Confirm the video plays through to the end"
step "Confirm there was NO pre-roll ad before it started"
step "Confirm there were NO mid-roll ads during it"
step "Confirm audio comes out of the speakers/HDMI"
note ""
QUIRKS=""
ask QUIRKS "Any quirks from this test (Enter to skip):" || true
if confirm "Did it play end-to-end, ad-free, with audio?"; then
  AD_FREE="yes"
else
  AD_FREE="no"
  warn "Recorded as an ad-free FAILURE. Include the quirk above in the issue comment."
fi
write_env TEST_VIDEO_URL "$TEST_VIDEO_URL"
write_env AD_FREE "$AD_FREE"

# ── Stage 6: JSON-RPC control ────────────────────────────────────────────────
stage "Test play / pause / resume / stop over JSON-RPC"
say "First, find which player Kodi is using."
ACTIVE_ID=$(rpc '{"jsonrpc":"2.0","method":"Player.GetActivePlayers","id":20}' | grep -oE '"playerid": *[0-9]+' | grep -oE '[0-9]+' | head -n1 || true)
if [[ -n "$ACTIVE_ID" ]]; then
  PLAYER_ID="$ACTIVE_ID"
  say "Active player id: $PLAYER_ID"
else
  PLAYER_ID="0"
  say "No active player right now; assuming playerid 0 (Kodi's usual internal player)."
fi
say "Starting the test video again (Player.Open)..."
rpc "{\"jsonrpc\":\"2.0\",\"method\":\"Player.Open\",\"params\":{\"item\":{\"file\":\"${PLUGIN_URL}\"}},\"id\":11}" >/dev/null || true
pause "Wait a few seconds for playback to start, then press Enter to test PAUSE"
PAUSE_RESP=$(rpc "{\"jsonrpc\":\"2.0\",\"method\":\"Player.PlayPause\",\"params\":{\"playerid\":${PLAYER_ID}},\"id\":12}" || true)
note "Player.PlayPause -> ${PAUSE_RESP:-<no response>}"
if confirm "Is the video paused on the TV?"; then say "Pause OK."; else warn "Pause did not take effect."; fi
pause "Press Enter to test RESUME"
rpc "{\"jsonrpc\":\"2.0\",\"method\":\"Player.PlayPause\",\"params\":{\"playerid\":${PLAYER_ID}},\"id\":13}" >/dev/null || true
if confirm "Is it playing again?"; then say "Resume OK."; else warn "Resume did not take effect."; fi
pause "Press Enter to test STOP"
STOP_RESP=$(rpc "{\"jsonrpc\":\"2.0\",\"method\":\"Player.Stop\",\"params\":{\"playerid\":${PLAYER_ID}},\"id\":14}" || true)
note "Player.Stop -> ${STOP_RESP:-<no response>}"
if confirm "Did playback stop?"; then
  CONTROL_OK="yes"
else
  CONTROL_OK="no"
  warn "Control failed; note what happened for the issue comment."
fi
write_env PLAYER_ID "$PLAYER_ID"
write_env CONTROL_OK "$CONTROL_OK"

# ── Stage 7: notification transport, findings, post to issue ────────────────
stage "Decide the Player.OnStop transport"
say "The auto-advance ticket needs a reliable way to know a track finished."
say "Kodi can PUSH events over TCP/WebSocket on port 9090, or we POLL over HTTP."
note ""
REMOTE_9090=false
if python3 -c "import socket; s=socket.create_connection(('${PI_HOST}',9090),timeout=3); s.close()" 2>/dev/null; then
  REMOTE_9090=true
fi
LOCAL_9090=false
if pi_ssh "command -v python3" >/dev/null 2>&1; then
  if pi_ssh "python3 -c \"import socket; s=socket.create_connection(('127.0.0.1',9090),timeout=3); s.close()\"" >/dev/null 2>&1; then
    LOCAL_9090=true
  fi
else
  if pi_ssh "bash -c 'exec 3<>/dev/tcp/127.0.0.1/9090'" >/dev/null 2>&1; then
    LOCAL_9090=true
  fi
fi
if $REMOTE_9090 && $LOCAL_9090; then
  say "Port 9090 is reachable from this PC and from the Pi itself: WebSocket/TCP events look usable."
elif $LOCAL_9090; then
  warn "9090 is open on the Pi but not from this PC: something is blocking it."
  note "On the Pi try: sudo ufw allow 9090/tcp (Raspberry Pi OS), or check your router/AV."
elif $REMOTE_9090; then
  warn "9090 is reachable from this PC but not on the Pi's localhost."
  note "Check 'Allow remote control from applications on this system' is ON."
else
  warn "Port 9090 is closed everywhere."
  note "Enable 'Allow remote control from applications on this system' (Settings > Services > Control),"
  note "or fall back to polling Player.GetActivePlayers over HTTP."
fi
note ""
LIVE_TEST=false
if confirm "Run a live test? (plays the test video and listens for Player.OnStop for 2 minutes)"; then
  if pi_ssh "command -v python3" >/dev/null 2>&1; then
    MON_SECS=""
    ask MON_SECS "Listen for how many seconds [120]:" || true
    [[ "$MON_SECS" =~ ^[0-9]+$ ]] || MON_SECS=120
    pi_ssh "cat > /tmp/onstop_monitor.py" <<'PYEOF'
import json, socket, sys, time
host = sys.argv[1] if len(sys.argv) > 1 else "127.0.0.1"
port = int(sys.argv[2]) if len(sys.argv) > 2 else 9090
secs = int(sys.argv[3]) if len(sys.argv) > 3 else 120
try:
    s = socket.create_connection((host, port), timeout=5)
except OSError as e:
    print("CONNECT-FAIL:", e)
    sys.exit(1)
s.settimeout(secs)
s.sendall((json.dumps({"jsonrpc": "2.0", "method": "Player.GetActivePlayers", "id": 1}) + "\n").encode())
print("Connected. Let the video play to the end (or press Stop on the remote).")
print("Listening for Kodi events for %d seconds..." % secs)
buf = b""
all_data = b""
start = time.time()
try:
    while time.time() - start < secs:
        data = s.recv(4096)
        if not data:
            break
        buf += data
        all_data += data
        while b"\n" in buf:
            line, buf = buf.split(b"\n", 1)
            line = line.strip()
            if line:
                print("EVENT:", line.decode(errors="replace"))
except socket.timeout:
    pass
if buf.strip():
    print("EVENT(partial):", buf.decode(errors="replace"))
if b"Player.OnStop" in all_data:
    print("RESULT: Player.OnStop received")
else:
    print("RESULT: no Player.OnStop seen (did the video reach its end?)")
PYEOF
    say "Playing the test video, then listening..."
    rpc "{\"jsonrpc\":\"2.0\",\"method\":\"Player.Open\",\"params\":{\"item\":{\"file\":\"${PLUGIN_URL}\"}},\"id\":15}" >/dev/null || true
    MON_OUT=$(pi_ssh "python3 /tmp/onstop_monitor.py 127.0.0.1 9090 ${MON_SECS}" || true)
    printf '%s\n' "$MON_OUT"
    if [[ "$MON_OUT" == *"RESULT: Player.OnStop received"* ]]; then
      say "Live test: Player.OnStop was pushed over TCP/WebSocket."
      LIVE_TEST=true
    fi
  else
    warn "python3 is not installed on the Pi, so the live test is skipped."
  fi
fi
if $LIVE_TEST; then
  DEFAULT_TRANSPORT="websocket"
elif $REMOTE_9090; then
  DEFAULT_TRANSPORT="websocket"
else
  DEFAULT_TRANSPORT="polling"
fi
NOTIFICATION_TRANSPORT=""
ask NOTIFICATION_TRANSPORT "Transport to record [${DEFAULT_TRANSPORT}]:" || true
NOTIFICATION_TRANSPORT="${NOTIFICATION_TRANSPORT:-$DEFAULT_TRANSPORT}"
write_env NOTIFICATION_TRANSPORT "$NOTIFICATION_TRANSPORT"
note ""
say "Writing the findings file..."
FINDINGS_FILE="hw-validation-findings.md"
{
  cat <<EOF
# Hardware validation findings - Party Box issue #3

**Date:** $(date -u +"%Y-%m-%d %H:%M UTC")
**Pi:** ${PI_USER}@${PI_HOST}
**Kodi version:** ${KODI_VERSION}
**SendToKodi version:** ${SENDTOKODI_VERSION:-not recorded}

## Results

### SendToKodi installation
- Installed from the SendToKodi repository (not the official Kodi repo):
  - Docs: https://firsttris.github.io/plugin.video.sendtokodi/installation.html
  - Source repo: https://github.com/firsttris/plugin.video.sendtokodi
  - Repository ZIP: https://github.com/firsttris/repository.sendtokodi/raw/refs/heads/master/repository.sendtokodi-1.0.0.zip
  - File source URL: https://firsttris.github.io/plugin.video.sendtokodi/repo/
- First playback downloads yt-dlp and Deno automatically (one-time).

### Ad-free playback
- Test video: ${TEST_VIDEO_URL}
- Played end-to-end with no pre-roll or mid-roll ads: ${AD_FREE}

### JSON-RPC control
- Endpoint: http://${PI_HOST}:${KODI_PORT}/jsonrpc (playerid ${PLAYER_ID})
- Verified calls: Player.Open, Player.PlayPause (pause + resume), Player.Stop, Player.GetActivePlayers
- Control worked: ${CONTROL_OK}

### Player.OnStop transport decision
- Selected: ${NOTIFICATION_TRANSPORT}
$(if [[ "$NOTIFICATION_TRANSPORT" == "websocket" ]]; then
  cat <<WSEOF
- Port 9090 reachable: ${REMOTE_9090} (from this PC), ${LOCAL_9090} (on the Pi)
- Live Player.OnStop push observed: ${LIVE_TEST}
- The backend should connect a WebSocket (or raw TCP) client to port 9090 and react to
  Player.OnStop (params.data.end distinguishes end-of-track from a manual stop).
WSEOF
else
  cat <<POLLEOF
- Port 9090 not usable for pushes (remote: ${REMOTE_9090}, local: ${LOCAL_9090}), so the
  backend polls Player.GetActivePlayers over HTTP every 2-3 seconds and treats an empty
  player list as "track finished, advance the queue".
POLLEOF
fi)

### Quirks
$(if [[ -n "$QUIRKS" ]]; then printf -- '- %s\n' "$QUIRKS"; else echo "- None recorded."; fi)

## Next steps
1. Implement auto-advance using the ${NOTIFICATION_TRANSPORT} transport
2. Build the queue + guest submission UI per the MVP spec (issue #1)
EOF
} > "$FINDINGS_FILE"
say "Findings saved to ${FINDINGS_FILE}."
note ""
if command -v gh >/dev/null 2>&1 && gh auth status >/dev/null 2>&1; then
  if confirm "Post these findings to issue #3 as a comment?"; then
    if gh issue comment 3 --repo monkeylumps/Party-Box --body-file "$FINDINGS_FILE"; then
      say "Posted to issue #3."
    else
      warn "Posting failed; paste ${FINDINGS_FILE} into the issue manually."
    fi
  fi
else
  warn "gh is not available/logged in here: paste ${FINDINGS_FILE} into issue #3 manually."
fi

finish
}

run_wizard "$@"; exit