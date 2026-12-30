#!/usr/bin/env bash
# Masked handoff test: tracks the password through bash->python with lengths+hashes only.
set -uo pipefail
cd "$(dirname "$0")"
strip_cr() { printf '%s' "${1//[$'\r']/}"; }
# shellcheck disable=SC1091
source .env
echo "stage1_env_len=${#KODI_WEB_PASS}"
KUSER="$(strip_cr "${KODI_WEB_USER:-}")"
KPASS="$(strip_cr "${KODI_WEB_PASS:-}")"
echo "stage2_kpass_len=${#KPASS}"
printf 'stage2_kpass_sha=' ; printf '%s' "$KPASS" | sha256sum | cut -c1-16
export KB_USER="$KUSER"
export KB_PASS="***"
export KB_HOST="192.168.1.80"
export KB_PORT="8080"
export KB_URL="http://placeholder"
export KB_MODE="probe"
python3 - <<'PYEOF'
import os, hashlib
p = os.environ.get("KB_PASS", "")
print("stage3_python_len=%d" % len(p))
print("stage3_python_sha=%s" % hashlib.sha256(p.encode()).hexdigest()[:16])
PYEOF