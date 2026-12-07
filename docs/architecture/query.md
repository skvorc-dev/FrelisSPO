# Query

**Status: specified** for the 10.0 target. Available today: the LINQ subset with projections, aggregates, `GroupBy`
and joins on keys, `Include` and `Load`. `SpoFilter`, `FindObject`, read-only queries, the list helpers, views, raw
SQL and bulk statements are planned.

The ways to read (and, for sets, write) data, and how they share one path to SQL. The rules every form obeys are in
the [query and security contract](query-security.md). Sources: D-32, D-45, D-46, D-66, D-91, D-100, D-105, D-118,
D-127, D-136, D-137, D-143, step files P1-F5, P1-F10,
P1-F18, P1-F19,
P1-F21, P1-F22.

## One path to SQL

```mermaid
flowchart LR
    linq["LINQ"] --> model["Query model"]
    text["Filter text and JSON (F18)"] --> filter["SpoFilter (F10)"]
    lambda["Lambda"] --> filter
    filter --> model
    view["View definition (F19)"] --> model
    model --> pipe["Filter pipeline (F10): tenant, company,<br/>soft delete, global filters, query-filter seam"]
    pipe --> cache["Statement and query cache (F6b, F6)"]
    cache --> render["One SQL renderer per dialect"]
    render --> db[("Database")]
```

LINQ, `SpoFilter`, the text grammar, the JSON form and view definitions all end in the same query model and the same
renderer. No feature adds a second path. Raw SQL is the one deliberate exception and is a marked trust boundary.

## LINQ subset — Available (D-32, D-66)

`Where` (comparisons, `&&`, `||`, `!`, null checks), string `StartsWith` / `EndsWith` / `Contains`, `OrderBy` /
`ThenBy` (and descending), `Skip` / `Take`, `Select` into a read-only shape, `First` / `FirstOrDefault` / `Single` /
`SingleOrDefault`, `Count`, `Any`, `Sum` / `Min` / `Max` / `Average`, `GroupBy` with `HAVING`, and `Join` on keys into
a read-only shape.

- Anything else raises `SpoQueryNotSupportedException` (SPO1013), which names the operator and never contains SQL text
  or values. Nothing is evaluated on the client.
- String matching is ordinal, case-sensitive and wildcard-free (D-45).
- Null comparisons follow C# (D-46). A column whose stored form is not comparable in SQL on a provider cannot be
  filtered or sorted there; the query fails instead of giving a wrong answer. `byte[]` columns compare exactly, so `==`
  and `!=` work on every provider (D-153); order, ranges and `Contains` stay refused.
- Soft-deleted rows are hidden unless `IncludeDeleted()` is used.
- A class's named global filters (`[SpoGlobalFilter]`) hide rows from every read; `IgnoreFilter("name")` leaves out one that allows it, for that query only ([security and tenancy](security-and-tenancy.md)).

**Additions to the subset — Planned.**

| Addition | Step |
|---|---|
| Two-valued predicates with C# null semantics in every form (`x != 5` includes null rows) | F18 (D-143) |
| Reference paths in filters and sorts, as LEFT JOINs up to three levels | F18 |
| `Any`, `All` and `Count` over child collections (correlated `EXISTS`, never a row-multiplying join) and `Distinct` | F18, card P1.F18.11, before `10.0.0-preview.1` |
| `OnlyDeleted()` | F5 |
| Alias properties in queries | F5e |

## Hierarchies and value types — Available, experimental (step F2b)

`OfType<T>()` and `x is T` over a hierarchy become a condition on the type column; a cast to a narrower class is allowed
after `OfType<T>()` only (otherwise `SPO1013`). A member of a complex value type (`x.ShipTo.City`) is its owner's column in
`Where`, `OrderBy`, `GroupBy`, `Select` and `SpoFilter`; a whole value compares for equality and null. See
[inheritance mapping](../../site/inheritance.md) and [complex value types](../../site/value-types.md).

## Reading single objects — Planned (step F5)

- `GetObjectByKey<T>(key)` replaces today's `Get<T>` (Available under the old name).
- `FindObject<T>(predicate)` returns the first match or null, with a plan cached per expression shape (D-142).
  `FindObject(SpoFilter)` (card P1.F18.5b) caches its plan per `SpoFilter.ShapeKey` in the same cache.
