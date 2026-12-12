# Query

**Status: tested** on SQLite and PostgreSQL for the LINQ subset with projections, aggregates, `GroupBy` and joins on
keys, `Include` and `Load`, `SpoFilter`, `FindObject`, read-only queries, the list helpers, views, raw SQL and bulk
statements; several are experimental. The [feature manifest](../compatibility/features.json) says what is tested; the user guides under
[site/](../../site/querying.md) say what each cannot do yet.

The ways to read (and, for sets, write) data, and how they share one path to SQL. The rules every form obeys are in
the [query and security contract](query-security.md).

## One path to SQL

```mermaid
flowchart LR
    linq["LINQ"] --> model["Query model"]
    text["Filter text and JSON"] --> filter["SpoFilter"]
    lambda["Lambda"] --> filter
    filter --> model
    view["View definition"] --> model
    model --> pipe["Filter pipeline: tenant, company,<br/>soft delete, global filters, query-filter seam"]
    pipe --> cache["Statement and query cache"]
    cache --> render["One SQL renderer per dialect"]
    render --> db[("Database")]
```

LINQ, `SpoFilter`, the text grammar, the JSON form and view definitions all end in the same query model and the same
renderer. No feature adds a second path. Raw SQL is the one deliberate exception and is a marked trust boundary.

## LINQ subset — Available

`Where` (comparisons, `&&`, `||`, `!`, null checks), string `StartsWith` / `EndsWith` / `Contains`, `OrderBy` /
`ThenBy` (and descending), `Skip` / `Take`, `Select` into a read-only shape, `First` / `FirstOrDefault` / `Single` /
`SingleOrDefault`, `Count`, `Any`, `Sum` / `Min` / `Max` / `Average`, `GroupBy` with `HAVING`, and `Join` on keys into
a read-only shape.

- Anything else raises `SpoQueryNotSupportedException` (SPO1013), which names the operator and never contains SQL text
  or values. Nothing is evaluated on the client.
- String matching is ordinal, case-sensitive and wildcard-free.
- Null comparisons follow C#. A column whose stored form is not comparable in SQL on a provider cannot be
  filtered or sorted there; the query fails instead of giving a wrong answer. `byte[]` columns compare exactly, so `==`
  and `!=` work on every provider; order, ranges and `Contains` stay refused.
- Soft-deleted rows are hidden unless `IncludeDeleted()` is used.
- A class's named global filters (`[SpoGlobalFilter]`) hide rows from every read; `IgnoreFilter("name")` leaves out one that allows it, for that query only ([security and tenancy](security-and-tenancy.md)).

**Additions to the subset — Experimental.**

- Two-valued predicates with C# null semantics in every form (`x != 5` includes null rows).
- Reference paths in filters and sorts, as LEFT JOINs up to three levels.
- `Any`, `All` and `Count` over child collections (correlated `EXISTS`, never a row-multiplying join) and `Distinct`.
- `OnlyDeleted()`.
- Boolean alias properties in queries.

## Hierarchies and value types — Available, experimental

`OfType<T>()` and `x is T` over a hierarchy become a condition on the type column; a cast to a narrower class is allowed
after `OfType<T>()` only (otherwise `SPO1013`). A member of a complex value type (`x.ShipTo.City`) is its owner's column in
`Where`, `OrderBy`, `GroupBy`, `Select` and `SpoFilter`; a whole value compares for equality and null. See
[inheritance mapping](../../site/inheritance.md) and [complex value types](../../site/value-types.md).

## Reading single objects — Experimental

- `GetObjectByKey<T>(key)` reads one object by its key.
- `FindObject<T>(predicate)` returns the first match or null, with a plan cached per expression shape.
  `FindObject(SpoFilter)` caches its plan per `SpoFilter.ShapeKey` in the same cache.
- **Read-only queries**: `.ReadOnly()` returns untracked objects whose setters throw a typed error;
  everything reached from them is read-only. `GetObject(readOnlyItem)` returns a tracked copy. A read-only object may
  be the target of a reference of a tracked object and may be shared across ObjectSpaces. The fast reading path comes.

## `SpoFilter`: the one criteria model — Experimental

`SpoFilter` is the single public criteria type. It is built from a lambda, from text with arguments, or from
versioned JSON. Values are always parameters and names are checked against metadata. It has one SQL renderer and one
in-memory evaluator that give the same result, proven by an equivalence suite.

- It is the criteria type of the security seams ([security and tenancy](security-and-tenancy.md)).
  Built so far: the lambda form, its SQL rendering and the in-memory evaluator for single objects a commit
  holds, with the equivalence suite over every operator, combinator and random trees on each provider. The
  evaluator never evaluates a query: there is no client-side query evaluation.
