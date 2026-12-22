# Trimming and Native AOT

<!-- spo-feature: trimming_aot -->
Available since `0.1.0-alpha.7`. Current pre-release: `0.1.0-alpha.7`.

The package support below is available since `0.1.0-alpha.7`.

## Verified package coverage

| Packages | Linux x64 package smoke |
| --- | --- |
| Abstractions, Core, Hosting, SQLite provider | Full trimming and Native AOT. The SQLite model creates and upgrades its database, and saves and reloads data. |
| Security | Full trimming and Native AOT. The smoke seeds a code-defined role, creates a built-in user and signs in with a password. Passkey, second-factor and external sign-in code is not run by the smoke; the package's own trim and Native AOT analyzers cover it. |
| PostgreSQL provider with Npgsql | Full trimming and Native AOT. Resolving the provider factory builds its data source locally. Live queries belong to the separate provider gate. |

The smoke uses .NET 10 on `linux-x64`. The library projects above enable the trim and Native AOT
analyzers. The live PostgreSQL and SQL Server suites run in the provider gate. Android, iOS,
WebAssembly and additional runtime identifiers are tracked separately.

## Android and WebAssembly smoke checks

The public repository's **Platform smoke** workflow is configured to install and launch a trimmed Release APK in an Android x64
emulator and run trimmed Blazor WebAssembly in headless Chrome with both interpreted and AOT builds. Both platforms run the
same SQLite scenario and must report the checksum of its committed rows, projection and second page. Chrome also runs a remote ObjectSpace round trip against a loopback sample
server. Both platform jobs passed their build and checksum checks in two public PR runs on 2026-12-21 ([first run](https://github.com/skvorc-dev/FrelisSPO/actions/runs/50842545449), [second run](https://github.com/skvorc-dev/FrelisSPO/actions/runs/50863712540)). Required-check configuration is managed separately.

To run the checks locally, install the `android` and `wasm-tools` workloads, start an Android x64 emulator and set `ANDROID_SERIAL`
if ADB sees more than one device. Use the same `SPO_PLATFORMS_WORK` directory for the Android build and run.

```bash
export SPO_PLATFORMS_WORK="$(mktemp -d)"
bash tests/PlatformSmoke/run.sh android-build
bash tests/PlatformSmoke/run.sh android-run
bash tests/PlatformSmoke/run.sh browser
bash tests/PlatformSmoke/run.sh browser-remote
```

The separate middle-tier Android sample builds an AOT APK with `scripts/platforms/android-build.sh --aot`.

## iOS simulator smoke

The public **Platform smoke** workflow also defines an advisory iOS arm64 simulator check. It builds the shared SQLite smoke app with Native AOT and the UIKit scene lifecycle on Xcode 27.0, using the same checksum as Android and WebAssembly. The build rejects trimming or AOT warnings, and the simulator app checks that dynamic code is unavailable before saving and reading the SQLite fixture.

The first run is pending the reviewed, simulator-target NuGet lock file. The separate manual **iOS smoke lock bootstrap** workflow produces only that lock file as an artifact; the regular iOS job waits for it to be committed and thereafter always restores in locked mode. No iOS simulator build or run has been verified locally on Linux. Platform smoke checks remain advisory until their public runs satisfy the acceptance criteria.

## Run the Linux smoke test

Run this script from the source worktree on Linux x64 with the .NET SDK selected by
`global.json`, a native C toolchain and the zlib development files.

```bash
scripts/platforms/trim-smoke.sh
```

The script packs the libraries into a local NuGet feed, builds a package consumer with full trimming,
and builds it again with Native AOT. Each executable creates a temporary SQLite database, applies an
upgrade, and prints the checksum of its results. The script compares both results to the expected
checksum and fails on publishing warnings. Read the output path printed by the script for its logs and
executables. Set `SPO_TRIM_SMOKE_SCRATCH` to choose their parent directory.

The smoke model saves and reloads a class hierarchy, runs a saving hook, follows an association, and
reads a database view. Its queries page a filter parsed from text and exercise generated and
metadata-bound projections and a grouped result. Generated projections of non-null scalar columns can read
through typed column getters directly, without allocating an argument array or boxing each value. The same
projection works through boxed rows when a typed reader cannot be used. It also reads a protected field and a database-backed
file, and checks a permission against a code-defined role.

See the platform prerequisites and publishing options in the [.NET Native AOT guide](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/).

The C# compiler can emit `IL2026` at publication for expression trees that construct an anonymous
type or use a property initializer. The smoke keeps the generated and application accessors reachable
for those shapes and scopes the linker annotations to the methods that declare them. A selector that
calls a named result constructor is also available for application queries.
