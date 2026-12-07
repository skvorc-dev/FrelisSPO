# FrankenSPO architecture overview: the 10.0 design

**Status: design spec for `10.0.0`.** Part of it is built and tested today; most of it is planned. Every page says
which is which. **Planned means unavailable:** a planned API cannot be used, and its shape may still change before its
step is built. The only statement of what works is the [feature manifest](../compatibility/features.json).

This is the entry point of the design spec. It shows how the parts of FrankenSPO fit together when `10.0.0` ships. The
rules themselves live in the numbered decisions (DECISIONS.md, cited as D-xx) and in
the step files of the plan (board, cited as step Fxx or card `P1.Fxx.n`). The spec links
to them and does not repeat them. Where the spec and a decision differ, the decision wins.

## How to read the status marks

| Mark | Meaning |
|---|---|
| **Available** | Built, tested on SQLite and PostgreSQL, and listed as `tested` in the feature manifest. |
| **Built, not declared** | Merged on `main`, but the feature manifest still says `planned` until the step's docs card records the evidence. Do not rely on it yet. |
| **Planned (step Fxx)** | Designed in the decisions and the step file. Not built. Unavailable. |
| **Later** | After `10.0.0` or only on real need. Not part of this spec beyond a mention. |

## What FrankenSPO is

A modular object-relational mapper for .NET 10 LTS and newer (D-103, D-116, D-118):

- **Everything on the class** (D-74). The mapping is the entity class and its attributes, read by a Roslyn source
  generator at build time. There is no context class, no model-building callbacks and no runtime reflection on the
  default path (D-101, D-107).
- **A unit of work called ObjectSpace.** It loads, tracks and saves objects, raises events, and commits all changes
  atomically through one fixed pipeline.
- **Fail closed.** A rule the provider cannot enforce is an error when the model is activated, never a silent no-op.
  Nothing is evaluated on the client behind the caller's back. Values are always SQL parameters and identifiers come
  from validated metadata.
- **Provider-neutral core.** SQLite, PostgreSQL and SQL Server are built here (D-95); every provider passes one shared
  conformance suite.
- **Business features built in, off by default where they cost something:** tenant and company isolation, security
  seams, audit trail, personal-data encryption, files, gap-free numbers.

FrankenSPO is not a UI framework, a remote server or a SaaS platform (D-74). Those build on it.

## The parts

```mermaid
flowchart TB
    subgraph build["Build time"]
        cls["Entity classes and attributes"] --> gen["Source generator and analyzers"]
        gen --> meta["Generated metadata, setters, typed readers and writers"]
    end
    subgraph start["Startup"]
        meta --> def["Model definition (provider-free)"]
        def --> layer["Data layer: provider, connection, enforcement"]
        layer --> act["Activation: capability, schema and rule checks"]
    end
    subgraph run["Run time"]
        act --> fac["ObjectSpace factory"]
        fac --> os["ObjectSpace: identity map, tracking, events"]
        os --> q["Query: one translator, one filter pipeline, one renderer"]
        os --> cp["Commit pipeline"]
        q --> prov["Provider: dialect, readers, writers"]
        cp --> prov
        prov --> db[("Database")]
    end
```

## Map of the pages

