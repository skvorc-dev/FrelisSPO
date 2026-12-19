# Browser-local SQLite spike

This standalone Blazor WebAssembly sample opens a local Frelis SPO ObjectSpace over SQLite. A loopback static server delivers its published files for the browser checks. The page makes no ObjectSpace calls to a server.

## Run the checks

Install the .NET 10 SDK, its `wasm-tools` workload, Node.js 22 or later, and Chrome or Chromium. [Blazor WebAssembly build tools](https://learn.microsoft.com/aspnet/core/blazor/webassembly-build-tools-and-aot?view=aspnetcore-10.0)

```bash
dotnet workload install wasm-tools
scripts/platforms/wasm-sqlite.sh
```

Set `CHROME` to select a browser executable. The script prints the directory where it saves the trimmed publish log and browser results. To try the AOT build, run `SPO_WASM_AOT=1 scripts/platforms/wasm-sqlite.sh`.

The SQLite provider brings in SQLitePCLRaw's native archive as a `NativeFileReference` for `browser-wasm`. The app requests a native relink with `WasmBuildNative`. [Blazor WebAssembly native dependencies](https://learn.microsoft.com/aspnet/core/blazor/webassembly-native-dependencies?view=aspnetcore-10.0)

## What the checks exercise

- The SQLite provider opens its native driver, refuses an invalid foreign key, and reads the SQLite version.
- The shared platform case creates a temporary database and commits three rows. It filters and sorts committed rows in SQL,
  checks a named projection and the second page, updates and deletes a row, then verifies the committed rows from a fresh
  ObjectSpace. It uses the async commit, key-lookup and query APIs. The public workflow compares its checksum with the Android fixture.
- The sync probe verifies the existing `SPO1091` browser refusal independently on commit, key lookup and LINQ enumeration. It also checks that the refused commit wrote no row.
- The persistence probe closes its unpooled SQLite connection, copies the database file to the origin private file system (OPFS), reloads the same page, restores the bytes into WebAssembly's file system, and reads the previously committed row. The OPFS API stores the snapshot, and SQLite uses its ordinary file system inside WebAssembly. [Origin private file system](https://developer.mozilla.org/en-US/docs/Web/API/StorageManager/getDirectory)

The SQLite driver executes its ADO.NET async methods synchronously. The async probe verifies the ObjectSpace API path. [Microsoft.Data.Sqlite async behavior](https://learn.microsoft.com/dotnet/standard/data/sqlite/async)

The browser script fails when a database check fails or when a saved snapshot fails verification after reload. It reports an unavailable OPFS probe separately.

## Observed results

| Check | Observed result |
| --- | --- |
| Stock SQLite provider | `EntryPointNotFoundException: sqlite3_db_config` on connection open. |
| Provider with the browser connection fix | Linked SQLite 3.53.3 opened locally. The provider enabled and verified foreign keys, and an orphan insert returned `SQLITE_CONSTRAINT_FOREIGNKEY` (787). The browser uses a PRAGMA because the WebAssembly runtime does not expose the variadic `sqlite3_db_config` entry point. |
| Async ObjectSpace | Create, commit, fresh key read, update, LINQ filter and sort, and deletion all passed against a named in-memory database. |
| Sync database calls | Commit, key lookup and LINQ enumeration each returned `SPO1091` with the corresponding async method in the message. The sample verified that the refused commit wrote no row. |
| OPFS | The first page saved a database snapshot and the reloaded page restored and read the previously committed row. |
| Trimmed publish | The Frelis SPO libraries emitted no IL2xxx or IL3xxx warnings. The native linker emitted `WASM0001` for SQLitePCLRaw's variadic `sqlite3_config` and `sqlite3_db_config` imports. The tested browser paths avoid both imports. |

The snapshot path copies the full database after SQLite closes it. It exercises reload recovery for a small, single-tab database. A live OPFS-backed SQLite database, concurrent writers, and migrations in the browser need separate verification.

## Measurements

Measured on Linux x64 with .NET SDK 10.0.115, WebAssembly runtime pack 10.0.12, and headless Chrome 158.0.8127.107. The compressed size sums the 68 Brotli assets in the published `_framework` directory. Startup runs from navigation to the first Blazor render. Completion includes the first-page database probes and saving the OPFS snapshot.

| Build (three fresh Chrome profiles each) | Compressed bytes | Startup | Checks complete |
| --- | ---: | ---: | ---: |
| Trimmed, interpreted | 3,206,858 | 1,466 ms median (1,465–1,491 ms) | 2,835 ms median (2,810–2,962 ms) |
| Trimmed, AOT | 7,552,164 | 2,872 ms median (1,953–4,013 ms) | 4,581 ms median (3,709–6,571 ms) |

AOT passed the same browser checks and reload test. Its sync readout omitted the three synchronous method labels while preserving each `SPO1091` code and async method suggestion. AOT produced the same SQLitePCLRaw `WASM0001` warnings and no Frelis SPO IL2xxx or IL3xxx warnings.

## Recommendation

The existing SQLite provider works for the tested async-only Chromium scenario with the browser connection fix. Start with the trimmed, interpreted build and a small, single-tab workload. Use explicit OPFS snapshots when a whole-file copy is acceptable. Add browser coverage and verify the storage and concurrency model before extending the support scope.