- **Read-only queries** (D-118 (8)): `.ReadOnly()` returns untracked objects whose setters throw a typed error;
  everything reached from them is read-only. `GetObject(readOnlyItem)` returns a tracked copy. A read-only object may
  be the target of a reference of a tracked object and may be shared across ObjectSpaces. The fast reading path comes
  in step F6.

## `SpoFilter`: the one criteria model — Planned (steps F10 and F18, D-127)

`SpoFilter` is the single public criteria type. It is built from a lambda, from text with arguments, or from
versioned JSON. Values are always parameters and names are checked against metadata. It has one SQL renderer and one
in-memory evaluator that give the same result, proven by an equivalence suite.

- Step F10 introduces it as the criteria type of the security seams ([security and tenancy](security-and-tenancy.md)).
  Built so far: the lambda form, its SQL rendering (P1.F10.6a) and the in-memory evaluator for single objects a commit
  holds, with the equivalence suite over every operator, combinator and random trees on each provider (P1.F10.6b). The
  evaluator never evaluates a query: there is no client-side query evaluation.
- Step F18 adds the text grammar (`SpoFilter.Parse`) and the JSON form (card P1.F18.5), then `Where(SpoFilter)`,
  `FindObject(SpoFilter)`, the shape key, `Fields` and the versioned JSON form `ToJson()` / `FromJson` (card P1.F18.5b,
  built): a stored filter is checked again against the model, and a newer version or a removed field is `SPO1238`.
- The text grammar is closed and fixed at build time: names, `eq ne gt ge lt le`, `and or not`, parentheses,
  `contains startswith endswith`, `in (…)`, null checks. No functions, no raw SQL. Literals are typed by the target
  property. Parse errors carry the position and the kind of token, never the input text.

## List helpers — Planned (step F18, D-91)

| Helper | What it gives |
|---|---|
| `ToPage(page, size)` | A page with the total count, and optional totals, in one statement |
| `ToPageAfter(cursor, size)` | Keyset paging with an opaque, signed, versioned cursor. A tampered cursor is an error; an unknown key id is "expired"; a cursor of another query "does not belong to this query". None echoes the token |
| `OrderBy(string)` | Dynamic sort accepting only stored, reference-path or alias names |
| `ToLookupList()` | Key and default property (`[DefaultProperty]`, step F5) for pickers |
| `AsEnumerable()` / `AsAsyncEnumerable()` | Streaming, in chunks with `Include` |
| Server-mode collection | A UI-neutral collection for large grids with read-only rows, in its own read-only ObjectSpace |
| `ToSqlString()` | The SQL with parameter names and types; values only on request and never for protected fields (D-105, step F23) |

Counts and totals always carry the same filters as the items. Two analyzers warn about a commit inside a loop and an
unpaged query loaded into a server-mode collection.

## Views — Planned (step F19, D-49, D-100; definitions to SELECT since P1.F19.2)

[The sample module](../../samples/SpoExample.Module/OpenSalesOrderView.cs) demonstrates the experimental
view declaration and metadata from P1.F19.1. A module can return `OpenSalesOrderView.SpoMetadata` from `ISpoModule.Views` to validate its ID and database name when binding the model.
Since P1.F19.2 the definition is translated when the model is activated, and the views are created after the tables. Querying remains planned.

**What a definition may contain (P1.F19.2).** A chain of `Where`, `Select`, `GroupBy` (with `Where` over the groups), `OfType` and
`IncludeDeleted()` per source, over entities, a polymorphic class or another view. The translator is the one of every query, so a
filter, a reference path of up to three references, `Sum`/`Min`/`Max`/`Count` and the soft-delete filter of the main source work as in an
entity query. Not allowed (SPO1337, naming the view and the operator, never SQL): ordering, paging, `First`/`Single`/`Count`/`Any` as the
result, `Join`, `Include`, `Distinct`, the mean of a `decimal`, and a protected field. A view that reads itself through other views is
SPO1338. Until rules for views exist (card P1.F19.4) a view in a model with tenant or company mode, a global filter, a query filter or a
field access is refused (SPO1339).

**Literals.** A view has no parameters. `ISqlDialect.Literal(column, storedValue)` writes every constant of a definition from its typed,
stored value: a string with doubled quotes (every other character is data; a text with NUL or an unpaired surrogate is refused), a number
in invariant digits, a decimal with its scale, a GUID, UTC moment, date or enum in the form the column stores. PostgreSQL writes a text with a
backslash as an `E` string, so it reads the same whatever `standard_conforming_strings` says; SQL Server refuses a backslash at the end of a
line, which T-SQL would join with the next. The `SELECT` is rendered when the model is bound, with `CREATE VIEW name AS select` and
`DROP VIEW name` from the dialect (no "create or replace").

