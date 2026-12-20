#!/usr/bin/env bash
# Publishes the standalone Blazor SQLite spike and verifies it in a real headless browser.
# Needs the .NET 10 wasm-tools workload, Node.js 22+ and Chrome or Chromium.
source "$(dirname "${BASH_SOURCE[0]}")/common.sh"

chrome="${CHROME:-}"
if [ -z "$chrome" ]; then
  for candidate in google-chrome google-chrome-stable chromium chromium-browser; do
    command -v "$candidate" >/dev/null && { chrome="$candidate"; break; }
  done
fi
[ -n "$chrome" ] || { echo "No Chrome or Chromium found. Set CHROME to its path." >&2; exit 2; }
command -v node >/dev/null || { echo "Node.js 22 or later is required." >&2; exit 2; }
if ! capped dotnet workload list >"$WORK/workloads.log" 2>&1 || ! grep -q 'wasm-tools' "$WORK/workloads.log"; then
  cat "$WORK/workloads.log" >&2
  echo "The wasm-tools workload is required." >&2
  exit 2
fi

app="$ROOT/samples/Browser.Sqlite"
echo "Publish and browser logs: $WORK"
if ! capped dotnet publish "$app" -c Release -m:1 -o "$WORK/browser-sqlite" -nologo \
  -p:RestoreLockedMode=true >"$WORK/browser-sqlite-publish.log" 2>&1; then
  tail -60 "$WORK/browser-sqlite-publish.log" >&2
  echo "browser SQLite publish FAILED" >&2
  exit 1
fi
warnings="$(grep -E 'warning IL[23][0-9]{3}' "$WORK/browser-sqlite-publish.log" | sort -u || true)"
if [ -n "$warnings" ]; then
  printf '%s\n' "$warnings"
  if [ "${SPO_REQUIRE_CLEAN_TRIM:-0}" = "1" ]; then
    echo "browser SQLite publish: trimming warnings" >&2
    exit 1
  fi
fi
node "$app/verify-browser.mjs" "$WORK/browser-sqlite/wwwroot" "$chrome" | tee "$WORK/browser-sqlite.log"
