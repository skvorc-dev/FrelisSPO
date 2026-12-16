#!/usr/bin/env bash
# Reproducible runner for the FrankenSPO comparison benchmark suite (P1.F13.2, D-139).
#
# Usage:
#   benchmarks/run-comparison.sh [--provider sqlite|postgresql|sqlserver|all]
#                                [--mode check|smoke|full]
#                                [--runs <n>]
#                                [--memory]
#                                [--output <dir>]
#                                [--start-containers]
#
# By default, this script NEVER starts Docker or Podman containers and connects to PostgreSQL
# and SQL Server strictly via the caller's environment variables:
#   - PostgreSQL: FRANKENSPO_PG_COMPARISON (or fallback FRANKENSPO_PG)
#   - SQL Server: FRANKENSPO_MSSQL_COMPARISON (or fallback FRANKENSPO_MSSQL)
# Connection strings are never echoed, logged, or written to results files.

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"

PROVIDER="sqlite"
MODE="smoke"
RUNS=""
USE_MEMORY=0
OUTPUT_ROOT=""
START_CONTAINERS=0

usage() {
    cat <<'EOF'
Usage: benchmarks/run-comparison.sh [options]

Options:
  --provider <sqlite|postgresql|sqlserver|all>  Database provider to run (default: sqlite)
  --mode <check|smoke|full>                     Execution mode (default: smoke)
  --runs <n>                                    Measured iterations per scenario (>= 3)
  --memory                                      Use shared-cache in-memory SQLite (sqlite only)
  --output <dir>                                Output directory (default: benchmarks/results/<yyyy-MM-dd>-<sha>)
  --start-containers                            Optional: start local PostgreSQL/SQL Server containers if needed (off by default)
  -h, --help                                    Show this help message
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --provider)
            PROVIDER="${2:-}"
            shift 2
            ;;
        --provider=*)
            PROVIDER="${1#*=}"
            shift
            ;;
        --mode)
            MODE="${2:-}"
            shift 2
            ;;
        --mode=*)
            MODE="${1#*=}"
            shift
            ;;
        --runs)
            RUNS="${2:-}"
            shift 2
            ;;
        --runs=*)
            RUNS="${1#*=}"
            shift
            ;;
        --memory)
            USE_MEMORY=1
            shift
            ;;
        --output)
            OUTPUT_ROOT="${2:-}"
            shift 2
            ;;
        --output=*)
            OUTPUT_ROOT="${1#*=}"
            shift
            ;;
        --start-containers)
            START_CONTAINERS=1
            shift
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        *)
            echo "Unknown argument: $1" >&2
            usage >&2
            exit 2
            ;;
    esac
done

case "${MODE}" in
    check|smoke|full) ;;
    *)
        echo "Invalid --mode '${MODE}'. Expected check, smoke, or full." >&2
        exit 2
        ;;
esac

if [[ -z "${OUTPUT_ROOT}" ]]; then
    DATE_UTC="$(date -u +%Y-%m-%d)"
    GIT_SHA="$(git -C "${REPO_ROOT}" rev-parse --short HEAD 2>/dev/null || echo "unknown")"
    OUTPUT_ROOT="${REPO_ROOT}/benchmarks/results/${DATE_UTC}-${GIT_SHA}"
fi

PROVIDERS=()
case "${PROVIDER}" in
    sqlite)
        PROVIDERS=("sqlite")
        ;;
    postgresql|postgres|pg)
        PROVIDERS=("postgresql")
        ;;
    sqlserver|mssql)
        PROVIDERS=("sqlserver")
        ;;
    all)
        PROVIDERS=("sqlite" "postgresql" "sqlserver")
        ;;
    *)
        echo "Invalid --provider '${PROVIDER}'. Expected sqlite, postgresql, sqlserver, or all." >&2
        exit 2
        ;;
esac

STARTED_PG_CONTAINER=""
STARTED_MSSQL_CONTAINER=""
CONTAINER_RUNTIME=""

cleanup_containers() {
    if [[ -n "${CONTAINER_RUNTIME}" ]]; then
        if [[ -n "${STARTED_PG_CONTAINER}" ]]; then
            "${CONTAINER_RUNTIME}" rm -f "${STARTED_PG_CONTAINER}" >/dev/null 2>&1 || true
        fi
        if [[ -n "${STARTED_MSSQL_CONTAINER}" ]]; then
            "${CONTAINER_RUNTIME}" rm -f "${STARTED_MSSQL_CONTAINER}" >/dev/null 2>&1 || true
        fi
    fi
}
trap cleanup_containers EXIT

detect_container_runtime() {
    if command -v docker >/dev/null 2>&1; then
        CONTAINER_RUNTIME="docker"
    elif command -v podman >/dev/null 2>&1; then
        CONTAINER_RUNTIME="podman"
    else
        echo "Neither docker nor podman is available for --start-containers." >&2
        exit 1
    fi
}

