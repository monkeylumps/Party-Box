#!/usr/bin/env bash
#
# Party Box hardware validation (issue #3) — remote JSON-RPC control test.
#
# Runs from any PC on the same LAN as the Kodi box. NO SSH NEEDED — talks
# straight to Kodi's web server (http://PI:8080/jsonrpc) over HTTP.
#
# Usage (from the .scratch folder):
#   bash kodi-remote-test.sh            # full: probe + play/pause/resume/stop + startup timing
#   bash kodi-remote-test.sh onstop     # full + watch :9090 for Player.OnStop (auto-advance signal)
#   bash kodi-remote-test.sh probe      # connectivity check only
#
# Config comes from .env (same file the wizards write):
#   PI_HOST, KODI_PORT (default 8080), KODI_WEB_USER, KODI_WEB_PASS,
#   TEST_VIDEO_URL (optional; a default YouTube URL is used if unset),
#   KODI_EVENT_PORT (default 9090)
#
set -uo pipefail
cd "$(dirname "$0")"

# ---------- load config ----------
if [[ -f .env ]]; then
  # shellcheck disable=SC1091
  source .env
fi

strip_cr() { printf '%s' "${1//[$'\r']/}"; }

HOST="$(strip_cr "${PI_HOST:-}")"
PORT="$(strip_cr "${KODI_PORT:-8080}")"
EPORT="$(strip_cr "${KODI_EVENT_PORT:-9090}")"
KUSER="$(strip_cr "${KODI_WEB_USER:-}")"
KPASS="$(strip_cr "${KODI_WEB_PASS:-}")"
TEST_URL="$(strip_cr "${TEST_VIDEO_URL:-}")"
[[ -n "$TEST_URL" ]] || TEST_URL="https://www.youtube.com/watch?v=aqz-KE-bpKQ"  # Big Buck Bunny

MODE="${1:-full}"
case "$MODE" in probe|full|onstop) ;; *) echo "usage: bash kodi-remote-test.sh [probe|full|onstop]"; exit 2;; esac

[[ -n "$HOST" ]] || { echo "ERROR: PI_HOST is not set in .env"; exit 1; }

PY=""
for c in python3 python py; do command -v "$c" >/dev/null 2>&1 && { PY="$c"; break; }; done
[[ -n "$PY" ]] || { echo "ERROR: python not found on PATH"; exit 1; }

echo "=============================================================="
echo " Party Box remote JSON-RPC control test (issue #3)"
echo " Kodi box : ${HOST}:${PORT}  (event port ${EPORT})"
echo " Mode     : ${MODE}"
echo " Video    : ${TEST_URL}"
echo " Transport: HTTP directly from this PC — no SSH involved"
echo "=============================================================="

echo "DBG user=[$KUSER] passlen=${#KPASS}"
export KB_HOST="$HOST" KB_PORT="$PORT" KB_EVENT_PORT="$EPORT"
export KB_USER="$KUSER" KB_PASS="$KPASS" KB_URL="$TEST_URL" KB_MODE="$MODE"

exec "$PY" - <<'PYEOF'
import base64, json, os, socket, sys, threading, time, urllib.request, urllib.error

HOST = os.environ["KB_HOST"]
PORT = int(os.environ.get("KB_PORT", "8080"))
EPORT = int(os.environ.get("KB_EVENT_PORT", "9090"))
USER = os.environ.get("KB_USER", "")
PASS = os.environ.get("KB_PASS", "")
URL = os.environ["KB_URL"]
MODE = os.environ.get("KB_MODE", "full")

_hdr_auth = None
if USER:
    _cred = f"{USER}:{PASS}".encode()
    _hdr_auth = "***" + base64.b64encode(_cred).decode()

# Never route LAN-local Kodi traffic through a proxy: on Windows, urllib
# picks up system/registry proxy settings (curl does not), which breaks
# local requests. An empty ProxyHandler disables proxies entirely.
_opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))

_id = [0]
def rpc(method, params=None, timeout=15):
    _id[0] += 1
    body = json.dumps({"jsonrpc": "2.0", "method": method, "params": params or {}, "id": _id[0]}).encode()
    req = urllib.request.Request(f"http://{HOST}:{PORT}/jsonrpc", data=body,
                                 headers={"Content-Type": "application/json"})
    if _hdr_auth:
        req.add_header("Authorization", _hdr_auth)
    try:
        with _opener.open(req, timeout=timeout) as r:
            return json.load(r)
    except urllib.error.HTTPError as e:
        return {"__http_error__": e.code}
    except Exception as e:
        return {"__error__": str(e)}

