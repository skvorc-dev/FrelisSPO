<p align="center"><img src="https://raw.githubusercontent.com/skvorc-dev/FrelisSPO/main/branding/frelis-spo/social-preview-1280x640.png" alt="Frelis SPO: modern ORM for .NET" width="100%"/></p>

<p align="center">
  <a href="https://github.com/skvorc-dev/FrelisSPO/actions/workflows/ci-linux.yml"><img src="https://github.com/skvorc-dev/FrelisSPO/actions/workflows/ci-linux.yml/badge.svg?branch=main" alt="Linux"/></a>
  <a href="https://github.com/skvorc-dev/FrelisSPO/actions/workflows/ci-windows.yml"><img src="https://github.com/skvorc-dev/FrelisSPO/actions/workflows/ci-windows.yml/badge.svg?branch=main" alt="Windows"/></a>
  <a href="https://github.com/skvorc-dev/FrelisSPO/actions/workflows/ci-macos.yml"><img src="https://github.com/skvorc-dev/FrelisSPO/actions/workflows/ci-macos.yml/badge.svg?branch=main" alt="macOS"/></a>
  <a href="https://github.com/skvorc-dev/FrelisSPO/actions/workflows/ci.yml"><img src="https://github.com/skvorc-dev/FrelisSPO/actions/workflows/ci.yml/badge.svg?branch=main" alt="Databases and packages"/></a>
  <a href="https://spo.frelis.dev/"><img src="https://github.com/skvorc-dev/FrelisSPO/actions/workflows/pages.yml/badge.svg?branch=main" alt="Documentation"/></a>
  <a href="https://github.com/skvorc-dev/FrelisSPO/releases"><img src="https://img.shields.io/github/v/release/skvorc-dev/FrelisSPO?include_prereleases&amp;label=release" alt="Latest release"/></a>
  <a href="https://coderabbit.ai"><img src="https://img.shields.io/coderabbit/prs/github/skvorc-dev/FrelisSPO?label=Reviewed%20by%20CodeRabbit&amp;logo=coderabbit" alt="Pull requests reviewed by CodeRabbit"/></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT license"/></a>
</p>

# Frelis SPO

