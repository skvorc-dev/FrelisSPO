#!/usr/bin/env bash
# P1.F26.13: trimmed and native AOT publish of the desktop client (linux-x64); any trim (IL2xxx) or AOT (IL3xxx)
# warning fails the script. Afterwards both binaries run the round trip against the sample server.
# Usage: scripts/platforms/publish-check.sh [--no-run]
source "$(dirname "${BASH_SOURCE[0]}")/common.sh"
trap stop_server EXIT
fail=0
for mode in trim aot; do
  log="$WORK/publish-$mode.log"
  echo "== publish $mode"
  capped dotnet publish "$SAMPLES/Platforms.Desktop" -c Release -p:PlatformPublish=$mode -o "$WORK/pub-$mode" -nologo >"$log" 2>&1 \
    || { cat "$log"; echo "publish $mode FAILED" >&2; exit 1; }
  if grep -E "warning (IL[23][0-9]{3}|NETSDK|CS|CA|IDE)|warning :" "$log" | sort -u | grep .; then
    echo "publish $mode: warnings above" >&2; fail=1
  else
    echo "publish $mode: 0 warnings"
  fi
done
[ "$fail" = 0 ] || exit 1
if [ "${1:-}" != "--no-run" ]; then
  start_server "${SPO_PLATFORMS_PORT:-5081}"
  for mode in trim aot; do
    echo "== run $mode"
    "$WORK/pub-$mode/Platforms.Desktop" "http://127.0.0.1:${SPO_PLATFORMS_PORT:-5081}/spo/" | tee "$WORK/run-$mode.txt"
    grep -q "ROUNDTRIP OK" "$WORK/run-$mode.txt"
  done
fi
echo "publish-check OK"
