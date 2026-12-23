# Frelis SPO architecture overview: the 10.0 design

**Status: design spec for `10.0.0`.** Much of it is built and tested today, much of it only experimentally; parts are still
planned. **Planned means unavailable:** a planned API cannot be used, and its shape may still change. The only statement of
what works is the [feature manifest](../compatibility/features.json).

This is the entry point of the design spec. It shows how the parts of Frelis SPO fit together when `10.0.0` ships.

## How to read the status marks

| Mark | Meaning |
|---|---|
| **Available** | Built, tested on SQLite and PostgreSQL, and listed as `tested` in the feature manifest. |
| **Built, not declared** | Merged on `main`, but the feature manifest still says `planned` until the evidence is recorded. Do not rely on it yet. |
| **Planned** | Designed, not built. Unavailable. |
| **Later** | After `10.0.0` or only on real need. Not part of this spec beyond a mention. |

## What Frelis SPO is

A modular object-relational mapper for .NET 10 LTS and newer:

- **Everything on the class**. The mapping is the entity class and its attributes, read by a Roslyn source
  generator at build time. There is no context class, no model-building callbacks and no runtime reflection on the
  default path.
- **A unit of work called ObjectSpace.** It loads, tracks and saves objects, raises events, and commits all changes
  atomically through one fixed pipeline.
- **Fail closed.** A rule the provider cannot enforce is an error when the model is activated, never a silent no-op.
  Nothing is evaluated on the client behind the caller's back. Values are always SQL parameters and identifiers come
  from validated metadata.
- **Provider-neutral core.** SQLite, PostgreSQL and SQL Server are built here; every provider passes one shared
  conformance suite.
- **Business features built in, off by default where they cost something:** tenant and company isolation, security
  seams, audit trail, personal-data encryption, files, gap-free numbers.

Frelis SPO is not a UI framework, a remote server or a SaaS platform. Those build on it.

## The parts

