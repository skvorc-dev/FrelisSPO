#!/usr/bin/env bash
# Publish a fresh package consumer under both deployment modes and compare its SQLite result.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/../.."

scratch=${SPO_TRIM_SMOKE_SCRATCH:-${RUNNER_TEMP:-${TMPDIR:-/tmp}}}
mkdir -p "$scratch"
work=$(mktemp -d "$scratch/frankenspo-trim-smoke.XXXXXXXX")
work=$(cd "$work" && pwd)
export MSBUILDDISABLENODEREUSE=1 DOTNET_CLI_USE_MSBUILD_SERVER=0
export SPO_TRIM_SMOKE_FEED="$work/packages"
# A new version keeps NuGet from serving a package left in its cache during another run.
version_suffix="trimsmoke.$(date +%s).$$"
echo "Trim smoke logs and outputs at $work"

for package in Abstractions Core Hosting Provider.SQLite Provider.PostgreSQL Security; do
    dotnet pack "src/Frelis.SPO.$package" -c Release -m:1 -p:RestoreLockedMode=true \
        "-p:VersionSuffix=$version_suffix" -o "$SPO_TRIM_SMOKE_FEED" \
        >>"$work/pack.log" 2>&1 || { cat "$work/pack.log"; exit 1; }
done

expected='TRIM-SMOKE C83BB65732DAC2FE152DD6061A6F4692D5A235260C80D9BD24F664FBF80591CD'
for mode in trim aot; do
    publish_arguments=(-p:PublishTrimmed=true -p:TrimMode=full)
    if [[ $mode == aot ]]; then
        publish_arguments+=(-p:PublishAot=true)
    fi
    log="$work/publish-$mode.log"
    echo "Publishing $mode for linux-x64"
    dotnet publish tests/TrimSmoke/TrimSmoke.csproj -c Release -r linux-x64 --self-contained true -m:1 \
        "-p:VersionSuffix=$version_suffix" "${publish_arguments[@]}" -o "$work/$mode" \
        >"$log" 2>&1 || { cat "$log"; exit 1; }
    if grep -Ei '(^|[[:space:]])warning([[:space:]]+[[:alpha:]]+[[:digit:]]+)?[[:space:]]*:' "$log"; then
        echo "Unexpected publish warning in $mode mode" >&2
        exit 1
    fi
    "$work/$mode/TrimSmoke" "$work/$mode.db" "$mode" | tee "$work/run-$mode.log"
    if ! grep -Fxq "$expected" "$work/run-$mode.log"; then
        echo "Unexpected SQLite checksum in $mode mode" >&2
        exit 1
    fi
done