ensure_provider_env() {
    local p="$1"
    if [[ "${p}" == "postgresql" ]]; then
        if [[ -z "${FRANKENSPO_PG_COMPARISON:-}" && -z "${FRANKENSPO_PG:-}" ]]; then
            if [[ "${START_CONTAINERS}" -eq 1 ]]; then
                detect_container_runtime
                STARTED_PG_CONTAINER="frankenspo-comp-pg-$$"
                local pg_pass
                pg_pass="$(head -c 18 /dev/urandom | base64 | tr -dc 'a-zA-Z0-9' | head -c 20)"
                "${CONTAINER_RUNTIME}" run -d --name "${STARTED_PG_CONTAINER}" \
                    -e "POSTGRES_USER=postgres" \
                    -e "POSTGRES_PASSWORD=${pg_pass}" \
                    -e "POSTGRES_DB=frankenspo_comp" \
                    -p 127.0.0.1::5432 \
                    postgres:17 >/dev/null
                local pg_port
                pg_port="$("${CONTAINER_RUNTIME}" port "${STARTED_PG_CONTAINER}" 5432/tcp | head -n 1 | awk -F: '{print $NF}')"
                for _ in $(seq 1 30); do
                    if "${CONTAINER_RUNTIME}" exec "${STARTED_PG_CONTAINER}" pg_isready -U postgres >/dev/null 2>&1; then
                        break
                    fi
                    sleep 1
                done
                export FRANKENSPO_PG_COMPARISON="Host=127.0.0.1;Port=${pg_port};Database=frankenspo_comp;Username=postgres;Password=${pg_pass};Pooling=true"
            else
                echo "Missing FRANKENSPO_PG_COMPARISON (or FRANKENSPO_PG) environment variable for PostgreSQL comparison run." >&2
                exit 1
            fi
        fi
    elif [[ "${p}" == "sqlserver" ]]; then
        if [[ -z "${FRANKENSPO_MSSQL_COMPARISON:-}" && -z "${FRANKENSPO_MSSQL:-}" ]]; then
            if [[ "${START_CONTAINERS}" -eq 1 ]]; then
                detect_container_runtime
                STARTED_MSSQL_CONTAINER="frankenspo-comp-mssql-$$"
                local mssql_pass
                mssql_pass="Comp_$(head -c 18 /dev/urandom | base64 | tr -dc 'a-zA-Z0-9' | head -c 16)_9!"
                "${CONTAINER_RUNTIME}" run -d --name "${STARTED_MSSQL_CONTAINER}" \
                    -e "ACCEPT_EULA=Y" \
                    -e "MSSQL_SA_PASSWORD=${mssql_pass}" \
                    -p 127.0.0.1::1433 \
                    mcr.microsoft.com/mssql/server:2022-latest >/dev/null
                local mssql_port
                mssql_port="$("${CONTAINER_RUNTIME}" port "${STARTED_MSSQL_CONTAINER}" 1433/tcp | head -n 1 | awk -F: '{print $NF}')"
                sleep 15
                export FRANKENSPO_MSSQL_COMPARISON="Server=127.0.0.1,${mssql_port};Database=master;User Id=sa;Password=${mssql_pass};TrustServerCertificate=True;Encrypt=False"
            else
                echo "Missing FRANKENSPO_MSSQL_COMPARISON (or FRANKENSPO_MSSQL) environment variable for SQL Server comparison run." >&2
                exit 1
            fi
        fi
    fi
}

for p in "${PROVIDERS[@]}"; do
    ensure_provider_env "${p}"
done

run_dotnet() {
    if command -v systemd-run >/dev/null 2>&1 && systemd-run --user --scope -q -p MemoryMax=6G -p MemorySwapMax=0 true >/dev/null 2>&1; then
        systemd-run --user --scope -q -p MemoryMax=6G -p MemorySwapMax=0 dotnet "$@"
    else
        dotnet "$@"
    fi
}

echo "Building benchmarks/Comparison.slnx (Release)..."
run_dotnet build "${REPO_ROOT}/benchmarks/Comparison.slnx" -c Release --nologo -v quiet

COMPARISON_PROJECT="${REPO_ROOT}/benchmarks/comparison/Frelis.SPO.Benchmarks.Comparison/Frelis.SPO.Benchmarks.Comparison.csproj"

run_comparison() {
    local provider="$1"
    local output="$2"
    shift 2
    mkdir -p "${output}"

    local args=("--provider" "${provider}" "--${MODE}" "--output" "${output}" "$@")
    if [[ -n "${RUNS}" ]]; then
        args+=("--runs" "${RUNS}")
    fi

    echo "Running comparison suite for '${provider}' (mode: ${MODE})..."
    run_dotnet run --project "${COMPARISON_PROJECT}" -c Release --no-build -- "${args[@]}"
}

for p in "${PROVIDERS[@]}"; do
    if [[ "${p}" == sqlite && "${USE_MEMORY}" -eq 0 ]]; then
        run_comparison sqlite "${OUTPUT_ROOT}/sqlite/full"
        run_comparison sqlite "${OUTPUT_ROOT}/sqlite/normal" --sqlite-normal
    elif [[ "${p}" == sqlite ]]; then
        run_comparison sqlite "${OUTPUT_ROOT}/sqlite" --memory
    else
        run_comparison "${p}" "${OUTPUT_ROOT}/${p}"
    fi
done

if [[ "${MODE}" != "check" ]]; then
    SUMMARY_PATH="${OUTPUT_ROOT}/summary.md"
    echo "Generating Markdown summary at ${SUMMARY_PATH}..."
    python3 "${REPO_ROOT}/benchmarks/tools/summarize_comparison.py" \
        --input "${OUTPUT_ROOT}" \
        --output "${SUMMARY_PATH}"
fi

echo "Done. Results written to ${OUTPUT_ROOT}"
