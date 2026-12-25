#!/usr/bin/env bash
# Install the packaged MCP tool into a scratch folder and run scripts/test_mcp_tool.py against it, with nothing skipped.
# Pass a folder that already holds the packed Frelis.SPO.Mcp package, or none to pack it here.
set -euo pipefail
packages="${1:+$(realpath -- "$1")}"
cd "$(dirname "${BASH_SOURCE[0]}")/.."

scratch="$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/spo-mcp-package.XXXXXXXX")"
trap 'rm -rf -- "$scratch"' EXIT
export MSBUILDDISABLENODEREUSE=1 DOTNET_CLI_USE_MSBUILD_SERVER=0

if [ -z "$packages" ]; then
  packages="$scratch/packages"
  dotnet pack src/Frelis.SPO.Mcp -c Release -o "$packages" -p:RestoreLockedMode=true
fi
dotnet build scripts/fixtures/mcp-model -c Release -p:RestoreLockedMode=true
dotnet build samples/SpoExample.Console -c Release -p:RestoreLockedMode=true

# The tool package is the only source, and the package folder is new: an earlier build of the same version is never installed.
version="$(sed -n 's:.*<VersionPrefix>\(.*\)</VersionPrefix>.*:\1:p' Directory.Build.props)"
suffix="$(sed -n 's:.*<VersionSuffix>\(.*\)</VersionSuffix>.*:\1:p' Directory.Build.props)"
cat > "$scratch/nuget.config" <<CONFIG
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="$packages" />
  </packageSources>
</configuration>
CONFIG
NUGET_PACKAGES="$scratch/tool-packages" dotnet tool install Frelis.SPO.Mcp --version "$version${suffix:+-$suffix}" \
  --tool-path "$scratch/tool" --configfile "$scratch/nuget.config"

python3 scripts/test_mcp_tool.py "$scratch/tool/frelis-spo-mcp" --require-all \
  --sample samples/SpoExample.Console/bin/Release/net10.0/SpoExample.Console.dll \
  --invalid-model scripts/fixtures/mcp-model/bin/Release/net10.0/McpFixtures.dll
