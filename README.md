<p align="center"><img src="https://raw.githubusercontent.com/skvorc-dev/FrelisSPO/main/branding/frelis-spo/social-preview-1280x640.png" alt="Frelis SPO: modern ORM for .NET" width="100%"/></p>

<p align="center">
  <a href="https://github.com/skvorc-dev/FrelisSPO/actions/workflows/ci-linux.yml"><img src="https://github.com/skvorc-dev/FrelisSPO/actions/workflows/ci-linux.yml/badge.svg?branch=main" alt="Linux"/></a>
  <a href="https://github.com/skvorc-dev/FrelisSPO/actions/workflows/ci-windows.yml"><img src="https://github.com/skvorc-dev/FrelisSPO/actions/workflows/ci-windows.yml/badge.svg?branch=main" alt="Windows"/></a>
  <a href="https://github.com/skvorc-dev/FrelisSPO/actions/workflows/ci-macos.yml"><img src="https://github.com/skvorc-dev/FrelisSPO/actions/workflows/ci-macos.yml/badge.svg?branch=main" alt="macOS"/></a>
  <a href="https://github.com/skvorc-dev/FrelisSPO/actions/workflows/ci.yml"><img src="https://github.com/skvorc-dev/FrelisSPO/actions/workflows/ci.yml/badge.svg?branch=main" alt="Databases and packages"/></a>
  <a href="https://spo.frelis.dev/"><img src="https://github.com/skvorc-dev/FrelisSPO/actions/workflows/pages.yml/badge.svg?branch=main" alt="Documentation"/></a>
  <a href="https://github.com/skvorc-dev/FrelisSPO/releases"><img src="https://img.shields.io/github/v/release/skvorc-dev/FrelisSPO?include_prereleases&amp;label=release" alt="Latest release"/></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT license"/></a>
</p>

# Frelis SPO

