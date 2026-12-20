# Middle tier client platforms

One round trip, run on every client platform of `Frelis.SPO.MiddleTier.Client`: open a remote ObjectSpace, create and commit a
`PlatformTicket` (the server assigns its number), read it back, and ask `outcome`. The projects are **not** in `FrankenSPO.slnx`
(they need workloads or a publish); the scripts in `scripts/platforms` build and run them.

| Project | What |
|---|---|
| `Platforms.Shared` | `PlatformRoundTrip` (the model is `PlatformTicket` in `samples/SpoExample.Module`, shared with all samples), trim and AOT analyzers on |
| `Platforms.Server` | a throwaway ASP.NET Core test server over SQLite (sample bearer scheme, never for real use) |
| `Platforms.Desktop` | console client; published trimmed and as native AOT by `publish-check.sh` |
| `Platforms.Wasm` | Blazor WebAssembly client; run in headless Chrome by `wasm-roundtrip.sh` |
| `Platforms.Android` | `net10.0-android` client; built by `android-build.sh`, run on a phone by hand (steps in the script header) |

```bash
scripts/platforms/publish-check.sh     # trimmed + AOT publish, 0 IL2xxx/IL3xxx warnings, both binaries run the round trip
scripts/platforms/wasm-roundtrip.sh    # needs the wasm-tools workload and Chrome or Chromium
scripts/platforms/android-build.sh     # needs the android workload; --aot for the AOT-compiled Release APK
```

The public Platform smoke workflow runs the browser round trip with the server bound to the runner's loopback interface.
`tests/PlatformSmoke/run.sh browser-remote` runs the same check. The Android sample keeps its runtime settings on the app project,
so the source generator and IDE code fixes build as ordinary .NET Standard libraries during the AOT publish.

Why a sample folder and not `tests/`: the projects are applications that a person can also start by hand, and
`Microsoft.AspNetCore.Components.WebAssembly` is a build-only package of the Blazor sample (no package reaches a shipped library).
