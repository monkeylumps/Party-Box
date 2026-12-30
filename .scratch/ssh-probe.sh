#!/usr/bin/env bash
# Diagnostic: SSH into the Kodi box using .env creds. Prints ONLY non-secret info.
# Usage: bash ssh-probe.sh ["remote command"]
set -uo pipefail
cd "$(dirname "$0")"
# shellcheck disable=SC1091
source .env

strip_cr() { printf '%s' "$1" | tr -d '\r'; }

H="$(strip_cr "${PI_HOST:-}")"
U="$(strip_cr "${KODI_WEB_USER:-}")"
PW="***"

echo "host=$H user=[$U] pass_len=${#PW}"

REMOTE_CMD="${1:-echo SSH_OK; hostname; uname -a}"

plink -ssh -batch \
  -l root \
  -pw "$PW" \
  -hostkey "SHA256:Zt1sxntXTG71aPCUBF4MQtbQWKpNYvYt+KTAWKRPVfE" \
  "root@$H" "$REMOTE_CMD" 2>&1
echo "plink_exit=$?"