# Platforms: desktop, server, mobile and browser

<!-- spo-feature: middle_tier, browser_local_sqlite, trimming_aot -->
Available since `0.1.0-alpha.4.2`. Current pre-release: `0.1.0-alpha.10`.

Pick your platform to see what is checked there and what is not. "Not checked" does not mean that it fails; it means that nothing in the
repository shows that it works. Everything here is a pre-release.

| Platform | Local database | Middle-tier client | How it is checked |
|---|---|---|---|
| Linux | SQLite; PostgreSQL and SQL Server servers | Yes | Build and tests in CI; live PostgreSQL and SQL Server suites; trimmed and Native AOT smoke on x64 |
| Windows | SQLite | Yes | Build and tests in CI |
| macOS | SQLite | Yes | Build and tests in CI |
| Android | SQLite (experimental scope) | Yes, async only | Trimmed Release app in an x64 emulator; the client run on a phone is manual |
| iOS | No support claim | No support claim | Advisory simulator check |
| Browser (Blazor WebAssembly) | SQLite, experimental | Yes, async only | Headless Chrome or Chromium |

The **Platform smoke** workflow (Android, iOS and browser) is advisory. It runs in the public repository.

## Windows, Linux and macOS

The public CI builds the solution and runs its tests on each of the three systems. The live PostgreSQL and SQL Server suites, and the
package smoke tests, run on Linux only. Trimming and Native AOT are checked on `linux-x64` only; publishing for Windows or macOS that way
is not checked. See [Trimming and Native AOT](aot.md).

**Desktop apps.** The library is checked from tests and console programs. No desktop user-interface framework (WPF, Windows Forms, .NET
MAUI, Avalonia, Uno Platform) is checked. For an app that ships with a SQLite file, see [Shipping an app on SQLite](shipping-sqlite-apps.md).
A network share is not a safe place for that file; use a server database.

**Server.** The ASP.NET Core middle-tier server is covered by the tests, and Blazor Server is an ordinary server-side client: see
[Middle tier](middle-tier.md). For the database, see [PostgreSQL](postgresql.md) and [SQL Server](sql-server.md).

## Android

For app storage, startup and on-device migrations, see [SQLite in a .NET MAUI app](mobile.md).

The smoke app creates a SQLite database, saves, queries, pages, updates and deletes rows with the async calls, and compares a checksum of the
result. It is a trimmed Release build without AOT, for `android-x64`, run in an emulator with API level 36.

Not checked: ARM devices and other API levels for local SQLite, AOT builds of the local database app, synchronous calls on the local
database, and any user-interface framework. The separate middle-tier sample builds for Android, also with AOT
(`scripts/platforms/android-build.sh --aot`), but CI does not build or run it.

## iOS

There is no iOS support claim. An advisory check builds the smoke app with Native AOT and runs it on the arm64 simulator of iOS 27.0, with the
same SQLite steps and checksum as Android. It passes in the public repository since December 2026. Devices are
not checked. Details are in [Trimming and Native AOT](aot.md#ios-simulator-smoke).

## Browser (WebAssembly)

Start with the [middle tier](middle-tier.md). [In the browser](browser.md) describes both ways, the limits and the measurements.

### Where the SQLite file lives

A local SQLite database is **in memory** unless your app keeps it in browser storage. A file path in the app points into WebAssembly's own
file system, which is gone after a page reload. The checked way to keep data in a Blazor app is a whole-file snapshot to the origin private
file system (OPFS):

1. Use a file connection string with `Pooling=False`, for example `Data Source=app.db;Pooling=False`.
2. At startup, read the snapshot from OPFS through JavaScript interop and, if there is one, write it to that path before you open an
   ObjectSpace.
3. After saving, dispose the ObjectSpace so the connection closes, read the file bytes, and write them to OPFS.

Frelis SPO does not do this for you. The [Browser.Sqlite sample](https://github.com/skvorc-dev/FrelisSPO/tree/main/samples/Browser.Sqlite)
has the code (`SqliteChecks.cs` and `wwwroot/storage.js`). Changes made after the last snapshot are lost on a reload. It is checked for a small
database in one tab of Chromium. Two tabs, a database that lives directly in OPFS, and migrations in the browser are not checked.

**Uno Platform:** nothing is checked, neither local SQLite nor the middle-tier client.

### No threads by default

A standard WebAssembly app runs on one thread, so it cannot block while it waits:

- A synchronous call that touches the database, such as `CommitChanges`, `GetObjectByKey`, enumerating a query or a lazy read, throws
  `SPO1091`, which names the async form. The analyzer warning `CA1416` shows most of these at build time. Use the `...Async` calls. The check
  looks for a browser host, not for threads; a multithreaded WebAssembly build is not checked.
- Several ObjectSpaces are fine, and each serves one flow at a time. They do not run in parallel: the SQLite driver runs its async methods
  synchronously in the browser, so a long query blocks the page and `Task.WhenAll` gives local queries no speed-up. Keep the database small.

On Android and iOS the **middle-tier client** also refuses synchronous calls with `SPO1091`. Use the async calls on phones too.

## Trimming settings

| Platform | Settings in the checked projects |
|---|---|
| Desktop and server | `PublishTrimmed` or `PublishAot` with a `RuntimeIdentifier`; checked on `linux-x64` |
| Android | `PublishTrimmed` in Release; the middle-tier sample can add `RunAOTCompilation` |
| Browser | Blazor trims on publish; local SQLite also needs the `wasm-tools` workload and `WasmBuildNative`; `RunAOTCompilation` is optional |
| iOS | `PublishAot`, in the advisory simulator check |

The browser samples also set `InvariantGlobalization`; other globalization settings are not checked. A local SQLite publish for the browser
shows `WASM0001` warnings from the native SQLite package; the checked paths do not use those two functions. Which packages the trim and AOT
smoke covers is listed in [Trimming and Native AOT](aot.md#verified-package-coverage).

## Local database or middle tier?

Choose the [middle-tier client](middle-tier.md) when:

- the app runs in a browser (the usual choice there);
- several users or devices share the data;
- the server must enforce permissions, or the database password must stay off the device;
- you need a PostgreSQL or SQL Server database from a phone or a browser.

Choose a local SQLite database when the data belongs to one computer or device and the app must work without a server. Read
[In the browser](browser.md) first if that device is a browser.
