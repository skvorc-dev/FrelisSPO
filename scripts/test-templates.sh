#!/usr/bin/env bash
# Packs the templates and the SQLite app's packages into a private feed, then exercises them with dotnet new.
set -euo pipefail

cd "$(dirname "$0")/.."
scratch="$(mktemp -d "${TMPDIR:-/tmp}/spo-template-gate.XXXXXXXX")"
trap 'rm -rf -- "$scratch"' EXIT
feed="$scratch/feed"
mkdir -p "$feed"

dotnet build src/Frelis.SPO.Provider.SQLite -c Release -m:1 -p:RestoreLockedMode=true
for package in Frelis.SPO.Abstractions Frelis.SPO.Core Frelis.SPO.Provider.SQLite; do
    dotnet pack "src/$package" --no-build -c Release -o "$feed" -m:1
done
dotnet pack templates/Frelis.SPO.Templates.csproj -c Release -o "$feed" -m:1 -p:RestoreLockedMode=true
dotnet test tests/Frelis.SPO.Tests.Templates -c Release -m:1 -p:RestoreLockedMode=true --blame-hang-timeout 2m

# A separate cache forces the generated project to take all Frelis packages from this run's feed.
export NUGET_PACKAGES="$scratch/consumer-packages"
cat > "$scratch/nuget.config" <<'CONFIG'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local">
      <package pattern="Frelis.SPO.*" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
CONFIG

cd "$scratch"
template_new() {
    dotnet new "$@" --no-update-check --debug:custom-hive "$scratch/hive"
}

dotnet new install "$feed"/Frelis.SPO.Templates.*.nupkg --debug:custom-hive "$scratch/hive"
app="Example.Shop-Preview"
template_new spo-app -n "$app" -o "$app"
cd "$app"
dotnet restore --configfile "$scratch/nuget.config" -p:DisableImplicitLibraryPacksFolder=true
dotnet build --no-restore -c Release -m:1 -warnaserror
output="$(dotnet run --no-build -c Release)"
printf '%s\n' "$output"
[[ "$output" == "Saved and reloaded: Your first note" ]]
test -s Example_Shop_Preview.db

# The sample entity name differs from the root of both of these project namespaces.
for project in Note Note.Notes; do
    (
        cd "$scratch"
        template_new spo-app -n "$project"
        cd "$project"
        dotnet restore --configfile "$scratch/nuget.config" -p:DisableImplicitLibraryPacksFolder=true
        dotnet build --no-restore -c Release -m:1 -warnaserror
        output="$(dotnet run --no-build -c Release)"
        printf '%s\n' "$output"
        [[ "$output" == "Saved and reloaded: Your first note" ]]
        test -s "${project//./_}.db"
    )
done

# The guide reserves TextNote because its root namespace would shadow the entity.
(
    cd "$scratch"
    template_new spo-app -n TextNote
    cd TextNote
    dotnet restore --configfile "$scratch/nuget.config" -p:DisableImplicitLibraryPacksFolder=true
    if dotnet build --no-restore -c Release -m:1 -warnaserror > "$scratch/text-note-build.log" 2>&1; then
        echo "Expected the TextNote project namespace to shadow the sample entity." >&2
        exit 1
    fi
    grep -F 'Program.cs(' "$scratch/text-note-build.log" | grep -F 'error CS0118:'
)

cp spo-ids.json "$scratch/original-registry.json"
template_new spo-module -n Sales
template_new spo-entity -n DefaultEntity
for base in base lite full; do
    for key in guid string int long; do
        template_new spo-entity -n "${base}_${key}" --base "$base" --key "$key"
    done
done
cmp spo-ids.json "$scratch/original-registry.json"

# Enforce detects a newly added item immediately. Off lets the same project compile the entire item matrix.
if dotnet build --no-restore -c Release -m:1 -warnaserror > "$scratch/registry-build.log" 2>&1; then
    echo "Expected the registry to report the new entities." >&2
    exit 1
fi
if ! grep -F 'error SPO0194' "$scratch/registry-build.log" >/dev/null; then
    cat "$scratch/registry-build.log" >&2
    exit 1
fi
dotnet build --no-restore -c Release -m:1 -warnaserror -p:SpoIdRegistry=Off

# A second app must get a different entity ID. Both app and item rules are exercised by the package's snapshots.
cd "$scratch"
template_new spo-app -n AnotherApp -o AnotherApp
if diff -q <(sed -n 's/.*"id":"\([^"]*\)".*/\1/p' "$app/spo-ids.json") \
           <(sed -n 's/.*"id":"\([^"]*\)".*/\1/p' AnotherApp/spo-ids.json) >/dev/null; then
    echo "Two instances of the app template have the same entity ID." >&2
    exit 1
fi
echo "Template package, snapshots, app save and item builds passed."