| Area | Page | Today |
|---|---|---|
| Entity classes, base classes, properties, inheritance, value types, indexes | [Entity model](entity-model.md) | Base classes and properties available; inheritance, value types, indexes planned |
| Keys | [Keys](keys.md) | Application-assigned single keys available; database-generated keys planned |
| Change tracking in the setter | [Tracking](tracking.md) | Available |
| ObjectSpace API, states, events, cancellation, nested and non-persistent ObjectSpaces | [ObjectSpace](objectspace.md) | CRUD with the older member names available; nested and non-persistent ObjectSpaces tested on SQLite (experimental) |
| The commit, phase by phase; sequential numbers; commit result | [Commit pipeline](commit-pipeline.md) | Saving passes and lifecycle hooks available (user guide: `site/hooks.md`); the rest planned |
| Transaction blocks, row locks, application-owned transactions | [Transactions and locks](transactions.md) | Available: one transaction per save, transaction blocks, row locks, typed lock errors and retry (experimental) |
| References, collections, loading | [Associations](associations.md) | Explicit loading available; live collections and lazy loading planned |
| LINQ subset, `SpoFilter`, `FindObject`, list helpers, views, raw SQL, bulk calls | [Query](query.md) | LINQ subset available; the rest planned |
| The rules every query obeys | [Query and security contract](query-security.md) | Available |
| Execution context | [Execution context](execution-context.md) | Experimental shape available; final shape planned |
| Seams, tenant and company mode, global filters, users and roles | [Security and tenancy](security-and-tenancy.md) | Planned |
| Audit trail, personal-data encryption, request helpers | [Audit and personal data](audit-and-personal-data.md) | Basic row stamps and personal-data encryption built; the audit trail and request helpers planned |
| Files and images | [Files](files.md) | Planned |
| Statement and query cache, batching, benchmarks, speed gate | [Caching and speed](performance.md) | Typed readers and the speed gate available; caches planned |
| Logging, spans, metrics, retry | [Diagnostics and resilience](diagnostics.md); [site: diagnostics](../../site/diagnostics.md), [site: resilience](../../site/resilience.md) | Trace, logger, spans, metrics, transient errors and block retries available (experimental); retries of whole reads and commits planned |
| Provider contract, the three providers, conformance suite | [Providers](providers.md) | SQLite and PostgreSQL available; SQL Server planned |
| Which open-source sources the SQL Server provider draws on | [SQL Server port map](sql-server-port-map.md) | Map written; the provider is planned |
| Schema modes, migrations, scripts | [Schema migrations](migrations.md) | Runner, adoption and the scaffolder (C# and script) available; the script API for a live database planned |
| Moving from an existing database | [Existing databases](existing-databases.md) | Column and format mapping available; legacy forms planned |
| Assemblies, packages, modules, data layers, tooling | [Modules and packages](modules.md) | Five assemblies, data layers and the Hosting package available; more packages planned |
| What `10.0.0-preview.1` and `10.0.0` must prove | [Release readiness](release-readiness.md) | Planned |
| Middle tier: the remote ObjectSpace in `Frelis.SPO.MiddleTier` and `Frelis.SPO.MiddleTier.Client`, in this repository (D-161) | [Remote access](remote-access.md), [site: middle tier](../../site/middle-tier.md) | Experimental, in `0.1.0-alpha.4.2` |
| Web API: OData v4 and GraphQL (after preview.1, D-150) | [Remote access](remote-access.md) | Planned |

## The commit pipeline in one picture

Every `CommitChanges` runs the same phases in the same order. The detail, the error codes and the state after a
failure are on the [commit pipeline](commit-pipeline.md) page. Boxes marked with a step are planned; the others are
built (see that page for which are declared).

```mermaid
flowchart TD
    A["CommitChanges"] --> B["Phase 1: pending set fixed<br/>Committing event, may exclude objects (F5)"]
    B --> C["Phase 2: saving passes, no transaction<br/>OnSaving and OnDeleting, up to 10 passes<br/>rejections collected"]
    C --> D["Stage out: file content to stores outside the database (F5d)"]
    D --> E["Phase 3: transaction opens<br/>or a savepoint inside a block (F7)"]
    E --> F["Row locks asked for by server hooks (F7)"]
    F --> G["Sequential numbers (F8)"]
    G --> H["OnSavingServer: own object only"]
    H --> I["Permission re-check (F14), write gate (F10)"]
    I --> J["Phase 4: statements in reference order<br/>encryption of protected fields (F16), batches (F6)"]
    J --> K["Audit entries (F15)"]
    K --> L["Commit result built (F11)<br/>last cancellation point"]
    L --> M{"COMMIT"}
    M -- "committed" --> N["Phase 5: tracking accepted<br/>server-set values applied (F11)"]
    N --> O["OnSaved and OnDeleted, all run<br/>ObjectSaved, ObjectDeleted, Committed events (F5)"]
    O --> P["Returns the commit result (F11)"]
    M -- "definite failure" --> R["Rollback: nothing written<br/>objects stay changed and tracked<br/>CommitFailed or CommitCancelled (F5)"]
    M -- "outcome unknown" --> U["Uncertain-commit error SPO1014<br/>the ObjectSpace is discarded"]
    C -- "rejection, pass limit, cancellation" --> R
    H -- "rejection" --> R
    I -- "denied" --> R
    J -- "constraint, conflict, lock error" --> R
```

## Rules that hold everywhere

1. **Values are parameters; identifiers come from metadata** ([query and security contract](query-security.md),
   D-32, D-105).
2. **No silent client-side evaluation.** A query that cannot be translated fails with a typed error that names the
   operator and carries no SQL text and no values (D-32).
3. **Fail closed at activation** (D-33, D-39, D-88). Activation is building the compiled model at startup; capability,
   schema and rule checks run then.
4. **One path for each job.** One keyed-load path for every load (step F5c), one filter pipeline for every read and
   write (step F10), one translator and one renderer for every query form (step F18), one commit pipeline for every
   save. A feature that would need a second path is refused.
5. **Off means off.** A mode that is not switched on adds no column, no predicate and no cost; the golden SQL of a
   model without it stays byte-identical (steps F10, F2b, F5d, F15, F20).
6. **No reflection and no runtime code emission on the default path** (D-101, D-107).
7. **Typed errors with stable codes** (D-42): `SPO0001`–`SPO0999` are build diagnostics, `SPO1001` and up are runtime
   errors, listed in [error codes](../error-codes.md). Messages exist in four languages (D-41).
8. **Sync and async for every call that touches the database** (D-81); a sync call is real sync code.
9. **Minimal dependencies** (D-102, D-111): `Abstractions` and `Core` reference no package.

## Order of work and releases

The steps run in the order of the board (D-109, D-114, D-118). Development builds are
`0.1.0-alpha.N` on GitHub only: `alpha.2` after step F5, `alpha.3` after F11, `alpha.4` after F18. The first NuGet
package is `10.0.0-preview.1`, after step F24; the first production release is `10.0.0` (D-116, D-140). See
[release readiness](release-readiness.md) and the [roadmap](../ROADMAP.md).

## After 10.0.0

Not part of this spec: providers for MySQL and MariaDB, Oracle and IBM Db2 (D-126); an optional outbox package,
full-text search, per-property value converters, a change feed and translatable data fields (D-141); stored
procedures, data seeding and query tags (D-120); JSON columns, composite keys as a mapping for existing databases and a
caching data layer on real need (D-118); the web endpoint companions (OData v4 and GraphQL, after preview.1, D-150); the remote
ObjectSpace is the middle tier, experimental since `0.1.0-alpha.4.2` (D-161).
