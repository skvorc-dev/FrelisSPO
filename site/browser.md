# In the browser (WebAssembly)

<!-- spo-feature: browser_local_sqlite -->
Available since `0.1.0-alpha.5`. Current pre-release: `0.1.0-alpha.10`.

**Experimental.** Two ways run in Blazor WebAssembly today: a **remote ObjectSpace** through the [middle tier](middle-tier.md), and a
**local SQLite database** inside the browser, with no server. The second is new and checked for a narrow case; read the limits below.

## Remote ObjectSpace (middle tier)

`Frelis.SPO.MiddleTier.Client` opens an ObjectSpace whose calls go over HTTP and JSON to a server that owns the database. The same model
classes run on the client. See [Middle tier](middle-tier.md); the sample is
[`samples/MiddleTier.Platforms/Platforms.Wasm`](https://github.com/skvorc-dev/FrelisSPO/tree/main/samples/MiddleTier.Platforms).

## Local SQLite in the browser

The SQLite provider runs inside the WebAssembly app: the database lives in the browser, and no ObjectSpace call leaves the page. This
suits an app that works offline or keeps a small local store.

```csharp
var model = new SpoModelBuilder().AddModule<ShopModule>().Build(new SqliteProvider());

// A named in-memory database, shared by the ObjectSpaces of this page; no connection pool in the browser.
const string Local = "Data Source=shop;Mode=Memory;Cache=Shared;Pooling=False";

await using var space = model.OpenObjectSpace(Local);
var customer = space.CreateObject<Customer>();
customer.Name = "Ada Lovelace";
await space.CommitChangesAsync();          // in the browser, only the async forms run
```

**Setup.** Install the `wasm-tools` workload and let the app relink natively (`<WasmBuildNative>true</WasmBuildNative>`); the SQLite
provider then links SQLite's native library into the app. The sample
[`samples/Browser.Sqlite`](https://github.com/skvorc-dev/FrelisSPO/tree/main/samples/Browser.Sqlite) shows the project file, and
`scripts/platforms/wasm-sqlite.sh` builds it and runs its checks in headless Chrome or Chromium.

**What is checked** (in Chromium, trimmed builds, interpreted and AOT):

- Create, commit, read by key, update, a LINQ filter, sort, named projection and second page in SQL, and delete, with the async calls.
- Foreign keys are enforced: an insert that points at a missing row is refused.
- A sync database call (`CommitChanges`, `GetObjectByKey`, enumerating a query) is refused with `SPO1091`, which names the async form,
  and writes nothing.
- A database copied to the browser's private file system (OPFS) after closing it is restored and read after a page reload.
- The Frelis SPO libraries give no trimming or AOT warnings.

**Startup measurements before the shared checksum check** (one Linux machine, headless Chrome, three fresh profiles each):

| Build | Download (compressed) | Start to first render |
|---|---:|---:|
| Trimmed, interpreted | 3.2 MB | 1.5 s |
| Trimmed, AOT | 7.6 MB | 2.9 s |

Start with the interpreted build: it is smaller and starts faster.

**Limits, not checked yet:**

- **Storage:** a named in-memory database (keep one ObjectSpace open so it stays alive), or a whole-file snapshot to OPFS that the app saves and restores itself. A database that lives
  directly in OPFS, and migrations in the browser, are not checked.
- **One tab:** two tabs writing the same database are not checked.
- **Browsers:** checked in Chromium only.
- **Async only:** the SQLite driver runs its async methods synchronously inside the browser, so a long query still blocks the page
  thread; keep the local database small.

The public repository's **Platform smoke** workflow is configured to run trimmed interpreted and AOT builds in headless Chrome and
compare their SQLite checksums with the same fixture used on Android. A separate step starts the sample server and runs the middle-tier browser
round trip. Both platform checks passed twice on 2026-12-21; see [Trimming and Native AOT](aot.md#android-and-webassembly-smoke-checks) for the runs.
