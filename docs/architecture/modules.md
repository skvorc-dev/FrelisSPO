# Modules and packages

**Status: implemented** for five assemblies (`Abstractions`, `Core`, `Generators`, `Provider.SQLite`,
`Provider.PostgreSQL`), explicit module registration and the public-API rules, and for data layers with the `Hosting`
package (step F9). The security, SQL Server, tooling and conformance packages are planned.

Assembly boundaries, what ships in which package, how a model is put together from modules, and how an application
gets a data layer. Sources: D-34, D-36, D-54, D-64, D-72, D-74, D-85, D-102, D-103, D-111, D-113, D-129, D-142,
step files P1-F9, P1-F14,
P1-F2c-2, P1-F24.

## Assemblies and packages

| Package | Holds | References | Status |
|---|---|---|---|
| `Frelis.SPO.Abstractions` | Base classes, attributes, contracts, exceptions | no package | Available |
| `Frelis.SPO.Core` | Model builder, ObjectSpace, query translation, schema, migrations; the source generator and analyzers ship inside it | `Abstractions` only | Available |
| `Frelis.SPO.Generators` | The Roslyn generator and analyzers (`netstandard2.0`, build time only, D-103) | Roslyn 5.0.0 (D-25) | Available (inside `Core`) |
| `Frelis.SPO.Provider.SQLite` | SQLite provider | `Core`, `Microsoft.Data.Sqlite` | Available |
| `Frelis.SPO.Provider.PostgreSQL` | PostgreSQL provider | `Core`, Npgsql | Available |
| `Frelis.SPO.Provider.SqlServer` | SQL Server provider | `Core`, `Microsoft.Data.SqlClient` | Planned (step F12) |
| `Frelis.SPO.Hosting` | `AddSpo`, configuration, scoped ObjectSpaces, startup check, logger bridge | `Core`, the `Microsoft.Extensions` abstractions it needs | Planned (step F9) |
| `Frelis.SPO.Security` | Users, roles, rules, sign-in | `Core`; two security-exception packages (D-111) later, with the sign-in cards | Planned (step F14); the package, `UseSecurity` and the security tables exist since card P1.F14.1, no feature works yet |
| `Frelis.SPO.Security.AspNetCore` | Hand-off to the web host | `Security` | Planned (step F14) |
| `Frelis.SPO.CodeFixes` | IDE code fixes for ids and field numbers | build time only | Planned (step F2c-2) |
| `Frelis.SPO.Tooling` | Catalog reader and scaffolder | not referenced by `Core` | Planned (step F2c-2) |
| Templates | `dotnet new spo-entity`, `spo-module`, `spo-app` | — | Planned (step F2c-2) |
| `Frelis.SPO.Conformance` | The provider conformance suite | the test framework | Planned (step F24) |
| `Frelis.SPO` | Convenience package: `Core` plus SQLite (D-36) | — | Planned (step F24) |

Packages exist today as development builds only (`0.1.0-alpha.N`, GitHub pre-releases, never on NuGet before
`10.0.0-preview.1`; D-54, D-69, D-116).

## Boundary rules — Available

1. `Abstractions` references no other `Frelis.SPO.*` assembly and no package. `Core` references `Abstractions` only and
   no package (D-102).
2. `Core` and `Abstractions` reference no provider, no UI and no application-specific code.
3. Public types live in `Abstractions` unless they are provider-specific. `SpoModelBuilder` and `SpoModel` live in
   `Core` as the implementation's front door (D-43). Everything else is `internal` by default.
4. No public member exists for a feature that is not implemented, and none throws `NotImplementedException`.
5. Every public API is locked, settling or experimental ([API stability](../api-stability.md), D-64), enforced by the
   public-API analyzer files.
6. Packages target the newest .NET LTS only (D-103).
7. A shipped package depends on another package only when it must (D-102): a provider's database driver, the
   `Microsoft.Extensions` abstractions in `Hosting`, and recorded security exceptions (D-111). Other libraries are
   taken as adapted source with their notices ([third-party notices](../../THIRD-PARTY-NOTICES.md)), never as packages.