**Frelis SPO** by Skvorc Dev is an early-stage, MIT-licensed, modular, general-purpose .NET object-relational mapping project.
It is built for modern .NET only: it targets the newest .NET LTS (today .NET 10 with C# 14) and does not support older .NET versions or .NET Framework.

> **In development, no stable release yet:** both proofs of concept (SQLite, PostgreSQL) are done and Frelis SPO is in development toward its first developer preview. Development builds are GitHub pre-releases only; nothing is on NuGet and nothing is production-ready. See [verified feature declarations](docs/compatibility/features.json) for each feature's status. **Planned means unavailable:** anything marked `planned`, or not listed there, is not available; `experimental` features (SQL Server, the middle tier) ship in the pre-release but may change.

## Try it

Download the `.nupkg` files from the [0.1.0-alpha.11 release page](https://github.com/skvorc-dev/FrelisSPO/releases/tag/v0.1.0-alpha.11)
into a folder named `frelis-packages`. With the .NET 10 SDK installed, run these commands from its parent directory
outside the repository checkout. First save this
there as `nuget.config`:

```xml
<configuration>
  <packageSources>
    <clear />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
    <add key="frelis" value="./frelis-packages" />
  </packageSources>
</configuration>
```

```bash
dotnet new console -n TryFrelis -f net10.0
cd TryFrelis
dotnet add package Frelis.SPO.Core --version 0.1.0-alpha.11
dotnet add package Frelis.SPO.Provider.SQLite --version 0.1.0-alpha.11
```

`Frelis.SPO.Core` includes the source generator. Paste the [first look](#a-first-look) below into `Program.cs`, then run
`dotnet run`. The example creates `invoices.db` and saves an invoice. See the [first steps](site/first-steps.md)
for a longer walkthrough or the [samples](samples/README.md) for SQLite and PostgreSQL projects.

## What works today, and what does not

Everything below is proven by the tests named in [features.json](docs/compatibility/features.json), on SQLite and
PostgreSQL ([PostgreSQL](site/postgresql.md)), and all of it is alpha: the API may change. Exception: the nested and
non-persistent ObjectSpace tests run on SQLite only; their PostgreSQL and SQL Server wrappers compile but were not run.

- **Modelling and tracking:** source-generated metadata for the three base classes (`SPOLiteObject<TKey>`, `SPOObject<TKey>`,
  `SPOBaseObject`); tracked setters that write only the changed columns ([guide](site/tracking.md)); `Guid`, `string`, `int` and
  `long` keys; associations (references, collections, one-to-one, many-to-many) with lazy and batched loading and `Include`
  ([guide](site/associations.md)); [inheritance](site/inheritance.md) and [complex value types](site/value-types.md); column and
  table name mapping; lifecycle hooks ([guide](site/hooks.md)); schema migrations in C#; `CheckOnly` against an existing schema.
- **ObjectSpace and queries:** `CreateObject`, `GetObjectByKey`, `FindObject`, `Query`, `Delete`, `CommitChanges`, `Rollback`,
  `Refresh`, soft delete, sync and async forms with cancellation ([guide](site/objectspace.md)); ObjectSpace events
  ([guide](site/events.md)); a LINQ subset (`Where`, `OrderBy`, `Skip`/`Take`, `First`/`Single`/`Count`, projections, aggregates,
  `Join` to a DTO); a readable trace of every statement without values.
- **Transactions and locks:** one transaction per `CommitChanges` with rollback and uncertain-commit reporting; optimistic
  concurrency; transaction blocks, row locks, typed lock errors and an opt-in retry ([guide](site/transactions.md));
  gap-free [sequential numbers](site/sequential-numbers.md); typed constraint-violation exceptions.
- **Providers:** SQLite and PostgreSQL ([PostgreSQL](site/postgresql.md)); SQL Server is experimental (see below).
- **Security:** [users, roles and rules](site/security.md), [tenant](site/tenant-mode.md) and [company mode](site/company-mode.md),
  [built-in sign-in](site/sign-in.md) with Argon2id passwords, [authenticator and recovery codes](site/authenticator.md) and
  [passkeys](site/passkeys.md) (optional `Frelis.SPO.Security` and `Frelis.SPO.Security.AspNetCore` packages; the host keeps
  the login endpoint and the session); every SQL value is a parameter, with injection regression tests.
- **Audit and privacy:** the [audit trail](site/audit.md), [encrypted personal-data fields](site/personal-data.md) and
  [privacy requests](site/privacy-requests.md).
- **Files and views:** [files and images](site/files.md), [views](site/views.md), the [nested](site/nested.md) and
  [non-persistent](site/non-persistent.md) ObjectSpace.
- **Middle tier (experimental):** the [middle tier](site/middle-tier.md), a remote ObjectSpace over HTTP and JSON
  (`Frelis.SPO.MiddleTier` and `Frelis.SPO.MiddleTier.Client`, since `0.1.0-alpha.4.2`). It works for reads, commits and named
  server actions on the tested paths; it is not complete and its API may change.

Features first shipped in these builds: transaction blocks, row locks, sequential numbers, tenant and company mode and security
seams in `0.1.0-alpha.3`; inheritance and complex value types in `0.1.0-alpha.4.1`; the middle tier in `0.1.0-alpha.4.2`;
users, roles and rules, files, audit, personal data and views in `0.1.0-alpha.5`; built-in sign-in in `0.1.0-alpha.6`;
templates, scaffolding and migration scripts in `0.1.0-alpha.7`; view grants for roles and the provider conformance package in `0.1.0-alpha.8`;
the API names planned for the first preview in `0.1.0-alpha.9`;
roles managed at run time through a service in `0.1.0-alpha.10`;
saving again after a lost connection in `0.1.0-alpha.11`.

### SQL Server

`Frelis.SPO.Provider.SqlServer` ships since `0.1.0-alpha.6` as an **experimental** provider: the shared conformance suites run on a
real SQL Server in the test gate, but it is younger than SQLite and PostgreSQL and its API may change. Known limits (for
example no legacy delete marker or lock counter mappings): [SQL Server](site/sql-server.md#known-limits). Identity keys for new tables are supported since `0.1.0-alpha.7`.

### Speed

See [benchmarks](site/benchmarks.md) (SQLite, BenchmarkDotNet, with the scenarios where we are slower).

### Not yet

A stable release or NuGet package; stored procedures; composite keys on writable entities; web
endpoints (OData, GraphQL; planned after `10.0.0-preview.1`); a middle tier that is complete (see its
[limits](site/middle-tier.md)).

## Start with the SQLite template

Available since `0.1.0-alpha.7`. Build and install the template package from the repository's local feed, then run `dotnet new spo-app -n Notes`.
The [tooling guide](site/tooling.md#start-with-a-template) shows the exact commands and how to add entities or modules. The guide also covers export of pending migration SQL and scaffolding of existing databases
([scaffolding sample](samples/SpoExample.Scaffold/README.md)).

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

The [roadmap](docs/ROADMAP.md) lists what comes next. The API is still alpha and may change; what changed in each build is
in the [release notes](docs/release-notes/0.1.0-alpha.11.md).

## Development

Foundation and both proofs of concept (SQLite, PostgreSQL) are done; development builds `0.1.0-alpha.N` are GitHub
pre-releases only, never on NuGet. The API changes step by step until the developer preview `10.0.0-preview.1`.

Read [architecture](docs/architecture/OVERVIEW.md), [roadmap](docs/ROADMAP.md), [API stability](docs/api-stability.md), [contributing](CONTRIBUTING.md) and [current issues](https://github.com/skvorc-dev/FrelisSPO/issues). CI builds and tests the committed .NET 10 solution.

## Middle tier and web endpoints

- **Middle tier (experimental, in this repository).** Two packages, `Frelis.SPO.MiddleTier` (the ASP.NET Core server) and
  `Frelis.SPO.MiddleTier.Client` (a remote ObjectSpace over HTTP and JSON), let a .NET client use the ObjectSpace API without a
  database connection. It is experimental and has been part of the pre-releases since `0.1.0-alpha.4.2`; the API may
  change. What it does and cannot do: [middle tier](site/middle-tier.md); sample: [samples/MiddleTier](samples/MiddleTier/README.md).
- Frelis SPO WebAPI — planned (OData and GraphQL, after `10.0.0-preview.1`), in this repository like the middle tier. Planned means unavailable.

## Public contributions

Ideas, suggestions and bug reports are welcome as [issues](https://github.com/skvorc-dev/FrelisSPO/issues). Pull requests open with `10.0.0-preview.1`, once the public API is locked. See [CONTRIBUTING.md](CONTRIBUTING.md), [SECURITY.md](SECURITY.md), [MIT License](LICENSE) and [third-party notices](THIRD-PARTY-NOTICES.md). Nothing here implies a registered company or any unpublished customer/application integration.