def ok(r):
    return isinstance(r, dict) and "result" in r

def active_players():
    r = rpc("Player.GetActivePlayers")
    if not ok(r):
        return None
    return [p.get("playerid") for p in r["result"]]

def props(pid, names):
    r = rpc("Player.GetProperties", {"playerid": pid, "properties": names})
    if not ok(r):
        return {}
    return r["result"]

def speed_of(pid):
    s = props(pid, ["speed"]).get("speed")
    return s if isinstance(s, (int, float)) else None

results = []
def check(name, passed, detail=""):
    results.append((name, bool(passed)))
    tag = "PASS" if passed else "FAIL"
    print(f"  [{tag}] {name}" + (f"  ({detail})" if detail else ""), flush=True)

def stop_all():
    for pid in (active_players() or []):
        rpc("Player.Stop", {"playerid": pid})

# ---------- 1. probe ----------
print("\n[1] probe: Application.GetProperties")
r = rpc("Application.GetProperties", {"properties": ["name", "version"]})
if not ok(r):
    code = r.get("__http_error__", r.get("__error__"))
    print(f"  [FAIL] cannot reach Kodi at {HOST}:{PORT}  ({code})")
    if code == 401:
        print("         -> 401: check KODI_WEB_USER / KODI_WEB_PASS in .env")
    else:
        print("         -> connection refused/timeout: enable 'Allow remote control via HTTP'")
        print("            (Settings > Services > Control), and check firewall + same LAN")
    sys.exit(1)
name = r["result"].get("name", "?")
version = r["result"].get("version", "?")
check("Kodi reachable over LAN (no SSH)", True, f"{name} {version}")
try:
    major = int(version.split(".")[0])
    if major < 20:
        print(f"  [WARN] Kodi {version} is old; SendToKodi setup assumes Kodi 20+")
except ValueError:
    pass

if MODE == "probe":
    print("\nprobe mode only — done.")
    sys.exit(0)

# ---------- 2. clean baseline ----------
print("\n[2] baseline")
base = active_players()
if base:
    print(f"  something is already playing (playerids {base}) — stopping for a clean measurement")
    stop_all()
    t0 = time.time()
    gone = False
    while time.time() - t0 < 8:
        if active_players() == []:
            gone = True
            break
        time.sleep(0.4)
    check("previous playback stopped", gone)
else:
    check("no active players", True)

# ---------- 3. open + measure time to first frame ----------
print("\n[3] Player.Open + time-to-first-frame")
print(f"  url: {URL}")
r = rpc("Player.Open", {"item": {"file": URL}})
check("Player.Open accepted", ok(r), "" if ok(r) else str(r.get("error", r)))
if not ok(r):
    print("  cannot continue — aborting")
    stop_all()
    sys.exit(1)

t0 = time.time()
pid = None
t_appear = None
t_play = None
while time.time() - t0 < 130:
    ids = active_players() or []
    if ids and pid is None:
        pid = ids[0]
        t_appear = time.time() - t0
    if pid is not None:
        s = speed_of(pid)
        if s is not None and s > 0.5:
            t_play = time.time() - t0
            break
    time.sleep(0.4)

if pid is not None:
    print(f"  player appeared after {t_appear:.1f}s")
if t_play is not None and pid is not None:
    check("video reached playing state", True, f"first frame after {t_play:.1f}s from Open")
    print(f"  STARTUP_SECS={t_play:.1f}")
else:
    check("video reached playing state", False, f"not playing after ~130s")
    print("  STARTUP_SECS=TIMEOUT")
    print("  hints: a first-ever play downloads yt-dlp/Deno (one-time cost);")
    print("         check the SendToKodi addon is enabled and the URL is valid")
    stop_all()
    sys.exit(1)

# ---------- 4-5. pause / resume ----------
print("\n[4] pause via Player.PlayPause")
rpc("Player.PlayPause", {"playerid": pid, "play": False})
t0 = time.time()
paused = False
while time.time() - t0 < 8:
    s = speed_of(pid)
    if s is not None and s < 0.5:
        paused = True
        break
    time.sleep(0.4)
check("paused (speed -> 0)", paused)

print("\n[5] resume via Player.PlayPause")
rpc("Player.PlayPause", {"playerid": pid, "play": True})
t0 = time.time()
resumed = False
while time.time() - t0 < 8:
    s = speed_of(pid)
    if s is not None and s > 0.5:
        resumed = True
        break
    time.sleep(0.4)
check("resumed (speed -> 1)", resumed)