- It has the text grammar (`SpoFilter.Parse`) and the JSON form, then `Where(SpoFilter)`,
  `FindObject(SpoFilter)`, the shape key, `Fields` and the versioned JSON form `ToJson()` / `FromJson` (built): a stored filter is checked again against the model, and a newer version or a removed field is `SPO1238`.
- The text grammar is closed and fixed at build time: names, `eq ne gt ge lt le`, `and or not`, parentheses,
  `contains startswith endswith`, `in (…)`, null checks. No functions, no raw SQL. Literals are typed by the target
  property. Parse errors carry the position and the kind of token, never the input text.

## List helpers — Experimental

| Helper | What it gives |
|---|---|
| `ToPage(page, size)` | A page with the total count, and optional totals, in one statement |
| `ToPageAfter(cursor, size)` | Keyset paging with an opaque, signed, versioned cursor. A tampered cursor is an error; an unknown key id is "expired"; a cursor of another query "does not belong to this query". None echoes the token |
| `OrderBy(string)` | Dynamic sort accepting only stored, reference-path or alias names |
| `ToLookupList()` | Key and default property (`[DefaultProperty]`) for pickers |
| `AsEnumerable()` / `AsAsyncEnumerable()` | Streaming, in chunks with `Include` |
| Server-mode collection | A UI-neutral collection for large grids with read-only rows, in its own read-only ObjectSpace |
| `ToSqlString()` | The SQL with parameter names and types; values only on request and never for protected fields |

Counts and totals always carry the same filters as the items. Two analyzers warn about a commit inside a loop and an
unpaged query loaded into a server-mode collection.

## Views — Experimental

[The sample module](../../samples/SpoExample.Module/OpenSalesOrderView.cs) demonstrates the experimental
view declaration and metadata. A module can return `OpenSalesOrderView.SpoMetadata` from `ISpoModule.Views` to validate its ID and database name when binding the model.
The definition is translated when the model is activated, and the views are created after the tables.

**What a definition may contain.** A chain of `Where`, `Select`, `GroupBy` (with `Where` over the groups), `OfType` and
`IncludeDeleted()` per source, over entities, a polymorphic class or another view. The translator is the one of every query, so a
filter, a reference path of up to three references, `Sum`/`Min`/`Max`/`Count` and the soft-delete filter of the main source work as in an
entity query. Not allowed (SPO1337, naming the view and the operator, never SQL): ordering, paging, `First`/`Single`/`Count`/`Any` as the
result, `Join`, `Include`, `Distinct`, the mean of a `decimal`, and a protected field. A view that reads itself through other views is
SPO1338. Until rules for views exist a view in a model with tenant or company mode, a global filter, a query filter or a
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
- Every view row has a non-null `Id`.
- Tenant and company are forced into every view as hidden columns. A view over a restricted source without its own
  rule is an activation error. A view row whose restricted source the user may not see is dropped.
- A view's SQL contains literals, each rendered by the dialect from a typed value of the compiled definition.
- Views are recreated by a definition hash through migrations. Under `CheckOnly` Frelis SPO never runs DDL: it checks
  the view and offers the script.
- A view class may also map an existing database view that Frelis SPO never changes.

Materialized views and stored procedures are later backlog.

## Raw SQL reads — Experimental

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

## Bulk statements and raw writes — Experimental

`ExecuteUpdate` and `ExecuteDelete` change many rows in one statement without loading them.

- They run at once, in their own transaction or the open block; they are never part of `CommitChanges`. Tracked
  objects are not refreshed.
- They go through the same filter pipeline as every query. There is no switch that turns tenant, company or row
  filters off. Version and modified stamps are written; every field the statement reads passes the read check; a
  soft-delete class gets an `UPDATE` of its delete columns.
- On a class at audit level `Changes` or higher the statement returns the keys of the rows it changed and one audit entry per
  row (kind `BulkUpdate`/`BulkDelete`/`BulkPurge`, at level `Values` the new constants, old values not recorded) is written in the same transaction (P1.F22.3).
  A class with classes below it, and a hard delete that removes link rows of an audited association, are refused (`SPO1383`).
  Every call is refused above a row limit (10 000 by default).
- They are refused for classes whose hooks, per-row write gate, aggregated associations or conditional numbers cannot
  be honoured for a set, unless the call opts out of hooks and the gate answers for a set.
- `ExecuteSql` runs one raw, parameterized write statement under the same refusal rules as raw reads. It cannot write
  per-row audit entries: when a class it names in `Tables` is audited it needs `AcceptUnaudited` and a reason and writes
  one `RawWrite` entry (tables, rows, statement hash, reason; no value) in the statement's transaction; with no `Tables`
  on a model that has an audited class it is refused (`SPO1383`). `GetStateAt` across a `RawWrite` is unknown, `Revert` is refused.
- A bulk call and a raw write are never retried automatically.

## Not offered

Client-side evaluation; arbitrary method calls in queries; per-class SQL overrides; raw SQL that
materializes entities.
