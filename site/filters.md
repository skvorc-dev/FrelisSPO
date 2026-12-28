# Filters and global query filters

<!-- spo-feature: global_query_filters -->
Available since `0.1.0-alpha.3`. Current pre-release: `0.1.0-alpha.10`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

The text and JSON forms, the sort text and the lists that use them (`ToPage`, `ToPageAfter`, the server-mode collection) are described together in [Querying](querying.md#pages-with-topage); this page is the reference for the filter itself.

`SpoFilter` is the criteria model shared by [security seams](security-seams.md) (`ISpoQueryFilter`) and named global query filters (`[SpoGlobalFilter]`). The supported filter shapes compile to each provider's SQL. Many also have an explicitly invoked in-memory evaluator, compared with query results by the conformance suites. The limits of that evaluator are described below.

## Building a `SpoFilter` from a lambda

Use `SpoFilter.FromLambda<T>(Expression<Func<T, bool>>)`:

```csharp
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;

SpoFilter activeOnly = SpoFilter.FromLambda<Invoice>(x => !x.IsArchived && x.Amount >= 0m);
```

Supported operators:
- Boolean logic: `&&`, `||`, `!`, and `bool` properties.
- Comparisons: `==`, `!=`, `<`, `<=`, `>`, `>=` on numbers, `string`, `bool`, `Guid`, `DateOnly`, `TimeOnly`, `DateTime`, `DateTimeOffset`, `decimal`, enums, and `byte[]`. `Guid` and `byte[]` take `==` and `!=` only.
- Null checks: `x.Note == null`, `x.Note != null`, `x.Customer == null`.
- String matching: `StartsWith`, `EndsWith`, `Contains` (literal ordinal matching; `%`, `_` and `\` match themselves).
- Set membership: `allowedValues.Contains(x.Status)` on `string`, `Guid`, `int`, `long`, `bool`, `decimal`, `double`, `DateOnly`, `TimeOnly`, `DateTime`, `DateTimeOffset` and enum fields, also their nullable forms (an empty set renders `FALSE`, never `IN ()`; `null` in the list matches a null field). Lists follow the same time rules as single comparisons, and a `DateTimeOffset` compares by instant. A list of `byte[]` stays a query's own.
- Reference key comparison: `x.Customer == null` or comparing a reference's key.
- `[SpoAlias]` properties: boolean ones only. The text form below also takes the supported value aliases.

Filters and plain LINQ convert local `DateTime` values to UTC for comparisons and list membership. A list is deduplicated after
conversion, and an element with `DateTimeKind.Unspecified` is refused with `SPO1013`. In plain LINQ, `default` still finds the [unknown times](existing-databases.md) of adopted audit columns. Saving a `DateTime` requires a UTC value.

Expressions outside this subset fail closed with `SpoQueryNotSupportedException` (`SPO1013`). The message says that the saved filter cannot hold it; a query's own `Where` may accept it, as it does for a value alias in a comparison.

A `double.NaN` compared with a field, alone or in a list, is `SPO1013` on SQLite and SQL Server, has no JSON form, and the predicate in memory refuses it; only a direct query on PostgreSQL, which can hold NaN, runs it (it is not sent through the middle tier). The predicate in memory refuses it the same way when it comes from a context value or out of a calculation.

In the text and JSON forms an enum is written by its member name (`State in ('Open', 'Closed')`), so a value outside the declared names works in a filter built in code but `ToJson()` refuses it with `SPO1013`. An empty list, and a list that holds only `null`, are saved and read back (`"value": []`), also through the middle tier: `in []` is false for every row and `not` of it is true for every row, also for a null field, as in C#. The text form refuses `in ()`, as an empty list there is a typing mistake. A security rule is stricter: criteria with an empty list cannot be read, so the rule grants nothing and is reported.

## Conditions over children

A filter may ask about the children in a collection. From a lambda: `SpoFilter.FromLambda<Order>(o => o.Lines.Any(l => l.Amount > 100))`, `All(...)`, `Any()` and `Count()` compared with a constant. In the text grammar:

```text
Lines.any(Amount gt 10)
Lines.all(Amount gt 10 and Qty gt 0)
Lines.any()
not Tags.any(Label eq 'late')
```

The inner filter reads the child's fields and counts toward the same limits as the rest (`MaxDepth`, `MaxTerms`); `all` needs a condition. The count form has no text spelling. In JSON a condition is `{ "collection": "Lines", "quantifier": "any" | "all" | "count", "filter": { … } }`; a count adds `"op"` and `"value"`. The three forms are equal filters and render the same SQL. `Fields` lists the child's fields with the collection as prefix (`Lines.Amount`), so an application can check a saved filter against what a user may read. Evaluated in memory, a filter follows the **loaded** collection; an unloaded collection is a typed error (it is never loaded), and so is the original value of one. How the SQL treats hidden children is described under [Conditions over children](querying.md#conditions-over-children-any-all-and-count).

Experimental child totals accept `Sum`, `Min` or `Max` over one stored child field in a lambda, for example `SpoFilter.FromLambda<Order>(o => o.Lines.Sum(l => l.Amount) > 100)`. A saved filter writes the field, operator and constant in the collection node.

```json
{"collection":"Lines","quantifier":"sum","field":"Amount","op":"gt","value":100}
```

The field appears in `Fields` as `Lines.Amount`. The middle tier validates the field as a child read. The text grammar and the in-memory predicate refuse child totals with a typed error.

## Subtype conditions

> Since `0.1.0-alpha.5`. Experimental.

In a hierarchy, a filter for a class may ask whether a row is of a class below it, and test that class's own fields. The class is named by its model name: the full name (`Billing.CreditNote`) or the short name (`CreditNote`) when it is unique. It must be the filtered class itself or a class below it.

```text
is(CreditNote)
is(CreditNote, Reason eq 'damaged' and Points gt 10)
not is(CreditNote, Reason eq 'damaged')
```

- **Naming the classes.** The text and JSON readers never look up a type by its name. They accept only the classes you list in `SpoFilterOptions.Subtypes`: `SpoFilter.Parse(typeof(Document), text, new SpoFilterOptions { Subtypes = [typeof(CreditNote)] }, null)`. A class that is not listed, unknown, unrelated or above the filtered class is `SPO1230`. When the query runs, a class that is not a readable class of the model in the same hierarchy is `SPO1189`.
- **Scope.** The derived fields are reachable only inside `is(T, …)`. Outside it, `Reason` on a `Document` filter is an unknown name (`SPO1230`). There is no cast syntax. The inner condition reads `T`'s own fields only: no reference path, no condition over children and no nested `is` (`SPO1230` in text and JSON, `SPO1013` otherwise).
- **JSON** is `{ "is": "CreditNote" }` or `{ "is": "CreditNote", "filter": { … } }`, with nothing else in the object. `ToJson()` writes the full model name. Reading it back needs the same `Subtypes`. In a stored filter, a class that no longer resolves is `SPO1238`.
- **Lambda.** `x => x is CreditNote` and `x => x is CreditNote && ((CreditNote)x).Reason == "damaged"`. A field read through a cast counts only when the same conjunction says `x is T`. Any other cast is `SPO1013`: one with no guard, one in an `or`, or one to a class other than the guard's. The LINQ `Where` of a query keeps its own rule: there, a cast needs `OfType<T>()` first.
- **Two-valued.** `is(T, c)` is true or false and never unknown. `not is(CreditNote, Reason eq 'damaged')` keeps every row that is no credit note, and also a credit note whose `Reason` is null.
- **Security.** The condition reads `T`'s rows as a query of `T` does, so it applies `T`'s tenant and company, its query filters for reading, its named global filters and its field grants. A field of `T` the context may not read is `SPO1169`. A class the context may not read at all is `SPO1168`. A row of another tenant with the same key never makes a row a `T`.
- **What fails closed (`SPO1013`):** a bulk statement (`ExecuteUpdate`, `ExecuteDelete`) or a keyed write restriction with a subtype condition, an all-tenants system ObjectSpace whose subtype is tenant-scoped, and a query filter or a reference join that carries one. In a hierarchy with a table per class, a bulk statement is `SPO1190`.
- **In memory.** `ToPredicate` tests the object's class and then `T`'s condition on the object, and gives what the SQL gives. As everywhere in `ToPredicate`, the query filters and global filters of `T` are not applied there.

How it renders: the row's key is looked up among `T`'s rows, read from the stored table (the root table, or the class's table and those of its ancestors), with `T`'s type condition, the inner condition and `T`'s scope. Source: `SubtypeFilterTests`, golden file `subtype-conditions`.

## Context values (`SpoFilterContext`)

A filter can bind dynamically to the active `ISpoExecutionContext` of the ObjectSpace without building a new filter per request:

| Member | Type | Source on `ISpoExecutionContext` |
|---|---|---|
| `SpoFilterContext.TenantId` | `Guid?` | `context.TenantId` |
| `SpoFilterContext.CurrentCompanyId` | `Guid?` | `context.CurrentCompanyId` |
| `SpoFilterContext.ActiveCompanyIds` | `IReadOnlySet<Guid>` | `context.ActiveCompanyIds` |
| `SpoFilterContext.UserId` | `string?` | `context.UserId` |
| `SpoFilterContext.Roles` | `IReadOnlySet<string>` | `context.Roles` |
| `SpoFilterContext.Item<T>(key)` | `T?` | `context.TryGetItem<T>(key, out var v)` |

```csharp
SpoFilter ownOrManager = SpoFilter.FromLambda<Invoice>(x =>
    x.OwnerUserId == SpoFilterContext.UserId ||
    SpoFilterContext.Roles.Contains("manager"));
```

Values from the execution context are bound as typed parameters when the statement needs them. In an all-tenants system ObjectSpace (`SpoTenantScope.AllTenants`), `SpoFilterContext.RowTenant` can also be projected in `Select(...)` to read each row's hidden tenant `Guid`.

## Checking one object you hold

`filter.ToPredicate<T>(model, context)` compiles a filter into a check of one object in memory. It evaluates the supported filter over the object's current values, runs no statement and loads nothing. The [numeric comparison issue in `0.1.0-alpha.6`](querying.md#where-operators) also affected saved filters. Fixed in `0.1.0-alpha.7`; while using alpha.6, compare with constants of the column’s own type.

```csharp
var overdue = SpoFilter.FromLambda<Invoice>(i => i.DueDate < today && !i.Paid);
Func<Invoice, bool> isOverdue = overdue.ToPredicate<Invoice>(model, space.Context);
if (isOverdue(invoice)) { /* highlight it */ }
```

This is a check the application calls itself. **No query is ever evaluated in memory:** a query runs its SQL or fails.

- It is the filter alone. Soft delete, global filters, query filters, tenant and company rules are not applied.
- `SPO1013` when the check is made: a child total (`Sum`, `Min`, `Max`), a condition on the row's company, and constructs the in-memory evaluator does not support. A child `Any`, `All` or `Count` condition works on a loaded collection.
- `SPO1013` when an object is checked: an unloaded child collection, a reference path whose target is not loaded, is read-only or belongs to another ObjectSpace; a `DateTime` of kind `Unspecified`.
- A value loaded without its read grant is `SPO1169`; a delayed value nobody read is the typed navigation error. A class that is not in the model is `SPO1008`.
- Context values come from the context you pass: use the one of the ObjectSpace the objects belong to.
- One difference to SQL: a `decimal` stored as text on SQLite compares exactly here, while SQL refuses it.

The class may be an entity or a `[SpoNonPersistent]` class. Experimental. Source: `FilterPredicateTests`, `SpoFilterEquivalenceTests`.

## Keeping SQL and in-memory evaluation equal

`SpoFilter` uses two-valued C# null semantics consistently in both SQL rendering and in-memory evaluation:
- Equality with `null` matches `NULL` (`IS NULL` / `IS NOT NULL`), and `x.A != x.B` handles nullable operands without SQL three-valued `UNKNOWN` surprises.
- String comparisons use the provider's binary collation by default, or the declared collation when present. The binary UTF-8 order can differ from .NET UTF-16 ordinal order for supplementary characters. See [Text comparison](text-comparison.md).
- `byte[]` equality compares exact byte sequences.
- An empty `Contains` collection evaluates to `false` in memory and renders `FALSE` (`1 = 0` on SQL Server) in SQL.

## The text and JSON forms (grammar reference)

`SpoFilter.Parse<T>(text, args)` and `SpoFilter.FromJson<T>(json)` read input from outside (a query string, a grid, a saved view). Both forms use a closed grammar, and every value becomes a parameter. Built-in scalar functions are available in the JSON form and through `SpoFilter.FromLambda`. [Built-in scalar functions](querying.md#built-in-scalar-functions)

```text
filter     := or
or         := and ( 'or' and )*
and        := unary ( 'and' unary )*
unary      := 'not' unary | '(' or ')' | condition | Collection.any(...) | Collection.all(...)
            | is( ClassName ) | is( ClassName , or )
condition  := name ( eq | ne | gt | ge | lt | le ) value
            | aliasName
            | name ( contains | startswith | endswith ) value
            | name in ( value, value, ... )
value      := 'text' | number | true | false | null | ?
```

- **Row filters take no paths.** A [global filter](#named-global-query-filters-spoglobalfilter), a registered `ISpoQueryFilter` and the criteria of a
  [security rule](security.md) decide which rows a context sees, and may use only fields of their own class: a path through a reference is
  `SPO1649`. Paths work in the filters and sorts of a query.
- **Names** are matched against the model's stored fields, supported aliases and reference paths (`Customer.Name`, up to three references), ordinal, in one spelling. An unknown name, a collection used as a value and an unmapped property that is not a supported alias are `SPO1230`. Keywords are ASCII and case-insensitive. `and` binds tighter than `or`, as `&&` and `||` do.
- **Values.** Text is single-quoted with `''` for a quote. A number uses the invariant culture. `?` takes the next of the arguments you pass, which are typed values and never text spliced into the filter: `SpoFilter.Parse<Invoice>("Total gt ? and Status eq 'Open'", [100m])`. A literal is normally typed by the field it is compared with (a `Guid`, a date, an enum member name, a `decimal`); one that does not fit is `SPO1230`. Since `0.1.0-alpha.7`: a whole-number field also takes an exact numeric literal or numeric argument of another type. Fractional equality matches nothing and ordering uses the equivalent whole-number comparison. A text number that cannot be held exactly, or a numeric argument whose promotion cannot be made exact, gives `SPO1013`. `eq null` and `ne null` are the only comparisons with `null`.
- **Alias properties.** A boolean `[SpoAlias]` property is a condition on its own: `IsOpenUnpaid`, `not IsShort`, `IsShort and Qty gt 4`. It takes no operator and no value (`IsShort eq true` is `SPO1230`); in JSON it is `{ "alias": "IsShort" }`, in a lambda `x => x.IsShort`. It renders to the SQL of its expression, so the SQL equals the LINQ form and the field access, tenant and read-filter rules apply to its inputs. A supported value alias can instead be compared with a value, for example `Net gt 100` or `OrderCount gt 0`. See [delayed and alias properties](delayed-and-alias.md).
- **Matches** `contains`, `startswith` and `endswith` are ordinal and have no wildcards: `%`, `_` and `\` are ordinary characters. A match on a null text is false (the [null rule](querying.md#c-null-semantics)).
- **Limits** (`SpoFilterOptions`, enforced while reading, so an oversized input is refused at the character where it crosses the limit): 4096 characters (UTF-8 bytes for JSON), depth 16 (each parenthesis and each `not`), 100 conditions, 1024 characters per literal or name, 1000 values in one `in`. Context values are refused unless `AllowContextValues` is set.
- **Syntax errors** are `SpoFilterSyntaxException` (`SPO1230`) with the position, the kind of token and a reason; the message never repeats the input. An unsupported numeric comparison gives `SPO1013`. A hostile text stays a refusal or a literal, never SQL.
- **JSON** is the same tree: `{ "field": "Total", "op": "gt", "value": 100 }`, `{ "logic": "and" | "or" | "not", "filters": [ ... ] }`, `{ "field": "Rank", "op": "lt", "column": "Limit" }` for two fields of the row, a condition over children and a subtype condition `{ "is": "CreditNote", "filter": { … } }` (above). Operator names are lower case and exact; an unknown, duplicate or missing member, a comment or a trailing comma is refused. `ToJson()` writes the versioned form `{"version":1,"filter":{...}}`.
- **Scalar function comparisons** round-trip through `ToJson()`. For example, the lambda `x => x.Name.Trim().Length >= 3` writes a condition of the form `{"op":"ge","scalar":[{"Length":{"Trim":{"field":"Name"}}},{"value":3}]}`. Function names in JSON are exact and operands are checked against the model. Arithmetic uses a named operator and two operands, for example `{"Add":[{"field":"Rank"},{"value":2}]}`. The JSON form tags wide numeric literals so their types survive the round-trip.
- **Sorts.** `OrderBy("Total desc, Customer.Name")` takes names (and paths) with an optional `asc` or `desc`, the same limits and the same `SPO1230`. A supported value alias can be an offset sort key, for example `OrderBy("Net desc, Id asc")`. A condition-only boolean alias is refused (`SPO1456`). Source: `AliasValueTests.TextFilterAndTextSortOnValueAliasesMatchLinqAndResistInjection`, `ChildAliasTests`. A sort has no culture syntax; use the LINQ form (see [text comparison](text-comparison.md)). The primary key is always the last key.
- **What is refused:** a field the context may not read (`SPO1169`, also in sorts, cursor keys and totals), a collection or a name that is not stored, function calls in text filters, an operator the field's type does not take (for example an order on a `bool`), and, in memory, a path through a reference that is not loaded (never loaded for you).

## Querying with a `SpoFilter` and saving it

> Since `0.1.0-alpha.5`. Experimental.

The same filter type works in a query and in `FindObject`, whether it was built from a lambda, from text with `SpoFilter.Parse`, or from JSON:

```csharp
SpoFilter open = SpoFilter.Parse<Invoice>("Total gt ? and Status eq 'Open'", [100m]);

List<Invoice> rows = await space.Query<Invoice>().Where(open).OrderBy(i => i.Date).ToListAsync(cancellationToken);
Invoice? first = await space.FindObjectAsync<Invoice>(open, cancellationToken);

string saved = open.ToJson();                       // {"version":1,"filter":{...}}
SpoFilter again = SpoFilter.FromJson<Invoice>(saved); // equal to open
```

- `Where(filter)` renders the SQL of the equivalent lambda `Where`; every value is a parameter.
- The rendered predicate is cached per `filter.ShapeKey` (structure, names and operators, never values), so two filters that differ only in their values share one plan. A filter that names a context value is rendered on every call.
- `filter.Fields` lists the fields a filter reads, so an application can check a saved filter against what a user may see.
- A saved filter is checked again when it is read: a newer version of the form, or a field the class no longer has, is `SpoStoredFilterException` (`SPO1238`), which names the field. Context values are saved by name and read back only with `SpoFilterOptions.AllowContextValues`.

## Named global query filters (`[SpoGlobalFilter]`)

Declare a named global filter directly on an entity class using `[SpoGlobalFilter]` on a `public static SpoFilter` (or `SpoFilter?`) property or parameterless method:

```csharp
[SpoEntity("5c0f7d2e-91b4-4a3e-8d6f-2b7a4c9e1f11")]
public partial class Item : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public bool Active { get => field; set => SetPropertyValue(nameof(Active), ref field, value); }
    [SpoField(3)] public int Level { get => field; set => SetPropertyValue(nameof(Level), ref field, value); }

    [SpoGlobalFilter("active", CanIgnore = true)]
    public static SpoFilter OnlyActive { get; } = SpoFilter.FromLambda<Item>(x => x.Active);

    [SpoGlobalFilter("level")]
    public static SpoFilter BelowHundred { get; } = SpoFilter.FromLambda<Item>(x => x.Level < 100);
}
```

- Every global filter joins the same filter pipeline as tenant mode, company mode, soft delete and `ISpoQueryFilter`.
- A filter with `CanIgnore = true` can be bypassed for a single LINQ query with `.IgnoreFilter("active")`:

```csharp
var allItems = await space.Query<Item>()
    .IgnoreFilter("active")
    .ToListAsync(cancellationToken);
```

- Calling `.IgnoreFilter("unknown")` throws `SPO1165`; calling `.IgnoreFilter("level")` on a filter with `CanIgnore = false` (the default) throws `SPO1166`.
- Since `0.1.0-alpha.7`, a mandatory global row filter also hides the class’s complete [audit history](audit.md) from ordinary readers, including inheritance. A system ObjectSpace may read it; use `CanIgnore = true` for a convenience filter that should leave history visible. Registered query filters still restrict audit history. This changes the alpha.6 audit behavior for mandatory filters.
- A malformed `[SpoGlobalFilter]` declaration fails at build time (`SPO0071`–`SPO0073`) or at model activation (`SPO1167`).
- A system ObjectSpace (`CreateSystemObjectSpace`) bypasses named global filters.

Source: `SpoFilterSqlTests`, `SpoFilterEquivalenceTests`, `SpoFilterQueryTests`, `GlobalFilterTests`, `GlobalFilterDiagnosticTests` (run on SQLite, PostgreSQL and SQL Server), `SpoFilterModelTests`.