# ---------- 6. auto-advance signal (onstop mode) ----------
onstop_result = "not tested"
if MODE == "onstop":
    print("\n[6] auto-advance signal: watch :9090 for Player.OnStop")
    notes = []
    notes_lock = threading.Lock()
    listener_err = [None]
    stop_listening = [False]

    def listen():
        try:
            s = socket.create_connection((HOST, EPORT), timeout=6)
            s.settimeout(1.0)
            buf = b""
            while not stop_listening[0]:
                try:
                    data = s.recv(65536)
                    if not data:
                        break
                    buf += data
                    while b"\n" in buf:
                        line, buf = buf.split(b"\n", 1)
                        line = line.strip()
                        if not line:
                            continue
                        try:
                            with notes_lock:
                                notes.append(json.loads(line))
                        except Exception:
                            pass
                except socket.timeout:
                    continue
                except Exception as e:
                    listener_err[0] = str(e)
                    break
            s.close()
        except Exception as e:
            listener_err[0] = str(e)

    th = threading.Thread(target=listen, daemon=True)
    th.start()
    time.sleep(1.0)
    connected = listener_err[0] is None
    check("event listener connected to :9090", connected, listener_err[0] or "")

    # seek near the end so the track finishes naturally
    tot = props(pid, ["totaltime"]).get("totaltime")
    tot = tot if isinstance(tot, (int, float)) else 0
    seeked = False
    if tot > 0:
        target = max(0.0, tot - 8) if tot > 20 else tot * 0.5
        h, m, sec = int(target // 3600), int(target % 3600 // 60), int(target % 60)
        r = rpc("Player.Seek", {"playerid": pid,
                                "value": {"hours": h, "minutes": m, "seconds": sec}})
        if not ok(r):  # fallback: percentage form
            r = rpc("Player.Seek", {"playerid": pid, "value": {"percentage": 95}})
        seeked = ok(r)
        check("seeked near end of track", seeked,
              "" if seeked else str(r.get("error", r)))
        print(f"  waiting for the track to finish (totaltime={tot:.0f}s)...")
    else:
        check("seeked near end of track", False, "could not read totaltime")

    got_onstop = False
    end_flag = None
    if seeked:
        t_wait = time.time()
        while time.time() - t_wait < 75:
            with notes_lock:
                for n in notes:
                    if n.get("method") == "Player.OnStop" and not got_onstop:
                        got_onstop = True
                        d = (n.get("params") or {}).get("data") or {}
                        end_flag = d.get("end")
            if got_onstop:
                break
            time.sleep(0.5)
    with notes_lock:
        methods = sorted({n.get("method") for n in notes if n.get("method")})
    if seeked:
        check("Player.OnStop received on :9090", got_onstop,
              f"end={end_flag}" if got_onstop else "no OnStop within 75s")
        if got_onstop:
            print(f"  ONSTOP_END_FLAG={end_flag}  (end=true means 'finished naturally' vs a manual stop)")
            onstop_result = f"websocket-push works (end flag={end_flag})"
        else:
            onstop_result = "no OnStop on :9090 — use HTTP polling instead"
            print("  -> transport conclusion: backend should poll Player.GetActivePlayers")
            print("     over HTTP every 2-3s and treat an empty list as 'track finished'")
    if methods:
        print(f"  other notifications seen: {methods}")
    stop_listening[0] = True

# ---------- 7. stop ----------
print("\n[7] stop via Player.Stop")
rpc("Player.Stop", {"playerid": pid})
t0 = time.time()
stopped = False
while time.time() - t0 < 8:
    if active_players() == []:
        stopped = True
        break
    time.sleep(0.4)
check("playback stopped (no active players)", stopped)

# ---------- summary ----------
fails = [n for n, p in results if not p]
print("\n--- machine-readable ---")
print(f"KODI={name} {version}")
print("RPC_TRANSPORT=LAN-HTTP (no SSH)")
print(f"STARTUP_SECS={t_play:.1f}" if t_play is not None else "STARTUP_SECS=TIMEOUT")
print(f"PAUSE_OK={'yes' if paused else 'no'}")
print(f"RESUME_OK={'yes' if resumed else 'no'}")
print(f"STOP_OK={'yes' if stopped else 'no'}")
if MODE == "onstop":
    print(f"ONSTOP_TRANSPORT={onstop_result}")
print("------------------------")
print("==============================================================")
if fails:
    print(f" RESULT: {len(results)-len(fails)}/{len(results)} checks passed — FAILURES: {', '.join(fails)}")
    sys.exit(1)
print(f" RESULT: all {len(results)} checks passed")
print("==============================================================")
PYEOF