#!/usr/bin/env bash
# Tanam ServerUrl/ApiKey ke appsettings.json hasil build (BUKAN ke source). Dipanggil oleh publish*.sh.
#   DM_SERVER_URL=https://host/api/snapshots DM_API_KEY=xxxx scripts/publish.sh
set -euo pipefail
f="$1"
[ -z "${DM_SERVER_URL:-}" ] && [ -z "${DM_API_KEY:-}" ] && { echo "inject-config: DM_SERVER_URL/DM_API_KEY kosong, installer dibuild tanpa server bawaan"; exit 0; }
case "${DM_SERVER_URL:-}" in https://*) ;; *) echo "DM_SERVER_URL harus diawali https://" >&2; exit 1;; esac
[ "${#DM_API_KEY}" -ge 16 ] || { echo "DM_API_KEY minimal 16 karakter" >&2; exit 1; }
python3 - "$f" <<'PY'
import json, os, sys
p = sys.argv[1]
d = json.load(open(p))
d["Agent"]["ServerUrl"] = os.environ["DM_SERVER_URL"]
d["Agent"]["ApiKey"] = os.environ["DM_API_KEY"]
# Opsional: Supabase Realtime untuk pesan instan (anon key memang publik; hanya dipakai untuk sinyal "ada pesan")
d["Agent"]["RealtimeUrl"] = os.environ.get("DM_REALTIME_URL", "")
d["Agent"]["RealtimeKey"] = os.environ.get("DM_REALTIME_KEY", "")
json.dump(d, open(p, "w"), indent=2)
PY
echo "inject-config: server bawaan ditanam ke $f"