8. No reflection and no runtime code emission on the default mapping path (D-101).

## Core features, not add-on modules (D-72)

Audit, files, personal-data fields and the request helpers are core features: they live in `Core` and
`Abstractions`, switched on by a call on the model (`UseAudit`, `UseFileStorage`, tenant keys) and costing nothing
when off. Users and roles are opt-in through `UseSecurity` and ship in their own package, because of their two
security-exception dependencies. Validation rules, UI captions and other application-framework features are not part
of this repository. An optional outbox package comes after `10.0.0` (D-141).

## Modules — Available (D-36)

A module is a class implementing `ISpoModule`, named `<Name>Module`, that lists its entity classes once. Modules are
activated by explicit registration (`AddModule<T>()`); there is no assembly scanning. An analyzer reports a module
class whose name does not end in `Module`. Each module has its own migration stream ([migrations](migrations.md)).

## From classes to an ObjectSpace

```mermaid
flowchart LR
    m["Modules: AddModule&lt;T&gt;()"] --> d["Model definition<br/>provider-free, compiled once (F9)"]
    d --> l1["Default data layer<br/>provider + connection"]
    d --> l2["Named data layer<br/>full model or a module subset (F9)"]
    l1 --> a["Activation: capabilities,<br/>schema check, rule checks"]
    l2 --> a
    a --> f["ObjectSpace factory (F9)"]
    f --> s1["CreateObjectSpace()"]
    f --> s2["CreateObjectSpace(name)"]
    f --> s3["CreateSystemObjectSpace(reason)"]
```

- **Today — Available:** `SpoModelBuilder` with `AddModule<T>()` and the startup settings, `Build(provider)` giving a
  `SpoModel`, and `SpoModel.OpenObjectSpace(…)`. Startup settings are deployment choices (D-74): table prefix, naming
  convention, stored formats, schema mode, the soft delete and versioning defaults.
- **Model activation — Available (D-33):** building the compiled model at startup. All capability and rule checks
  run then; the schema is checked once per database at the first open (D-122).

**Data layers — Available, experimental (step F9, D-85, D-113;** user guide: [Data layers](../../site/data-layers.md),
[Configuration](../../site/configuration.md)**).**

- The model definition is provider-free and compiled once. **The definition owns columns; a data layer owns
  enforcement.**
- `AddSpo(definition, configuration)` reads a configuration section (`Mode` `Direct` with a provider key and a
  connection string; `Remote` is reserved for the later remote protocol). Code-only setup works too. An unknown
  configuration key or provider key is a startup error.
- The default data layer has no name; more are registered by name (an archive, a reporting database), each with its
  own provider and connection and the full model or a module subset. Objects never move between ObjectSpaces and
  references never cross databases. Security and tenant mode apply per data layer.
- The factory is a singleton. Each dependency-injection scope gets one ObjectSpace, disposed at scope end and never
  committed automatically. The same factory works without dependency injection (desktop, mobile, browser, console).
- Every data layer is checked at startup; a wrong or old schema stops startup. Migrations run only by an explicit
  call.
- **Resolved at run time — Planned (card P1.F10.13, D-129):** a data layer may choose its database per ObjectSpace
  from the execution context (a database per tenant).

## Tooling

| Tool | Status |
|---|---|
| Build errors for missing, invalid and duplicate ids, non-partial classes, untracked setters | Available |
| Duplicate entity ids across referenced assemblies (SPO0043, SPO0045) | Available (step F2c-1) |
| Optional id registry `spo-ids.json` (Off, Warn, Enforce), code fixes, templates | Planned (step F2c-2, D-97) |
| Migration script API for administrators; scaffolding from an existing database | Planned (step F2c-2) |

All tooling is analyzers, code fixes, templates and APIs. No command-line tool is added unless asked (D-118 (9)).

## Not offered

Assembly scanning; a context class or model-building callbacks (D-74). The remote ObjectSpace (MiddleTier, experimental) and the
planned web endpoints (WebAPI) live in this repository, not in companion repositories.