**Keys.** `Id` is a column of a key type that cannot be NULL. A grouped view may build it from the group key,
`Id = SpoViewKey.Of(g.Key.A, g.Key.B)`: the database writes the parts as text with `\` and `|` escaped and a missing value as `\N`, so two
different parts never give the same key. Uniqueness is the developer's promise: `AssertUniqueIdsAsync<TView>()` checks it in a test. A GUID part
is written as the database writes it, which is not always the form `SpoViewKey.Of` gives in memory.

```csharp
[SpoView("0ab56019-4a43-40a2-bd7a-19e94f8d3b26")]
public partial class OpenSalesOrderView : SPOBaseView, ISpoView<OpenSalesOrderView>
{
    public partial decimal Total { get; init; }

    public static IQueryable<OpenSalesOrderView> Define(ISpoViewSource source) =>
        source.Query<SalesOrder>()
            .Where(order => order.Status == "Open")
            .Select(order => new OpenSalesOrderView { Id = order.Id, Total = order.Total });
}
```

The view name defaults to `v_` plus the CLR name after applying the model naming convention. `ViewPrefix` replaces
`v_`. `Name` overrides the convention-based name. The application prefix is applied in every case.

A view gives a complex read a name. It is a class deriving from `SPOBaseView` and implementing `ISpoView<TSelf>`,
whose static `Define` returns a LINQ query over entities.

- The definition is translated by the same query translator when the model is activated, and created as `CREATE VIEW`
  per provider. A definition the translator cannot render is an activation error.
- A view is queried like an entity (paging, cursors, dynamic sort and filter, server-mode collection). It is never
  tracked and never written.
- Every view row has a non-null `Id` (D-144).
- Tenant and company are forced into every view as hidden columns. A view over a restricted source without its own
  rule is an activation error. A view row whose restricted source the user may not see is dropped.
- A view's SQL contains literals, each rendered by the dialect from a typed value of the compiled definition.
- Views are recreated by a definition hash through migrations. Under `CheckOnly` FrankenSPO never runs DDL: it checks
  the view and offers the script.
- A view class may also map an existing database view that FrankenSPO never changes (step F20).

Materialized views and stored procedures are later backlog (D-99, D-120).

## Raw SQL reads — Planned (step F21, D-136)

`SqlQuery<T>` runs the application's own `SELECT` for reads that LINQ and views do not cover.

- An interpolated-string handler turns every hole into a parameter; an overload takes named parameters. An analyzer
  warns about SQL text built as a `string`.
- Results are `[SpoSqlResult]` types with generated readers, or scalars. Never entities, never tracked, no LINQ on top.
- Read-only is enforced where the database can (a read-only transaction on PostgreSQL, `query_only` on SQLite), else
  the call is refused. A keyword check is only a guard.
- A raw read is refused where it would bypass tenant, company or registered filters unless the caller accepts that
  explicitly, and an accepted call is recorded. Raw reads of classes audited at level Reads name their tables or are
  refused.
- Raw SQL sees the stored formats, not the CLR types.

Raw SQL is a documented trust boundary: the SQL text is the application's and is trusted.

## Bulk statements and raw writes — Planned (step F22, D-137)

`ExecuteUpdate` and `ExecuteDelete` change many rows in one statement without loading them.

- They run at once, in their own transaction or the open block; they are never part of `CommitChanges`. Tracked
  objects are not refreshed.
- They go through the same filter pipeline as every query. There is no switch that turns tenant, company or row
  filters off. Version and modified stamps are written; every field the statement reads passes the read check; a
  soft-delete class gets an `UPDATE` of its delete columns.
- Above audit level Basic they are audited per affected row (new values only) and refused above a row limit (10 000
  by default).
- They are refused for classes whose hooks, per-row write gate, aggregated associations or conditional numbers cannot
  be honoured for a set, unless the call opts out of hooks and the gate answers for a set.
- `ExecuteSql` runs one raw, parameterized write statement under the same refusal rules as raw reads, recorded as one
  audit entry.
- A bulk call and a raw write are never retried automatically.

## Not offered

Client-side evaluation; arbitrary method calls in queries; per-class SQL overrides (D-105 (6)); raw SQL that
materializes entities.
