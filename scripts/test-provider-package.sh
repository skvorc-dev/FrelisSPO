#!/usr/bin/env bash
# Prove that somebody outside this repository can build a database provider from the packages alone: pack the
# solution, then build and run tests/PackageSmoke/ProviderAdapter and the packaged conformance suite against it.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."

scratch="$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/spo-provider-package.XXXXXXXX")"
trap 'rm -rf -- "$scratch"' EXIT
export MSBUILDDISABLENODEREUSE=1 DOTNET_CLI_USE_MSBUILD_SERVER=0

dotnet pack FrankenSPO.slnx -c Release -o "$scratch/packages" -p:RestoreLockedMode=true

# An own package folder and source mapping: every Frelis package comes from the pack above, never from a cache.
export NUGET_PACKAGES="$scratch/consumer-packages"
cat > "$scratch/nuget.config" <<'CONFIG'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="packages" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <fallbackPackageFolders>
    <clear />
  </fallbackPackageFolders>
  <packageSourceMapping>
    <packageSource key="local">
      <package pattern="Frelis.SPO" />
      <package pattern="Frelis.SPO.*" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
CONFIG

# Outputs go to the scratch folder. Leftovers of an earlier in-place build would be compiled in as sources.
rm -rf tests/PackageSmoke/ProviderAdapter/{bin,obj} tests/PackageSmoke/ProviderAdapter.Conformance/{bin,obj}
consumer=(-c Release --artifacts-path "$scratch/out" "-p:RestoreConfigFile=$scratch/nuget.config")

dotnet build tests/PackageSmoke/ProviderAdapter "${consumer[@]}"
dotnet run --project tests/PackageSmoke/ProviderAdapter --no-build -c Release --artifacts-path "$scratch/out"
dotnet test tests/PackageSmoke/ProviderAdapter.Conformance "${consumer[@]}"

# A project reference to a library would bypass the packages and still build.
python3 - "$scratch/out/obj" <<'CHECK'
import json
import pathlib
import sys

for project in ("ProviderAdapter", "ProviderAdapter.Conformance"):
    assets = json.loads((pathlib.Path(sys.argv[1]) / project / "project.assets.json").read_text(encoding="utf-8"))
    ours = {name: entry["type"] for name, entry in assets["libraries"].items() if name.startswith("Frelis.SPO")}
    local = sorted(name for name, kind in ours.items() if kind != "package")
    if not ours or local:
        sys.exit(f"{project} must take Frelis SPO from packages only; found {local or 'none'}.")
CHECK

echo "An outside provider builds from the packages alone and passes the packaged conformance suite."