```mermaid
flowchart TB
    subgraph build["Build time"]
        cls["Entity classes and attributes"] --> gen["Source generator and analyzers"]
        gen --> meta["Generated metadata, special property bodies, typed readers and writers"]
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
| Public API compatibility | [Preview.1 API inventory](api-review-10.0.md) | Review draft for the owner’s lock decision |
| Entity classes, base classes, properties, inheritance, value types, indexes | [Entity model](entity-model.md) | Available; inheritance, value types and indexes experimental |
| Keys | [Keys](keys.md) | Application-assigned single keys available; database-generated keys experimental |
| Change tracking in the setter | [Tracking](tracking.md) | Available |
| ObjectSpace API, states, events, cancellation, nested and non-persistent ObjectSpaces | [ObjectSpace](objectspace.md) | Available; nested and non-persistent ObjectSpaces tested on SQLite (experimental) |
| The commit, phase by phase; sequential numbers; commit result | [Commit pipeline](commit-pipeline.md) | Built; later phases experimental |
| Transaction blocks, row locks, application-owned transactions | [Transactions and locks](transactions.md) | Available: one transaction per save, transaction blocks, row locks, typed lock errors and retry (experimental) |
| References, collections, loading | [Associations](associations.md) | Available |
| LINQ subset, `SpoFilter`, `FindObject`, list helpers, views, raw SQL, bulk calls | [Query](query.md) | LINQ subset available; the rest experimental |
| The rules every query obeys | [Query and security contract](query-security.md) | Available |
| Execution context | [Execution context](execution-context.md) | Available |
| Seams, tenant and company mode, global filters, users and roles | [Security and tenancy](security-and-tenancy.md) | Experimental; built-in sign-in planned |
| Dependency review for optional built-in sign-in | [Security dependencies](security-dependencies.md) | Experimental |
| Audit trail, personal-data encryption, request helpers | [Audit and personal data](audit-and-personal-data.md) | Experimental |
| Files and images | [Files](files.md) | Experimental |
| Statement and query cache, batching, benchmarks, speed gate | [Caching and speed](performance.md) | Typed readers, caches, batches and the speed gate available |
| Logging, spans, metrics, retry | [Diagnostics and resilience](diagnostics.md); [site: diagnostics](../../site/diagnostics.md), [site: resilience](../../site/resilience.md) | Trace, logger, spans, metrics, transient errors and block retries available (experimental); retries of whole reads (experimental) |
| Provider contract, the three providers, conformance suite | [Providers](providers.md) | SQLite and PostgreSQL available; SQL Server in development |
| Which open-source sources the SQL Server provider draws on | [SQL Server port map](sql-server-port-map.md) | Map written; the provider is in development |
| Schema modes, migrations, scripts | [Schema migrations](migrations.md) | Runner, adoption and the scaffolder (C# and script) available; the script API for a live database planned |
| Moving from an existing database | [Existing databases](existing-databases.md) | Column and format mapping available; some legacy forms experimental, others planned |
| Assemblies, packages, modules, data layers, tooling | [Modules and packages](modules.md) | Packages built from source; nothing on NuGet |
| What `10.0.0-preview.1` and `10.0.0` must prove | [Release readiness](release-readiness.md) | Planned |
| Middle tier: the remote ObjectSpace in `Frelis.SPO.MiddleTier` and `Frelis.SPO.MiddleTier.Client`, in this repository | [Remote access](remote-access.md), [site: middle tier](../../site/middle-tier.md) | Experimental, in `0.1.0-alpha.4.2` |
| Web API: OData v4 and GraphQL (after preview.1) | [Remote access](remote-access.md) | Planned |

## The commit pipeline in one picture

Every `CommitChanges` runs the same phases in the same order. The detail, the error codes and the state after a
failure are on the [commit pipeline](commit-pipeline.md) page. 
built (see that page for which are declared).

```mermaid
flowchart TD
    A["CommitChanges"] --> B["Phase 1: pending set fixed<br/>Committing event, may exclude objects"]
    B --> C["Phase 2: saving passes, no transaction<br/>OnSaving and OnDeleting, up to 10 passes<br/>rejections collected"]
    C --> D["Stage out: file content to stores outside the database"]
    D --> E["Phase 3: transaction opens<br/>or a savepoint inside a block"]
    E --> F["Row locks asked for by server hooks"]
    F --> G["Sequential numbers"]
    G --> H["OnSavingServer: own object only"]
    H --> I["Permission re-check, write gate"]
    I --> J["Phase 4: statements in reference order<br/>encryption of protected fields, batches"]
    J --> K["Audit entries"]
    K --> L["Commit result built<br/>last cancellation point"]
    L --> M{"COMMIT"}
    M -- "committed" --> N["Phase 5: tracking accepted<br/>server-set values applied"]
    N --> O["OnSaved and OnDeleted, all run<br/>ObjectSaved, ObjectDeleted, Committed events"]
    O --> P["Returns the commit result"]
    M -- "definite failure" --> R["Rollback: nothing written<br/>objects stay changed and tracked<br/>CommitFailed or CommitCancelled"]
    M -- "outcome unknown" --> U["Uncertain-commit error SPO1014<br/>the ObjectSpace is discarded"]
    C -- "rejection, pass limit, cancellation" --> R
    H -- "rejection" --> R
    I -- "denied" --> R
    J -- "constraint, conflict, lock error" --> R
```

## Rules that hold everywhere

1. **Values are parameters; identifiers come from metadata** ([query and security contract](query-security.md)).
2. **No silent client-side evaluation.** A query that cannot be translated fails with a typed error that names the
   operator and carries no SQL text and no values.
3. **Fail closed at activation**. Activation is building the compiled model at startup; capability,
   schema and rule checks run then.
4. **One path for each job.** One keyed-load path for every load, one filter pipeline for every read and
   write, one translator and one renderer for every query form, one commit pipeline for every
   save. A feature that would need a second path is refused.
5. **Off means off.** A mode that is not switched on adds no column, no predicate and no cost; the golden SQL of a
   model without it stays byte-identical.
6. **No reflection and no runtime code emission on the default path**.
7. **Typed errors with stable codes**: `SPO0001`–`SPO0999` are build diagnostics, `SPO1001` and up are runtime
   errors, listed in [error codes](../error-codes.md). Messages exist in four languages.
8. **Sync and async for every call that touches the database**; a sync call is real sync code.
9. **Minimal dependencies**: `Abstractions` and `Core` reference no package.

## Order of work and releases

Development builds are `0.1.0-alpha.N` GitHub pre-releases. The first NuGet package is `10.0.0-preview.1`; the first
production release is `10.0.0`. See
[release readiness](release-readiness.md) and the [roadmap](../ROADMAP.md).

## After 10.0.0

Not part of this spec: providers for MySQL and MariaDB, Oracle and IBM Db2; an optional outbox package,
full-text search, per-property value converters, a change feed and translatable data fields; stored
procedures, data seeding and query tags; JSON columns, composite keys as a mapping for existing databases and a
caching data layer on real need; the web endpoints (OData v4 and GraphQL, after preview.1); the remote
ObjectSpace is the middle tier, experimental since `0.1.0-alpha.4.2`.
