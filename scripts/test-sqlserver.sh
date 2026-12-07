#!/usr/bin/env bash
# Runs the SQL Server tests against a throwaway SQL Server 2022 container: one command, nothing to configure.
#
#   ACCEPT_EULA=Y scripts/test-sqlserver.sh [extra arguments for dotnet test]
#
# The container needs Microsoft's licence terms for SQL Server accepted; the script does not accept them for you, so it
# asks for ACCEPT_EULA=Y. The sa password is generated for this run, lives only in this process and in the container,
# and the container is removed at the end. Nothing is written to the repository.
#
# To use a server you already have, skip this script: set FRANKENSPO_MSSQL to its connection string (a login that may
# create databases) and run `dotnet test tests/Frelis.SPO.Tests.SqlServer -c Release`.
set -euo pipefail

if [ "${ACCEPT_EULA:-}" != "Y" ]; then
  echo "The SQL Server container needs its licence terms accepted. Read them, then run: ACCEPT_EULA=Y $0" >&2
  exit 2
fi
command -v docker >/dev/null || { echo "docker is not installed" >&2; exit 2; }

image="${FRANKENSPO_MSSQL_IMAGE:-mcr.microsoft.com/mssql/server:2022-latest}"
name="spo-mssql-$$"
password="Spo-$(openssl rand -hex 16)-A1"
root="$(cd "$(dirname "$0")/.." && pwd)"

cleanup() { docker rm -f "$name" >/dev/null 2>&1 || true; }
trap cleanup EXIT

# Bound to this machine only, on a port the system picks.
docker run -d --name "$name" -e ACCEPT_EULA=Y -e "MSSQL_SA_PASSWORD=$password" -p 127.0.0.1::1433 "$image" >/dev/null
port="$(docker port "$name" 1433/tcp | head -n 1 | sed 's/.*://')"

echo "Waiting for SQL Server in container $name (port $port)..."
ready=0
for _ in $(seq 1 60); do
  if docker logs "$name" 2>&1 | grep -q "SQL Server is now ready for client connections"; then ready=1; break; fi
  sleep 2
done
[ "$ready" = 1 ] || { echo "SQL Server did not start in time" >&2; exit 1; }

export FRANKENSPO_MSSQL="Server=127.0.0.1,$port;User Id=sa;Password=$password;TrustServerCertificate=True"
export FRANKENSPO_MSSQL_REQUIRED=1
dotnet test "$root/tests/Frelis.SPO.Tests.SqlServer" -c Release "$@"
