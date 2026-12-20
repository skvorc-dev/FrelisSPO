# Shared helpers of the platform scripts (sourced, not run).
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
SAMPLES="$ROOT/samples/MiddleTier.Platforms"
WORK="${SPO_PLATFORMS_WORK:-$(mktemp -d)}"
mkdir -p "$WORK"
SERVER_PID=""

# Every dotnet call runs under a memory cap (a runaway build once OOM-killed the machine). Set SPO_NO_MEMCAP=1 where systemd-run is missing.
capped() {
  if [ "${SPO_NO_MEMCAP:-0}" = "1" ] || ! command -v systemd-run >/dev/null; then "$@"; else systemd-run --user --scope -q -p MemoryMax=6G "$@"; fi
}

# Starts the sample server on 127.0.0.1:$1 (optionally serving the folder $2) and waits until it listens.
start_server() {
  local port="$1" static="${2:-}"
  capped dotnet build "$SAMPLES/Platforms.Server" -c Release -v q -nologo -p:RestoreLockedMode=true >"$WORK/server-build.log" 2>&1 || { cat "$WORK/server-build.log"; exit 1; }
  local args=(--urls "http://127.0.0.1:$port")
  [ -n "$static" ] && args+=(--static "$static")
  dotnet "$SAMPLES/Platforms.Server/bin/Release/net10.0/Platforms.Server.dll" "${args[@]}" >"$WORK/server.log" 2>&1 &
  SERVER_PID=$!
  for _ in $(seq 1 50); do
    if (exec 3<>"/dev/tcp/127.0.0.1/$port") 2>/dev/null; then return 0; fi
    kill -0 "$SERVER_PID" 2>/dev/null || { cat "$WORK/server.log"; echo "server exited" >&2; exit 1; }
    sleep 0.2
  done
  cat "$WORK/server.log"; echo "server did not start" >&2; exit 1
}

stop_server() {
  [ -n "$SERVER_PID" ] && kill "$SERVER_PID" 2>/dev/null && wait "$SERVER_PID" 2>/dev/null || true
  SERVER_PID=""
}