**Frelis SPO** by Skvorc Dev is an early-stage, MIT-licensed, modular, general-purpose .NET object-relational mapping project.
It is built for modern .NET only: it targets the newest .NET LTS (today .NET 10 with C# 14) and does not support older .NET versions or .NET Framework.

> **In development, no stable release yet:** both proofs of concept (SQLite, PostgreSQL) are done and Frelis SPO is in development toward its first developer preview. Development builds are GitHub pre-releases only; nothing is on NuGet and nothing is production-ready. See [verified feature declarations](docs/compatibility/features.json) for each feature's status. **Planned means unavailable:** anything not marked `tested` or `implemented` there is not available.

## What works today, and what does not

The tested subset runs on SQLite and PostgreSQL (see [PostgreSQL](site/postgresql.md)), from source in this repository; each item is proven by the tests named in [features.json](docs/compatibility/features.json). A [SQL Server](site/sql-server.md) provider is being built; it is not complete and not available yet.

**Works today (tested, current alpha API):** source-generated metadata for the three base classes (`SPOLiteObject<TKey>`, `SPOObject<TKey>`, `SPOBaseObject`); persistent properties whose setter calls `SetPropertyValue` (with a backing field or the C# `field` keyword, or without one; [guide](site/tracking.md)), so changes are noticed in the setter and a save writes only the changed columns, and generated typed row readers and writers on SQLite and PostgreSQL; the ObjectSpace API (`CreateObject`, `GetObjectByKey`, `FindObject`, `Query`, `Delete`, `CommitChanges`, `Rollback`, `ReloadObject`, `Refresh`, `Restore`, `Purge`, state readers; soft delete with `IncludeDeleted()` and `OnlyDeleted()`; read-only queries; sync and async forms with cancellation per call; [guide](site/objectspace.md)); ObjectSpace events on the commit phases and for changes and state ([guide](site/events.md)); a readable trace of every statement without values; one transaction per `CommitChanges` with rollback and uncertain-commit reporting; optimistic concurrency with a version column; a LINQ query subset (`Where`, `OrderBy`, `Skip`/`Take`, `First`/`Single`/`Count`, projections into records, `Sum`/`Min`/`Max`/`Average`, `Join` on keys to a DTO); associations (references, collections, one-to-one, many-to-many) with lazy and batched loading, `Include`, `Load`, save order and foreign keys ([guide](site/associations.md)); typed constraint-violation exceptions; storage formats for `Guid`, `DateTime`, `DateTimeOffset` and enums; column and table name mapping; `CheckOnly` against an existing schema; `DateOnly`/`TimeOnly`; `Guid`, `string`, `int` and `long` keys; schema migrations in C# (authoring, history, runner, adoption of existing databases); lifecycle hooks on the entity (`AfterConstruction`, load, saving passes with collected rejections, `OnSavingServer` inside the transaction, `OnDeleting`, `OnSaved`/`OnDeleted` after the commit; experimental API, [guide](site/hooks.md)); parameterized SQL with injection regression tests.

**Experimental, in `0.1.0-alpha.4.2`:** the [middle tier](site/middle-tier.md), a remote ObjectSpace over HTTP and JSON (`Frelis.SPO.MiddleTier` and `Frelis.SPO.MiddleTier.Client`, in this repository). It works for reads, commits and named server actions on the tested paths; it is not complete and its API may change.

**Not yet:** a stable release or NuGet package; stored procedures; built-in sign-in (passwords and second factors); composite keys; scaffolding classes from an existing database; web endpoints (OData, GraphQL; planned after `10.0.0-preview.1`) and a middle tier that is complete (see its [limits](site/middle-tier.md)).

## A first look

```csharp
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;

var definition = new SpoModelBuilder().AddModule<InvoiceModule>().Define();
await using var factory = SpoDataLayers.Create(d => d.Default(definition, o => o.UseSqlite("Data Source=invoices.db")));
using var space = factory.CreateObjectSpace();                 // one factory per application
var invoice = space.CreateObject<Invoice>();
invoice.Number = "2026-001";
space.CommitChanges();                                         // or await CommitChangesAsync()

[SpoEntity("0193a5c2-7e41-7b3c-9f1e-2d4c8a6b1e05")]
public partial class Invoice : SPOBaseObject                  // one base class, one entity model
{
    private string number = "";
    private decimal total;

    [SpoField(1)]
    public string Number
    {
        get => number;
        set => SetPropertyValue(nameof(Number), ref number, value); // notices the change
    }

    [SpoField(2)]
    public decimal Total
    {
        get => total;
        set => SetPropertyValue(nameof(Total), ref total, value);
    }

    protected override void AfterConstruction() => Total = 0m; // lifecycle hooks
}

public sealed class InvoiceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Invoice.SpoMetadata];
}
```

Data layers, configuration from `appsettings.json` and the generic host are experimental
([data layers](site/data-layers.md), [configuration](site/configuration.md)).

In the tagged builds since `0.1.0-alpha.3`: transaction blocks, row locks, typed lock errors and an opt-in retry
([guide](site/transactions.md)), gap-free [sequential numbers](site/sequential-numbers.md),
[tenant](site/tenant-mode.md) and [company mode](site/company-mode.md), [security seams](site/security-seams.md), and
[inheritance mapping](site/inheritance.md) and [complex value types](site/value-types.md) (since `0.1.0-alpha.4.1`), all experimental.

On the main branch only, experimental: [files and images](site/files.md) with protected names and content, the [nested](site/nested.md) and
[non-persistent](site/non-persistent.md) ObjectSpace, [views](site/views.md), [users, roles and rules](site/security.md),
the [audit trail](site/audit.md), [encrypted personal-data fields](site/personal-data.md) and
[privacy requests](site/privacy-requests.md). A [SQL Server](site/sql-server.md) provider is in development.

The [roadmap](docs/ROADMAP.md) lists what comes next. The API is still alpha and may change; what changed in each build is
in the [release notes](docs/release-notes/0.1.0-alpha.5.md).

## Development

Foundation and both proofs of concept (SQLite, PostgreSQL) are done; development builds `0.1.0-alpha.N` are GitHub
pre-releases only, never on NuGet. The API changes step by step until the developer preview `10.0.0-preview.1`.

Read [architecture](docs/architecture/OVERVIEW.md), [roadmap](docs/ROADMAP.md), [API stability](docs/api-stability.md), [contributing](CONTRIBUTING.md) and [current issues](https://github.com/skvorc-dev/FrelisSPO/issues). CI builds and tests the committed .NET 10 solution.

## Middle tier and web endpoints

- **Middle tier (experimental, in this repository).** Two packages, `Frelis.SPO.MiddleTier` (the ASP.NET Core server) and
  `Frelis.SPO.MiddleTier.Client` (a remote ObjectSpace over HTTP and JSON), let a .NET client use the ObjectSpace API without a
  database connection. It is experimental and part of the `0.1.0-alpha.4.2` pre-release, not of an earlier build; the API may
  change. What it does and cannot do: [middle tier](site/middle-tier.md); sample: [samples/MiddleTier](samples/MiddleTier/README.md).
- Frelis SPO WebAPI — planned (OData and GraphQL, after `10.0.0-preview.1`), in this repository like the middle tier. Planned means unavailable.

## Public contributions

Ideas, suggestions and bug reports are welcome as [issues](https://github.com/skvorc-dev/FrelisSPO/issues). Pull requests open with `10.0.0-preview.1`, once the public API is locked. See [CONTRIBUTING.md](CONTRIBUTING.md), [SECURITY.md](SECURITY.md), [MIT License](LICENSE) and [third-party notices](THIRD-PARTY-NOTICES.md). Nothing here implies a registered company or any unpublished customer/application integration.
