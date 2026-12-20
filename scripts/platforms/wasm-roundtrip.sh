#!/usr/bin/env bash
# P1.F26.13: publishes the Blazor WebAssembly client, serves it from the sample server (same origin, so no CORS) and
# runs the round trip in headless Chrome or Chromium. Exits non-zero when the page does not show "ROUNDTRIP OK".
# Needs: the wasm-tools workload (`dotnet workload list`) and a Chrome or Chromium binary ($CHROME, google-chrome, chromium).
# Usage: scripts/platforms/wasm-roundtrip.sh
source "$(dirname "${BASH_SOURCE[0]}")/common.sh"
trap stop_server EXIT

chrome="${CHROME:-}"
if [ -z "$chrome" ]; then
  for c in google-chrome google-chrome-stable chromium chromium-browser; do
    command -v "$c" >/dev/null && { chrome="$c"; break; }
  done
fi
[ -n "$chrome" ] || { echo "MISSING: no Chrome or Chromium found; set CHROME=<path>" >&2; exit 2; }
dotnet workload list 2>/dev/null | grep -q "wasm-tools" || { echo "MISSING: the wasm-tools workload (dotnet workload install wasm-tools)" >&2; exit 2; }

echo "== publish Blazor WebAssembly"
capped dotnet publish "$SAMPLES/Platforms.Wasm" -c Release -o "$WORK/wasm" -nologo -p:RestoreLockedMode=true >"$WORK/wasm-publish.log" 2>&1 \
  || { tail -40 "$WORK/wasm-publish.log"; echo "wasm publish FAILED" >&2; exit 1; }
if grep -E "warning (IL[23][0-9]{3}|NETSDK|CS|CA)" "$WORK/wasm-publish.log" | sort -u | grep .; then
  echo "wasm publish: warnings above" >&2; exit 1
fi

port="${SPO_PLATFORMS_PORT:-5082}"
start_server "$port" "$WORK/wasm/wwwroot"
echo "== headless browser: http://127.0.0.1:$port/"
# The virtual time budget lets the page's timers and fetches run to completion before the DOM is dumped.
dom="$(timeout 180 "$chrome" --headless=new --no-sandbox --disable-gpu --user-data-dir="$WORK/chrome" \
  --virtual-time-budget=60000 --dump-dom "http://127.0.0.1:$port/" 2>/dev/null)" || { echo "browser failed or timed out" >&2; exit 1; }
result="$(grep -o 'id="result">[^<]*' <<<"$dom" | sed 's/^id="result">//' || true)"
echo "page says: ${result:-<no result element>}"
case "$result" in
  "ROUNDTRIP OK"*) echo "wasm-roundtrip OK" ;;
  *) echo "middle-tier browser round trip FAILED" >&2; exit 1 ;;
esac
