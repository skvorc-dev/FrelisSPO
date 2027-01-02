# Querying

<!-- spo-feature: queries -->
Available since `0.1.0-alpha.1`. Current pre-release: `0.1.0-alpha.11`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)). Null-column rules, reference paths, lookup lists, streaming, cursor pages, the server-mode collection, `ToSqlString`, conditions over children and `Distinct` need `0.1.0-alpha.4.1` or later. Loading related objects (lazy loading, `Include`, `Load`) is on the [associations](associations.md) page; read-only queries, `FindObject` and `OnlyDeleted()` are on the [ObjectSpace](objectspace.md) page.

**Status: tested.** The documented query subset is covered by `tests/Frelis.SPO.Tests.Conformance/QueryTests.cs`, run on SQLite and through its PostgreSQL and SQL Server wrappers in the provider gate. SQL Server is experimental. Unsupported query shapes fail with `SpoQueryNotSupportedException` (`SPO1013`); no query silently falls back to in-memory evaluation.

`ISpoObjectSpace.Query<T>()` returns an `IQueryable<T>`. The chain is translated to SQL with bound parameters, so values
never become SQL text. Examples below use an entity `Product` with a string `Name`, a nullable `int` `Rating`, a `bool`
`Active`, a nullable string `Note`, a `decimal` `Price` and a `DateTimeOffset` `Seen`, as in the test class.

**Lists.** The sections [Pages with ToPage](#pages-with-topage), [Pages by cursor](#pages-by-cursor-with-topageafter), [Lookup lists](#lookup-lists), [Streaming](#streaming-with-asenumerable-and-asasyncenumerable) and [Server-mode collection](#server-mode-collection-for-grids) are the list helpers. Choose by what you show:

| You show | Use | Cost grows with | Notes |
|---|---|---|---|
| A page with page numbers and totals | `ToPage` | the page number (offset) | one count statement, or one statement for the totals |
| "Next page" or an endless list, an API | `ToPageAfter` | nothing (keyset) | signed cursor; configure keys in production |
| A pick list of key and text | `ToLookupList` | the list size | nothing tracked |
| An export or a batch over all rows | `AsEnumerable` / `AsAsyncEnumerable` | one object per row, none with `ReadOnly()` | the ObjectSpace is busy while the reader is open; with `Include` it streams in chunks |
| A grid that scrolls over many rows | `CreateServerCollection` | the pages the user visits | own connection; `Sort` and `Filter` take the text grammar |

Text sorts and filters (`OrderBy("Total desc")`, `SpoFilter.Parse`) are on the [filters](filters.md) page; the keys of the cursor and the page size limit are in [configuration](configuration.md). All list paths run through the same filters as every other read (tenant, companies, soft delete, global filters, field access); a count, a total or a cursor never names a row the context may not see.

## Query and where

```csharp
var rows = space.Query<Product>().Where(x => x.Active).OrderBy(x => x.Qty);
```

Source: `QueryTests.ChainedWhereCombinesWithAnd` (chained `Where` calls combine with AND).

## Where operators

A boolean `[SpoAlias]` property of the class can stand wherever a condition does (`Where(o => o.IsOpenUnpaid && o.Qty > 4)`); it becomes the SQL of its expression. It cannot be sorted, selected, grouped or compared with a value (`SPO1456`). A `[SpoDelayed]` column may be filtered and sorted, and a projection that names it reads it. See [delayed and alias properties](delayed-and-alias.md).

Supported: `==`, `!=`, `<`, `<=`, `>`, `>=`, `&&`, `||`, `!`, comparisons with enum values, `HasValue` / `Value` on nullable columns, and `Contains` over a local list ([below](#lists-with-contains)).

```csharp
space.Query<Product>().Where(x => x.Qty < 2 || x.Qty > 6);
space.Query<Product>().Where(x => x.Rating.HasValue && x.Rating.Value == 3);
space.Query<Product>().Where(x => !(x.Qty == 3));
space.Query<Product>().Where(x => x.Level > Tier.Basic);
```

Sources: the `Predicates()` theory in `QueryTests`. `WhereMatchesLinqToObjects` compares each predicate's result with
LINQ-to-objects on the same data.

> **In `0.1.0-alpha.6`, comparing a whole-number column with a fractional constant could return wrong rows. Fixed in `0.1.0-alpha.7`.** The constant could be rounded before comparison (`Qty == 3.5` matched 4; `Qty > 3.5` missed 4). A narrowing cast of the column was affected too (`(int)Weight == 3` missed 3.5). The same conditions affected bulk updates and deletes. While using alpha.6, compare with a constant of the column's own type (`Qty > 3` instead of `Qty > 3.5`) and avoid narrowing casts.

Since `0.1.0-alpha.7`, whole-number columns compare exactly with supported numeric constants. `Qty > 3.5` and `Qty >= 3.5` use `Qty > 3`; `Qty < 3.5` and `Qty <= 3.5` use `Qty <= 3`. Equality to a fractional number matches no rows, and inequality matches every row, including nulls. Values outside the column's range, `NaN` and infinities follow C# comparison rules. Fractional and out-of-range elements in a `Contains` list that cannot equal a stored whole number are dropped.

The rules apply to LINQ, filters, remote reads and bulk predicates. A narrowing cast or a promotion that cannot be represented exactly (for example comparing a `long` column with a `double` at or above the loss-of-integer-precision boundary of 2<sup>53</sup>) is refused with `SPO1013` naming the field. The exact range checks keep the column bare for an index and the plan cache translates promoted shapes for each execution.

## String matching

Use `StartsWith`, `EndsWith` and `Contains` with `StringComparison.Ordinal`. Matching is ordinal, case-sensitive and has no wildcards:
`%`, `_` and `\` match only themselves.

```csharp
Assert.Equal(["alpha"], Names(space.Query<Product>().Where(x => x.Note!.StartsWith("a%"))));
Assert.Equal(["beta"], Names(space.Query<Product>().Where(x => x.Note!.Contains("_"))));
Assert.Equal(["alpha"], Names(space.Query<Product>().Where(x => x.Name.StartsWith("alp"))));
```

Sources: `QueryTests.StringsWithSpecialCharactersMatchLiterally` and `MatchingIsCaseSensitiveAndEmptyTextMatchesNonNullValues`.

- `OrdinalIgnoreCase` and other comparisons are not supported (`SPO1013`).
- The one-argument `StartsWith(string)` and `EndsWith(string)` are accepted, but .NET compares them culture-sensitively in memory, which SQL cannot match. Pass `StringComparison.Ordinal`. The one-argument `Contains(string)` is already ordinal, so it needs no comparison argument.
- Empty text matches every non-null value. A null column never matches.

## Built-in scalar functions

Experimental, since `0.1.0-alpha.5`. Use these operations on stored scalar fields in LINQ `Where` and `OrderBy` / `ThenBy`:

- `string.ToUpper()`, `ToLower()` (including their invariant forms), `Length` and parameterless `Trim()`.
- `DateTime.Year`, `Month`, `Day`, `Hour`, `Minute`, `Second` and `Date` (midnight of the UTC day). The corresponding calendar parts of `DateOnly` and time parts of `TimeOnly` are also available.

```csharp
var filter = SpoFilter.FromLambda<Customer>(c => c.Name.Trim().Length >= 3);
var customers = space.Query<Customer>().Where(filter)
    .OrderBy(c => c.Name.ToUpperInvariant()).ToList();
```

The functions also work in `SpoFilter.FromLambda` and survive a `ToJson` / `FromJson` round-trip. Function expressions in `SpoFilter.Parse` and keyset sort keys are outside this subset. Protected fields, including searchable ones, are refused with a query error. A function given SQL `NULL` returns `NULL`; a comparison then uses the query’s usual null rules. `Length` counts UTF-16 code units, including trailing spaces. `Trim` uses the .NET whitespace set.

SQLite and the in-memory evaluator use .NET invariant casing. PostgreSQL uses the database locale and SQL Server uses the query’s Windows Latin collation, so `ToUpper` and `ToLower` can differ from .NET for characters such as `ß`. Computed text is compared using the provider’s ordinal or binary collation.

### Arithmetic, projections, and group keys

Experimental, since `0.1.0-alpha.5`. Use `+`, `-`, `*`, `/` and `%` over numeric fields and constants, including ordinary widening where the provider stores the wider type. Integer division truncates toward zero. `double` supports arithmetic through division. Floating-point remainder is refused with `SPO1013`. Native decimal columns use the provider's decimal operations. SQLite text decimals are refused. SQLite scaled-integer decimals support addition, subtraction and multiplication with other scaled-integer decimals and with constants; an integer column as the other operand is refused.

```csharp
var summaries = space.Query<OrderLine>()
    .Where(line => line.Quantity * 3 > 100)
    .Select(line => new { Name = line.Name.Trim(), TripleQuantity = line.Quantity * 3 });
var byYear = space.Query<Order>()
    .GroupBy(order => order.OrderedAt.Year)
    .Select(group => new { Year = group.Key, Count = group.Count() });
```

Functions and numeric expressions are computed on the database in projections. A potentially null value-type result needs a nullable projection or group key. Saved arithmetic filters and computed projections work over the middle tier. On SQLite a saved filter takes no `decimal` arithmetic (`SPO1013`), although `Where` with a lambda does. Grouping over the wire is refused with `SPO1216`.

**Integer overflow.** A calculation over integers that leaves 64 bits fails with `SpoValueException` `SPO1262` on every database, in a filter, a sort key, a selection, a group key, an alias, a saved filter and the filter of `ExecuteUpdate` or `ExecuteDelete`. A stream fails when it reaches such a row, after it has returned the rows before it. Every step counts, also one that a later step would bring back into range. Which rows the database evaluates is its own choice, so a row that another condition excludes may or may not fail the query. An overflow of `Sum` or `Average` itself stays `OverflowException`, as LINQ throws it. PostgreSQL and SQL Server report it and an overflow of a calculation with the same error, so there a statement that has both, a `Sum` or `Average` and a calculation that overflows, fails with `OverflowException`.

SQLite computes all integers in 64 bits. A calculation over `int` fields that passes 32 bits and fits 64 therefore keeps its mathematical value in a filter or sort key there, while PostgreSQL and SQL Server fail a calculation over `int` columns at 32 bits, and selecting such a result into an `int` throws `OverflowException`. With a constant, cast the column to `long` (`(long)x.Price * 2`) to get the same 64-bit calculation everywhere. A cast of one of two `int` columns (`(long)x.Price * x.Count`) is refused with `SPO1013`. A view created from a definition is not covered: in a view SQLite still continues with an approximate number past 64 bits. SQLite computes a `decimal` stored as a scaled integer in the same 64 bits, so `+`, `-`, `*` over such values, also inside an alias, and the multiplication by a power of ten that brings two of them to one scale fail with `SPO1262` when they leave that range: `x.Whole + x.Fine` with scales 0 and 4 needs `Whole` to stay below about 922 000 000 000 000, and a product has the scales of both added. PostgreSQL and SQL Server compute these wider and return the value. Arithmetic on `double` values, and on `decimal` values stored in another format, is not covered.

A zero divisor produces SQL `NULL` on SQLite and a database error on PostgreSQL or SQL Server under their normal settings. The in-memory predicate refuses a zero divisor with `SPO1013`. A `NULL` operand propagates through SQL arithmetic.

A `double` result that is not a number differs by database. SQLite has no `NaN`, so a calculation such as infinity minus infinity, infinity times zero or infinity divided by infinity fails there with `SPO1262` instead of being read as `NULL`; a `Sum` or `Average` that is not a number reads as `double.NaN` (in `HAVING` and `ORDER BY` it behaves as `NULL`). PostgreSQL computes `NaN` and treats it as equal to itself; SQL Server stores no infinity. A `NaN` constant or value in a query is refused with `SPO1013` on SQLite and SQL Server, and a filter with `NaN` or an infinity cannot be saved as JSON or sent to a server (`SPO1013`). A `Sum` or `Average` of `double` values can differ from LINQ to Objects in the last bits, because the database adds them in its own way.

## Registered scalar functions

Experimental. A model can register a scalar function by logical name with ordered operand types, a result type and a SQL expression template for its provider. Each numbered placeholder inserts a typed query operand. Fields resolve through the model, and literal operands are bound as parameters.

```csharp
builder.RegisterQueryFunction(new SpoQueryFunctionRegistration(
    "StripText", typeof(string), [typeof(string), typeof(string)],
    new Dictionary<string, string>
    {
        ["SQLite"] = "replace({0}, {1}, '')",
        ["PostgreSQL"] = "replace({0}, {1}, CAST('' AS text))",
        ["SQL Server"] = "REPLACE({0}, {1}, N'')",
    }));

var filter = SpoFilter.FromLambda<Customer>(
    c => SpoQueryFunctions.Call<string>("StripText", c.Name, "-") == "A12");
var saved = SpoFilter.Parse<Customer>("StripText(Name, ?) eq 'A12'", ["-"]);
var restored = SpoFilter.FromJson<Customer>(saved.ToJson());
```

Use the marker in `Where`, `OrderBy` or `Select`. Each operand is a direct stored field or a typed value. The function's declared result type must match the value the database returns, including nullability for value types. Use offset paging for queries that use a registered function.

The application owns the SQL templates. Each provider the model activates must have a template that references every declared operand. Saved text carries a logical name, direct field names and values. The model resolves the name and checks operand count and types when it binds the filter to a query. JSON round trips preserve the same call. For a remote query the server resolves the logical name against its own registry and applies field read grants to the operands. A missing registration, invalid operand shape or in-memory evaluation produces a typed query error.

### Registered aggregates over child collections

Declare an aggregate's result type, operand types and per-provider SQL template using `SpoQueryFunctionKind.Aggregate`. The registration belongs to the model. The template runs over the visible rows of the named child collection, including its tenant, company, link, soft-delete, and read-filter rules. The result on an empty collection follows the template and its declared result type.

```csharp
var saved = SpoFilter.Parse<Customer>("Orders.aggregate(SumOrderNumbers, Number) gt 1");
var byOrderNumbers = space.Query<Customer>().Where(saved)
    .OrderByDescending(customer => SpoQueryFunctions.Aggregate<long, Order>(
        customer.Orders, "SumOrderNumbers", order => new object?[] { order.Number }));
```

Use the aggregate in a filter, projection or offset sort. Filters compare the aggregate with a value, including `null` for a null check. The argument list takes direct child fields and constants, checked in slot order against the active model. The middle-tier server applies its registration and the child's field grants. Trying to evaluate a registered aggregate in memory produces `SPO1013`.

Source `RegisteredChildAggregateTests` and the `registered-child-aggregates` SQL snapshots (experimental).

## C# null semantics

Comparisons follow C#, so the results equal LINQ-to-objects:

```csharp
int? none = null;
Assert.Equal(["beta", "O'Brien"], Names(space.Query<Product>().Where(x => x.Rating == none).OrderBy(x => x.Qty)));
Assert.Equal(["beta", "Alpha", "O'Brien", "", "delta"], Names(space.Query<Product>().Where(x => x.Rating != 5).OrderBy(x => x.Qty)));
```

- `x.Rating == none` with a captured null is `IS NULL`, and `x.Rating > none` matches nothing (`QueryTests.NullCapturedValueFollowsCSharpSemantics`).
- `x.Rating != 5` includes rows where `Rating` is null (`QueryTests.NotEqualOnNullableColumnIncludesNullRows`).
- Two columns of the row compare the same way: `x.A == x.B` is true when both are null, `x.A != x.B` when exactly one is, and `x.A < x.B` is false when either is null. Both columns must store the same type in the same form; text, `bool`, `Guid` and `byte[]` take only `==` and `!=`.
- A text match on a null column is false, so `!x.Note.Contains("a")` returns the rows whose `Note` is null (C# would throw). Every predicate is two-valued, so `!` around it returns exactly the other rows (`NullRuleTests`).

The rule as one table, the same in LINQ, in text and JSON filters and `SpoFilter`, in SQL and in memory (`A` is a stored column, `c` a constant, `B` another column of the same stored type):

| Condition | `A` null, other side a value | `A` value, other side null | Both null |
|---|---|---|---|
| `A == c`, `A == B` | false | false | **true** |
| `A != c`, `A != B` | **true** | **true** | false |
| `A < c`, `A <= c`, `A > c`, `A >= c` (also against a column `B`) | false | false | false |
| `A.Contains(c)`, `StartsWith`, `EndsWith` (the text is null) | false | false (no pattern matches) | false |
| `A in (...)` | the list is searched like any other value; the result is never unknown | | |
| `!` of any condition above | the exact opposite | the exact opposite | the exact opposite |

The one difference from C# is the text match on a null text: it is false where C# would throw, so `!x.Note.Contains("a")` is true for a null `Note`.

## Lists with Contains

`Contains` over a local list, array or set becomes one parameterized `IN (...)`. It works on `Guid`, text, number, `bool`, date and enum columns, also nullable ones, and the `SpoFilter` in-list form (`Qty in (1, 3)`, `SpoFilter.FromLambda`) renders the same statement:

```csharp
int[] quantities = [1, 3, 5];
List<int?> ratings = [5, null];
var ids = selected.Select(p => p.Id).ToArray();
space.Query<Product>().Where(x => quantities.Contains(x.Qty));
space.Query<Product>().Where(x => ratings.Contains(x.Rating));   // Rating IN (5) OR Rating IS NULL
space.Query<Product>().Where(x => !ids.Contains(x.Id));
```

- Every value is a parameter, also text that looks like SQL (quotes, semicolons, comment markers).
- An empty list is a constant false (`!list.Contains(x)` is true), never `IN ()`. A `null` in the list also matches a null column, as in C#, and `!` gives exactly the other rows, null columns included.
- A searchable protected field (`[SpoPrivacy(Searchable = true)]`) is searched by the keyed hash of each value, per tenant; the statement is never put in the plan cache. Any other protected field is refused (`SPO1013`), and so is a `byte[]` column, a list that depends on the row (`new[] { x.A, x.B }.Contains(x.C)`), a comparer argument, and a text (`"abc".Contains(x.Name)`).
- Size: no length limit. PostgreSQL always sends the list as one array parameter. SQLite and SQL Server send one parameter per value while the statement fits their parameter limit (32 766 and about 2 100) and otherwise the whole list as one parameter of JSON text (`json_each`, `OPENJSON`); the values are written by the serializer and stay data. On a column [mapped to an existing storage type](existing-databases.md) the same holds, with the values converted to the column's stored type first: PostgreSQL sends one array of the column's type (integers of any width as `bigint[]`, text as `text[]`, `varchar[]` or `bpchar[]`, plus `numeric[]` and `timestamp[]`), and SQL Server sends JSON for integer (`tinyint` to `bigint`), `decimal`, text and `datetime2(6)` or narrower columns. A value outside a narrow column (`40000` for a `smallint`) matches no row and fails nothing, also under `!`. What that form cannot carry exactly is refused with `SPO1013` before anything is sent: a long list of a floating-point column, a text with half of a surrogate pair, and on SQL Server a long list over a mapped `datetime`, `datetimeoffset` or `datetime2(7)` column, which keep one parameter per value. Nothing is ever cut off or filtered in memory.
- A query with a list is translated each time; it is not served from the plan cache.

Sources: `QueryInListTests`, `SearchableFieldTests.AListContainsOnASearchableFieldHashesEachValueIsNeverCachedAndStaysPerTenant`, and the golden file `in-lists.sql` of each provider.

## OrderBy and ThenBy

```csharp
Assert.Equal(["O'Brien", "beta", "", "delta", "Alpha", "gamma", "alpha"],
    Names(space.Query<Product>().OrderBy(x => x.Rating).ThenByDescending(x => x.Qty)));
Assert.Equal(["gamma", "delta", "beta", "alpha", "O'Brien", "Alpha", ""],
    Names(space.Query<Product>().OrderByDescending(x => x.Name)));
```

Source: `QueryTests.OrderByAndThenByUseColumns`.

- Null values sort **first** when ascending and **last** when descending, as in LINQ to objects, on every provider. SQLite and PostgreSQL render `NULLS FIRST` / `NULLS LAST` where needed. SQL Server uses its equivalent ordering of nulls (`QueryTests.NullOrdersLikeLinqToObjects` compares against LINQ to objects for a nullable `int` and a nullable string).
- Sort keys can be stored columns, supported scalar functions such as `x.Name.Length`, supported numeric expressions such as `x.Qty + 1`, value aliases and child totals. See [built-in scalar functions](#built-in-scalar-functions) and [conditions over children](#conditions-over-children-any-all-and-count). Source: `QueryFunctionTests.AFunctionCanOrderRowsAndBreakTiesWithASecondKey`.
- String order is binary, so `"Alpha"` sorts before `"alpha"`. PostgreSQL and SQLite (in a UTF-8 database, its default) order by code point, which differs from .NET `StringComparer.Ordinal` between characters outside the Basic Multilingual Plane (many emoji) and characters from U+E000 to U+FFFF; SQL Server orders by UTF-16 code units, as .NET does. This applies unless the column declares a collation or the query passes a culture comparer: `OrderBy(x => x.Name, StringComparer.Create(culture, ignoreCase))` sorts in that culture's order in SQL, on SQLite, PostgreSQL and SQL Server, when the model declares it (see [Text comparison and collations](text-comparison.md#order-one-query-by-a-culture)). Any other comparer is refused (`SPO1013`), never ignored.
- With `OrderBy`, `Skip` or `Take`, the primary key is appended as the last key, so the order is deterministic. **Without `OrderBy`, rows come in database order**: no `ORDER BY` is sent (as in EF Core), so the order can differ between providers and plans; add an `OrderBy` wherever the order matters (`ToPage`, `ToPageAfter` and server-mode collections already require one). The key order of UUIDv7 keys is insertion order (`QueryTests.OrderByIdIsInsertionOrderForUuidV7`, which orders explicitly).
- PostgreSQL renders `NULLS FIRST` / `NULLS LAST` only for a sort key that can be NULL (a nullable column, a column read through a reference path, or a column of an optional hierarchy level); on a key that cannot be NULL, plain `ASC` / `DESC` gives the same order and lets PostgreSQL use an index.
- A `ThenBy` on a column that is already a sort key (with the same collation) is dropped: it cannot change the order, and SQL Server refuses a column repeated in `ORDER BY`. The first one stays, so `OrderBy(x => x.Qty).ThenByDescending(x => x.Qty)` sorts ascending.
- Enums stored as text: `SpoEnumFormat.TextCamelCase` can be filtered only with `==` and `!=` and cannot be ordered, because its text order is not the value order. `SpoEnumFormat.TextPascalCase` (TY-03) orders by name, with the provider's ordinal/binary collation, so `Tuesday` sorts after `Monday` and before `Wednesday` whatever the values are; it accepts every comparison. Integer enums (the default) keep their value order.
- `byte[]` columns can be compared with `==` and `!=` (and `null`) on every provider, byte by byte (`QueryTests.BytesCompareByEqualityAndInequalityOnly`): a 32-byte hash lookup finds exactly its row, an empty array is a value and not null, and `!=` keeps the rows with null, as C# does. They cannot be ordered, ranged or searched with `Contains` (`SPO1013`), and a `decimal` column on SQLite unless the model stores decimals as `SpoDecimalFormat.ScaledInteger` (PostgreSQL always can). On SQLite, a `DateTimeOffset` column is comparable only with the `TextUtc` storage format (`SpoStorageFormats.DateTimeOffset`); the default `TextRoundTrip` cannot be compared. PostgreSQL and SQL Server use native timestamp storage and compare the instant. A `DateTime` column can be ordered and filtered in both `SpoStorageFormats.DateTime` formats. Plain LINQ and saved filters make comparisons by UTC instant, including when a value has kind `Local`. A value of kind `Unspecified` is refused with `SPO1013`. `TextUtc` also refuses comparison constants with sub-microsecond ticks. Bulk assignments require UTC `DateTime` values, as a tracked save does. See [Not supported yet](#not-supported-yet).

## Skip and Take

```csharp
var q = space.Query<Product>().OrderBy(x => x.Qty);
Assert.Equal(["beta", "Alpha"], Names(q.Skip(1).Take(2)));
Assert.Equal(["delta"], Names(q.Skip(6)));
```

Source: `QueryTests.SkipAndTakePage`.

- A negative `Skip` count is treated as 0, and a negative or zero `Take` count returns no rows.
- `Skip` and `Take` can follow `Where` and `OrderBy`, and stacked `Skip` calls add up. `Where`, `OrderBy` or `Skip` after `Take` or `Skip` is not supported (`SPO1013`): SQL would filter before paging, LINQ after.

## Pages with ToPage

```csharp
SpoPage<Invoice> page = space.Query<Invoice>().Where(i => i.Open).OrderBy(i => i.Date).ToPage(page: 3, size: 50);
// page.Items, page.PageNumber, page.TotalCount, page.TotalPages, page.HasNext, page.HasPrevious

var withTotals = space.Query<Invoice>().OrderBy(i => i.Date)
    .ToPage(1, 50, t => new { Sum = t.Sum(i => i.Total), Count = t.Count() });   // withTotals.Totals.Sum
```

Source: `PagingTests` (SQLite, PostgreSQL, SQL Server), golden files `paging.sql`. Experimental; there is also `ToPageAsync`.

- A page needs an `OrderBy` (`SPO1280` without one). The primary key is always the last sort key, so equal keys never overlap between pages (`TheLastSortKeyIsTheIdSoEqualKeysPageWithoutOverlap`).
- `page` starts at 1 and `size` is 1 to the model's maximum (1000, `UseMaxPageSize`); anything else is an `ArgumentOutOfRangeException`, never corrected silently. Page number and size are statement parameters.
- A page is one statement, reading one row more than `size` to know `HasNext`, plus one `COUNT` statement for `TotalCount`. `count: false` leaves the count out (`TotalCount` and `TotalPages` are null). The count carries every filter of the rows (soft delete, tenant, company, query filters); only the sort and the limit are left out, and a grouped query is counted as a subquery, so it counts groups (`AGroupedQueryIsCountedAsASubquery`).
- With totals, the aggregates and the count are **one** statement over the filtered query: `Count`, `LongCount`, `Sum`, `Min`, `Max` and `Average` of stored columns, in a new object or alone. A `decimal` is summed exactly. `Min`, `Max` and `Average` of a column that is not nullable over no rows throw `InvalidOperationException`, as in LINQ.
- The rows follow the identity map like every query: a tracked object wins with its values, and a row this ObjectSpace marked for delete is hidden, so a page can hold fewer than `size` items while `TotalCount` is the database count (`ARowMarkedForDeleteIsHiddenAndTheCountStaysTheDatabases`). The statements are not one snapshot.
- A query that already uses `Skip` or `Take` is `SPO1013`.

## Pages by cursor with ToPageAfter

```csharp
var page = space.Query<Invoice>().Where(i => i.Open).OrderBy(i => i.Date).ToPageAfter(cursor: null, size: 50);
// page.Items, page.NextCursor (null at the end), page.TotalCount (only with count: true)
var next = space.Query<Invoice>().Where(i => i.Open).OrderBy(i => i.Date).ToPageAfter(page.NextCursor, 50);
```

Keyset paging reads after the last ordered key of the preceding page. Inserts and deletes before that key do not shift the boundary as they do with `Skip`. The cost depends on the query and its indexes, and each page sees the data available when it runs. Experimental; there is also `ToPageAfterAsync`. Source: `CursorPagingTests` (SQLite, PostgreSQL, SQL Server), golden files `keyset-paging.sql`.

- The order is the query's order plus the primary key; a key that can be `NULL` sorts as everywhere (first ascending, last descending). The condition "after the last row" compares with the same operand `ORDER BY` uses, so the same collation and the same idea of equality (SQL Server ignores trailing spaces in both), and `NULL` keys, path keys (`x.Customer.Name`) and mixed directions work. SQLite and PostgreSQL use `(a, b) > (@1, @2)` where every key is never null, in one direction and sorted by the bare column; everything else is the expanded form.
- Every type a query can order by pages, enums of any underlying type and the legacy columns of an existing database (`IsDeleted` over a delete marker, `Version` over a lock counter) included.
- The cursor holds the key values of the last row **the database returned**, not an edited or delete-marked instance this ObjectSpace holds, so the next page continues at the right row.
- The cursor is **signed (HMAC-SHA256), not encrypted**: it is URL-safe text of at most 1 024 characters and anyone who has it can read the sort-key values of one row. Never sort by a field that must stay secret from the holder of the cursor. A cursor is refused before any SQL for another query (`SPO1284`), a key the application no longer has (`SPO1283`) or any change (`SPO1282`); `SPO1285` says the next cursor would be too long.
- Set keys with `SpoModelBuilder.UseCursorKeys` (1 to 8 keys of 32 to 1 024 bytes; the first signs, all verify, so a key can be rotated). **Without them each process has one random key: cursors stop working after a restart and between several app servers, and are refused as `SPO1283` (Expired), never silently. Production and multi-server hosts must configure keys.** Keys are secrets: keep them in configuration or a secret store, never in code.
- **What to do with a refused cursor.** `Invalid` (`SPO1282`): the text was changed or is not a cursor; answer with a bad request. `Expired` (`SPO1283`): the signing key is gone (a restart without configured keys, or a key removed from the list); start again from the first page. `NotThisQuery` (`SPO1284`): the cursor is genuine but belongs to another query: other filter values, order, tenant, company set or the context's security version, or a cursor issued by an earlier build of Frelis SPO; start again from the first page. None of them names the cursor, a key or a value, and none runs SQL (`CursorTokenTests`).
- **Rotating keys.** Put the new key first and keep the old one in the list until the cursors it signed are no longer in use; then remove it. Keys come from `UseCursorKeys` or the configuration key `Spo:Cursor:Keys` (see [configuration](configuration.md)).
- The cursor does not hide the sort values (see above), and the fingerprint inside it covers the filters the context adds (tenant, companies, soft delete, global and query filters), so a cursor is useless for another tenant or another set of rights.
- Not with `Skip`, `Take`, `Select`, `GroupBy` or `Join` (`SPO1013`), and an `OrderBy` is needed (`SPO1280`). No backward cursors yet.

A cursor belongs to the active company set that issued it. Another ObjectSpace using the same set can resume it, regardless of the order in which the companies were supplied. A different set returns `NotThisQuery` (`SPO1284`) before reading a page (`CursorCompanyScopeTests`).

For local queries over a single table, pages with different cursor values can reuse a rendered SQL template. Sort keys, direction, collation, and the shape of the filter determine reuse. Each page binds its own cursor values.

## Lookup lists

```csharp
List<SpoLookupItem<Guid>> items = space.Query<Customer>().ToLookupList<Customer, Guid>();   // sorted by the default property
space.SetReference(order, o => o.Customer, items[0].Id);                                     // assigns by key, loads nothing
```

Source: `LookupListTests` (SQLite, PostgreSQL, SQL Server), golden file `lookup-list.sql`. Experimental; there is also `ToLookupListAsync`.

- The list selects only `Id` and the class's default property (`[DefaultProperty]` on the class, or on a parent): two columns, a projection, so nothing is tracked. It is sorted by the default property unless the query is already sorted. The usual filters apply (soft delete, tenant, company, query filters, global filters).
- C# cannot infer the key type, so it is written out: `ToLookupList<Customer, Guid>()`.
- A class without a default property, or one whose default property is not a text, is `SPO1281` (`AnEntityWithoutADefaultPropertyIsATypedError`).
- `SetReference` takes a tracked object, the reference property and the target's key. Only the key column is saved, and the reference reads as not loaded until first use (`AssigningByAnItemsKeyWritesTheKeyAndTheTargetLoadsOnFirstUse`).

## Streaming with AsEnumerable and AsAsyncEnumerable

```csharp
foreach (var row in space.Query<Invoice>().OrderBy(i => i.Date).ReadOnly().AsEnumerable())
    Export(row);                                              // one open reader, one object at a time

await foreach (var row in space.Query<Invoice>().AsAsyncEnumerable(cancellationToken))
    Export(row);
```

Source: `StreamingTests` (SQLite, PostgreSQL, SQL Server), `SqlServerStreamingTests` (SQL Server). Experimental. All three providers read row by row (SQL Server uses `CommandBehavior.SequentialAccess` on `Stream`/`StreamAsync`).

- **The ObjectSpace is busy from the first row until the sequence is disposed.** Every other member except `Cancel()` and `CancellationToken` is `SPO1010`: a query, a commit, a lazy read of a streamed object (`AnotherCallWhileTheStreamIsOpenIsConcurrentUseAndTheSpaceWorksAfterwards`). Commit after the loop, or use a second ObjectSpace. A `foreach` disposes the sequence when it ends, breaks or throws (`ABreakClosesTheReaderAtOnce`, `AThrowInTheLoopClosesTheReader`); a hand-written enumerator must be disposed.
- Objects are tracked like any query result, so memory grows by one object per row. With `.ReadOnly()` they are not tracked and memory stays flat (`ReadOnlyStreamingOfManyRowsKeepsAllocationsPerRowFlatAndStreamedRowsCollectable`).
- `Cancel()` or the token stops the stream before the next row with `OperationCanceledException` and the reader is closed (`CancelInTheMiddleStopsBeforeTheNextRowAndTheSpaceWorksAfterwards`).
- Load hooks run for each object as it is made; streamed objects join no load group. A row of an object this ObjectSpace marked for delete is left out.
- A projection streams; a query that ends in a single result or a scalar is `SPO1013`. A query with `Include`, or with an explicit chunk size, streams in chunks (below).
- `AsEnumerable()` on an ObjectSpace query is this method, not LINQ's buffering one, whenever `Frelis.SPO.Core.Query` is imported.

### Chunked streaming and Include

```csharp
foreach (var owner in space.Query<Owner>().Include(o => o.Items).OrderBy(o => o.Name).AsEnumerable())   // chunks of 100
    Export(owner);
foreach (var owner in space.Query<Owner>().OrderBy(o => o.Name).AsEnumerable(chunkSize: 500))
    space.CommitChanges();                                                                         // allowed: the space is idle
```

Source: `ChunkedStreamingTests` (SQLite, PostgreSQL, SQL Server). The keys of the query are read first (one statement); then each chunk of 1 to 1000 objects is a buffered read with the query's `Include` (one statement for the objects, one keyed load per included path), so no reader is open while the loop runs (`AnIncludeStreamsInChunksOfKeysAndKeyedLoadsAndEqualsTheBufferedRead`).

- The ObjectSpace is idle while a chunk is handed out and between chunks: queries and commits inside the loop work, and their changes show in later chunks (`ACommitInsideTheLoopWorksAndItsChangeShowsInLaterChunks`).
- **Each chunk is consistent on its own, not the whole stream.** The keys and their order are fixed when the stream starts: a row changed or deleted between chunks is seen in its new state (or not at all), a row added later is not seen. The key list stays in memory. For a snapshot, run a buffered query inside a transaction block.
- Allowed: `Where`, `OrderBy`/`ThenBy`, `Include`, `IncludeDeleted`, `OnlyDeleted`, `IgnoreFilter`, `ReadOnly`; paging, projections, groups and joins are `SPO1013`.

## Server-mode collection for grids

```csharp
using var rows = space.CreateServerCollection<Invoice>(q => q.Where(i => i.Open).OrderBy(i => i.Date), pageSize: 100);
var count = rows.Count;          // one count statement, cached until Refresh()
var row = rows[5000];            // the page around the index, a small page cache
rows.Sort("Total desc, Customer.Name");                    // replaces the definition's order, one Reset
rows.Filter(SpoFilter.Parse<Invoice>("Total gt 100"));     // on top of the definition, one Reset
var later = await rows.GetItemAsync(7000);                // async members for a browser host
```

Source: `ServerCollectionTests`, `ServerCollectionBehaviorTests` (SQLite, PostgreSQL, SQL Server). Experimental.

- It is an `IReadOnlyList<T>` that raises `CollectionChanged` with `Reset` and nothing else (after `Refresh()`, `Sort`, `Filter`, or a stale count, below); rows are not observed one by one. No UI library is involved.
- It opens **its own connection** and runs read-only queries on its own ObjectSpace, so your ObjectSpace tracks nothing for it and is never busy because a grid scrolls (`ReadingThreeIndexesIsOneCountAndTwoPagesAndTheUsersSpaceDoesNothing`, `TheUsersSpaceCanCommitWhileTheCollectionLoadsOnAnotherThread`). One connection per open collection: it is meant for desktop use. A database that exists per connection only (in-memory SQLite) cannot be shared; an ObjectSpace made on the application's own connection cannot create one.
- **Neighbors by keyset, jumps by offset.** The first page and a page next to a cached page (the one after it) are read with `ToPageAfter` from the cursor the cached page holds, so scrolling forward costs the same at any depth; a jump to a page whose neighbor is not cached uses offset. A definition without `OrderBy` always uses offset. The cursor is signed like every `ToPageAfter` cursor (configure `UseCursorKeys` in production); a cursor the query cannot issue falls back to offset (`ScrollingForwardUsesKeysetAfterTheFirstPageAndAJumpUsesOffset`).
- **`Sort(string)` and `Filter(SpoFilter)`** go through the closed grammar and the filter model (names are checked against metadata, values are parameters). `Sort` replaces the order the definition gave (the primary key stays the last key); `Sort(null)` goes back to it. `Filter` replaces the collection's previous filter and is added to the definition's own conditions; `Filter(null)` removes it. Each drops the cache and the count and raises one `Reset`. A refused sort or filter (`SPO1230`, a hostile text) changes nothing and raises nothing (`SortAndFilterChangeTheResultsAndRaiseOneResetEach`, `AHostileOrBadSortOrFilterIsTheTypedErrorAndLeavesTheCollectionAsItWas`).
- **Stale count.** If a page comes back shorter than the count promised (rows deleted by another connection), the collection counts again, drops its cache and raises one `Reset`; an index past the new end is `ArgumentOutOfRangeException`, and no index returns a wrong row afterwards. A change that leaves every page full (a row deleted at the top shifts the rows below it) cannot be seen without a statement: call `Refresh()` (`RowsDeletedByAnotherConnectionMakeAShortPageAndTheRecountResetsTheList`, `AnIndexStillInRangeAfterTheRecountReturnsTheRowThatIsThere`).
- **Async access.** `GetItemAsync(index)`, `GetCountAsync()` and `RefreshAsync()` work in a host that refuses synchronous database calls (a browser: the synchronous indexer and `Count` are refused with `SPO1091` unless the page or count is cached) (`TheAsyncMembersWorkInAHostThatRefusesSyncDatabaseCalls`).
- Rows are read-only objects: a setter throws `SPO1089`. To edit, use `space.GetObject(row)`, commit, then `rows.Refresh()` (`RowsAreReadOnlyAndAnEditThroughTheUsersSpaceShowsAfterARefresh`).
- The definition may filter, sort, include and use reference paths; `Skip`, `Take`, `Select`, `GroupBy` and `Join` are `SPO1013`. The page size is 1 to the model's maximum. Dispose the collection before the ObjectSpace it came from; after `Dispose`, every member throws `ObjectDisposedException`.
- The analyzer `SPO0091` flags a definition that pages (see [Showing the SQL](#showing-the-sql)). The cursor of a collection needs `UseCursorKeys` in production like any other (see [Pages by cursor](#pages-by-cursor-with-topageafter)).

### Querying read-only views

Database views declared with `[SpoView]` and `SPOBaseView` / `SPOBaseView<TKey>` support the full read and list surface — `Query<TView>`, `FindObject`, `GetObjectByKey`/`GetObjectByKeyAsync`, `ToPage`, `ToPageAfter`, `SpoFilter`, `OrderBy(string)`/`ThenBy(string)`, `ToLookupList`, chunked `AsEnumerable`/`AsAsyncEnumerable`, and `CreateServerCollection<TView>`. View rows are never tracked, and write attempts fail closed with `SPO1390`. See [Views](views.md).

## Lite objects

A `SPOLiteObject<TKey>` entity has no soft delete and no version:

- `Delete` and the next save remove the row for real. Queries have no deleted filter, so `IncludeDeleted()` on a lite object is `SpoQueryNotSupportedException` (SPO1013).
- An update changes the changed columns by `Id` only. A save whose update or delete finds no row (it was removed since it was read) fails with `SpoObjectSpaceException` (SPO1021) and writes nothing.
- Where, OrderBy, Count and the rest work as for the other base classes.

```csharp
[SpoEntity("4d0c1f8e-2a6b-4c3d-9e7f-5a1b2c3d4e51")]
public partial class LiteNote : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
}
```

Source: `LiteObjectSaveTests`, the `LiteNote` class.

To get a version, use `SPOObject<TKey>` or `SPOBaseObject`: the `Version` column is on by default and is checked on every update and delete (see [Transactions](transactions.md)). A save whose row has moved on fails with `SpoConcurrencyException` (SPO1017) and writes nothing.

## Switching off SPOBaseObject features

A model can switch soft delete and versioning off for every `SPOObject<TKey>` and `SPOBaseObject` entity. The default keeps both. A class can switch either on or off for itself with `[SpoSoftDelete(bool)]` and `[SpoVersioning(bool)]`, and the class wins over the model:

```csharp
new SpoModelBuilder().UseSoftDelete(false).UseVersioning(false);
```

- `UseSoftDelete(false)`: `Delete` removes the row, queries have no deleted filter, and `IncludeDeleted()` is SPO1013.
- `UseVersioning(false)`: updates and deletes match by key alone. A row that was deleted elsewhere still fails the save with SPO1021.
- Audit times (`CreatedAt`, `ModifiedAt`) cannot be switched off.

A switched-off feature has no columns: schema creation and CheckOnly leave them out, so an existing table only needs the remaining columns. A switch flipped on an existing database is not migrated; CheckOnly names the extra or missing columns.

## Keeping supplied audit times

Imports and sync often carry the times of the source system. `KeepSuppliedAuditTimes()` keeps the times the application supplies (AUD-01). It is off by default, and the default stamps every save as before:

```csharp
new SpoModelBuilder().UseBaseObject(o => o.KeepSuppliedAuditTimes());
```

- The times reach the object through the entity's own code: `CreatedAt` and `ModifiedAt` have protected setters, so give the
  entity a method that sets them, as shown under [tracking](tracking.md#system-fields-only-frelis-spo-fills).
- On an insert, a `CreatedAt` or `ModifiedAt` set to a non-default value is kept. A default value is stamped with the commit time.
- On `Update`, a `ModifiedAt` the application changed since the entity was loaded or last saved is kept. A default value, or a `ModifiedAt` that is unchanged, is stamped with the save time.
- `CreatedAt` and `CreatedBy` are kept at the insert only. A changed `CreatedAt` or `CreatedBy` on an object that was already saved is refused at the commit with SPO1083, with or without this setting (see [tracking](tracking.md)).
- A kept value follows the storage rules of the model's date format, and nothing is rounded. It must be UTC (SPO1007). Ticks finer than a microsecond fail with SPO1022 on PostgreSQL and in the text format; the SQLite ticks format keeps them.
- It is a model setting, not a per-entity one, and audit times are always on.
- The `Committing`, `ObjectSaving` and `ObjectDeleting` events run before the times are stamped, so their handlers see what the application set (see [audit rows](audit-rows.md)).

Source: `SuppliedAuditTimesTests`, which runs on SQLite and PostgreSQL.

An entity can set its own switches with `[SpoSoftDelete]` and `[SpoVersioning]`. An entity's own value wins over the model's, and a switch it does not name keeps the model's setting:

```csharp
[SpoEntity("86299092-4390-57b4-964d-1c38d128ef6d")]
[SpoSoftDelete(false)]   // this entity deletes for real; versioning follows the model
public partial class Gizmo : SPOBaseObject { }
```

The attributes apply to `SPOObject<TKey>` and `SPOBaseObject` entities; on a lite object they are an error (SPO0041).

## Named global filters and IgnoreFilter

A class can declare a rule that hides rows from every read, under a name:

```csharp
[SpoEntity("feaf96e1-7946-5d3f-a052-7cdcd6b083b3")]
public partial class Product : SPOObject<int>
{
    [SpoField(1)] public bool Active { get => field; set => SetPropertyValue(nameof(Active), ref field, value); }

    [SpoGlobalFilter("active", CanIgnore = true)]
    public static SpoFilter OnlyActive { get; } = SpoFilter.FromLambda<Product>(x => x.Active);
}
```

Queries, counts, lazy loads and `GetObjectByKey` then do not see inactive products. `query.IgnoreFilter("active")` leaves
that filter out of one query (its own rows; `Include`s keep every filter). A filter declared without `CanIgnore = true`
cannot be ignored (`SPO1166`), an unknown name is `SPO1165`, and the tenant, the company and the registered query filters
can never be ignored. It is experimental; see [security and tenancy](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/architecture/security-and-tenancy.md).

## Soft-deleted rows and IncludeDeleted

Soft-deleted rows are hidden by default. `IncludeDeleted()` includes them, and the entity's `IsDeleted` flag tells them apart:

```csharp
Assert.Equal(["alpha"], Names(check.Query<Product>().IncludeDeleted().Where(x => x.IsDeleted)));
Assert.Empty(check.Query<Product>().Where(x => x.IsDeleted).ToList());
```

Source: `QueryTests.SoftDeletedRowsAreHiddenUnlessIncluded`. Entities deleted in the same ObjectSpace but not yet saved stay out of the results.

## ToListAsync

```csharp
var rows = await query.ToListAsync(cancellationToken);
```

Source: `QueryTests.ToListAsyncMatchesToList`. It returns the same rows as `ToList()` and honors the cancellation token.

## Queries and pending changes

For a persistent entity, `Query<T>()` matches rows using stored values. Even an `Id` equality in a LINQ query reads the database. The identity-map shortcut belongs to [`FindObject`](objectspace.md#findobject-and-pending-changes).

- Tracked entity results such as `ToList`, `First` and `Single` skip objects pending deletion. When a stored row matches, its tracked instance can have current values that differ from the values used to match it.
- Scalar terminals such as `Count`, `LongCount`, `Any` and aggregates operate on stored rows. Pending inserts and edits do not affect them, and a row pending deletion still participates until the delete is committed. Projections also use stored values.
- The usual visibility rules still apply to stored rows. For instance, soft-deleted rows are hidden by default.

Sources: `SingleResultTests`, `ProjectionTests`, `AggregateTests`.

## Single results, Count and Any

```csharp
var cheapest = space.Query<Product>().Where(x => x.Active).OrderBy(x => x.Qty).First();
var total = space.Query<Product>().Count(x => x.Qty >= 3);
var exists = await space.Query<Product>().AnyAsync(x => x.Name == "alpha", cancellationToken);
```

Source: `SingleResultTests.SyncOperatorsMatchLinqToObjects` and `AsyncOperatorsMatchSyncOnes`.

- `First`, `FirstOrDefault`, `Single`, `SingleOrDefault`, `Count`, `LongCount` and `Any` work with and without a predicate, and each has an async twin (`FirstAsync`, `CountAsync`, `AnyAsync`, and so on) that takes a `CancellationToken` last. A predicate is the same as a `Where`; after `Skip` or `Take` it is not supported (`SPO1013`).
- `First` and `Single` limit the database read to one or two rows respectively, with room for tracked rows pending deletion when returning entities. Without `OrderBy` the rows come in key order, so the result is deterministic.
- An empty result for `First` or `Single`, or a second row for `Single`, throws `InvalidOperationException` as in LINQ; the message comes from the language resources. `FirstOrDefault` and `SingleOrDefault` return `null`.

## Additional terminals

```csharp
var products = space.Query<Product>().Where(p => p.Active);
var allInStock = await products.AllAsync(p => p.Qty > 0, cancellationToken);
var last = await products.OrderBy(p => p.Name).LastOrDefaultAsync(cancellationToken);
var byName = await products.ToDictionaryAsync(p => p.Name, cancellationToken: cancellationToken);
```

- `All(predicate)` checks that the database has no counterexample. An empty query satisfies it. `Contains(value)` checks an entity by key or matches a scalar selected by the query. `AllAsync` and `ContainsAsync` use the same rules. These predicate forms require an unpaged query; scalar `Contains` takes a supported scalar `Select`.
- `Last` and `LastOrDefault` require an explicit order on an unpaged query. They reverse the complete order, including its key tiebreaker. The async forms also accept a filter predicate.
- `ElementAt` and `ElementAtOrDefault` require an explicit order and use a zero-based offset. An index outside the result throws `ArgumentOutOfRangeException` or returns the default value, respectively. Their async forms accept an integer index.
- `ToArrayAsync` and `ToDictionaryAsync` asynchronously materialize query results. Dictionary selectors and comparer operate on those results, and duplicate keys raise the usual dictionary error.

## Aggregates

`Sum`, `Min`, `Max` and `Average` run in SQL over one column, after `Where`, `Skip` and `Take`. They follow LINQ: `Sum` of nothing is zero, `Min`, `Max` and `Average` of nothing throw `InvalidOperationException` for a non-nullable column and return null for a nullable one, and nulls are skipped. Each has an async twin that takes the selector and a `CancellationToken` last (`SumAsync`, `MinAsync`, and so on).

```csharp
var total = space.Query<Sale>().Where(s => s.Region == "north").Sum(s => s.Qty);
var latest = await space.Query<Sale>().MaxAsync(s => s.Due, cancellationToken);
```

Source: `AggregateTests`, which compares each result with LINQ-to-objects over the same rows.

- `Sum` and `Average` work on `int`, `long` and `double` columns and their nullable forms. An integer `Sum` that does not fit throws `OverflowException`, as LINQ does.
- `Min` and `Max` also work on `DateTime` and `DateTimeOffset`. On SQLite a `DateTimeOffset` needs the `TextUtc` storage format.
- `Sum` and `Average` also work on `decimal` where the column is queryable: `Average` is the exact sum divided by the count as a `decimal`, never floating point (`ScaledDecimalTests.AnAverageIsExactDecimalAndNeverFloatingPoint`).
- **Limit on SQLite:** a `decimal` sum is the sum of the scaled integers in 64 bits, so its largest value is about 9.2 × 10^18 divided by 10^scale (about 92 000 000 000 000 000 at scale 2). Past that, `Sum`, `Average` (also when the mean itself would fit), their `GroupBy` forms and page totals throw `OverflowException`, never a wrong number. PostgreSQL and SQL Server sum wider and return the value (`ScaledDecimalTests.ASumPastTheScaledRangeOfSqliteIsAnOverflowAndNeverAWrongNumber`).
- Refused with `SPO1013`: `decimal` columns on SQLite with the default `Text` format, `string` and `enum` columns (LINQ orders strings by culture, SQL by bytes), `bool`, ordering `byte[]` (equality is allowed), a SQLite `DateTimeOffset` with the default `TextRoundTrip` storage, a selector that converts the column (`x => (long)x.Qty`), and an aggregate after `Select`.
- Known differences from LINQ, not covered by a test: an `int` `Sum` is checked against the column's type only at the end, so a sum that goes past `int.MaxValue` on the way and comes back inside it is accepted here and throws in LINQ. `Average` of large `long` values may differ in the last digits, because SQLite accumulates in floating point.
- Like `Count`, an aggregate reads the database. An entity deleted in the ObjectSpace but not yet saved is still counted. Such rows should be left out; that gap is in `Count` and is not fixed by this change.

### Evaluate a filter

Experimental. Use `Evaluate` when you have a `SpoFilter` and need one aggregate. The database applies the same filters, soft-delete rules, tenant and company scope, and field grants as a query. The same calls work over the middle tier for supported queries.

```csharp
var north = SpoFilter.FromLambda<Sale>(s => s.Region == "north");
var total = space.Evaluate<Sale, int>(north, q => q.Sum(s => s.Qty));
var largest = await space.EvaluateAsync(typeof(Sale), SpoAggregate.Max, nameof(Sale.Qty), north, cancellationToken);
```

The typed expression is one terminal directly on its query parameter. Use `Count()`, `LongCount()`, `Any()`, or `Sum`, `Min`, `Max` or `Average` with a selector. The runtime overload takes a mapped scalar property name for `Sum`, `Min`, `Max` and `Average`, or null for `Count` and `Exists`. It returns the boxed result and requires dynamic code and the mapped property to be available at run time. Both forms use the aggregate and empty-set rules described above.

## Select into a read-only shape

A projection is an optional, read-only shape for speed: reading a few columns without building the entity. It is not a layer; the business objects remain what the application works with and changes.

```csharp
var names = space.Query<Product>().Select(x => x.Name).ToList();
var rows = space.Query<Product>().Where(x => x.Active).OrderByDescending(x => x.Qty)
    .Select(x => new { x.Name, Quantity = x.Qty }).ToList();
var record = space.Query<Product>().Select(x => new ProductRow(x.Name, x.Qty)).ToList();
var cards = space.Query<Product>().Select(x => new ProductCard { Title = x.Name, Rating = x.Rating }).ToList();
```

Source: `ProjectionTests.SingleColumnProjection`, `AnonymousTypeProjection`, `ConstructorProjectionIntoARecord` and `ObjectInitializerProjection`.

- `Select` comes last, after `Where`, `OrderBy`, `Skip` and `Take`. The target can be a single column, an anonymous type, a record or class built by constructor, or a class built by object initializer. `First`, `Single`, `Count`, `Any` and the async twins work after it (`ProjectionTests.WorksWithSingleResultOperatorsAndAsync`).
- Select stored columns and [supported scalar expressions](#arithmetic-projections-and-group-keys) over fields of the entity. A nullable value needs a nullable result. Selectors that return a nested object, the entity itself or a standalone constant fail with `SPO1013`. The database returns the selected values.
- Results are new instances. They are never tracked and never come from the identity map, so changing one and calling `CommitChanges` writes nothing (`ProjectionTests.ResultsAreNeverTrackedAndSavingWritesNothing`). Values come back through the same stored formats as entities: `Guid`, `DateTime` as UTC, `decimal` with its scale, `DateTimeOffset` with its offset, enums, `bool` and `byte[]` (`ProjectionTests.ValuesReadBackExactlyThroughTheStoredFormats`).
- A projection reads the database, like `Count`: unsaved changes in the ObjectSpace are not reflected, and an entity pending deletion still appears until the delete is saved (`ProjectionTests.ProjectionReadsTheDatabaseNotPendingChanges`). Soft-deleted rows are hidden unless `IncludeDeleted()` is used.

For projections and grouped results, the source generator creates factories for anonymous shapes and accessible
result types declared in the same assembly when their construction appears directly in a C# expression lambda.
The runtime matches the exact constructor and the member assignment order. Other selectors bind a constructor
and setters from the expression metadata. Both paths work without emitting IL for row materialization. Closed
application expressions that supply arguments to a query can still use the .NET expression interpreter.

## Comparing a reference

A reference property is one column that holds the target's `Id` ([associations](associations.md)). Three forms compare that
column, and they produce the same statement:

```csharp
space.Query<Order>().Where(o => o.Customer == customer);   // an object of the ObjectSpace, or a read-only one
space.Query<Order>().Where(o => o.Customer.Id == id);
space.Query<Order>().Where(o => o.CustomerId == id);        // the [SpoKeyOf] property
```

Source: `ReferenceQueryTests.TheThreeFormsCompareTheSameColumnWithTheSameStatement`, `TheFormsWorkOnEitherSideAndWithNotEqual`, `EveryKeyTypeComparesThroughEachForm`.

- `==` and `!=` only; `o.Customer == null` is an `IS NULL` check (`AnEmptyReferenceIsAnIsNullCheck`). The key is always a parameter (`AHostileStringKeyStaysAParameterInEachForm`).
- `OrderBy`, `GroupBy` and `Select` take the key forms (`o.Customer.Id`, `o.CustomerId`) and read the column without a join and without loading the target (`OrderingUsesTheReferenceColumnInEachForm`, `GroupingUsesTheReferenceColumn`, `SelectingTheKeyReadsTheColumnWithoutAJoinAndWithoutLoading`).
- Any other field of the target (`o.Customer.Name`) is a [reference path](#reference-paths): one `LEFT JOIN` in the same statement (`AFieldOfTheTargetIsReadThroughAJoinInOneStatement`). Selecting the reference itself is `SPO1013` (`SelectingTheReferenceItselfIsNotSupported`); use `Include` to load the target.
- `FindObject` takes the same comparisons (`FindObjectTakesAReferenceComparisonAndItsCachedPlanTakesTheNextEntity`).

## Comparing the element with an entity

A query can compare the element itself with an entity. It is the key column compared with the
entity's key — the same statement as `Id == key` — so nothing is joined and nothing is loaded:

```csharp
var unit = product.UnitOfMeasure;
space.Query<UnitOfMeasure>().Where(u => u == unit);     // u.Id == unit.Id
space.Query<UnitOfMeasure>().Where(u => u != unit);
```

- `==` and `!=` only, on either side (`unit == u`). The element is a row and never null, so `u == null` matches nothing and `u != null` every row; a captured `null` entity is the same.
- Only an entity of the element's class, or of a class in its hierarchy, compares by key; another class is `SPO1013`. A new, unsaved entity compares by its `Id`, which is assigned at creation.
- The key is always a parameter (`AHostileStringKeyStaysAParameter`), and the forms work in `Where`, `Any`, `Count` and `First`.

Source: `ElementEntityQueryTests` (SQLite, PostgreSQL, SQL Server, remote); golden file `element-entity-comparison.sql`.

## Reference paths

A field of a referenced object, through up to three references, filters, sorts and projects a query in SQL:

```csharp
space.Query<Order>()
    .Where(o => o.Customer.Country.Region.Name == "north")
    .OrderBy(o => o.Customer.Name)
    .Select(o => new { o.Id, Customer = (string?)o.Customer.Name, Rank = (int?)o.Customer.Rank });
space.Query<Order>().Where(SpoFilter.Parse<Order>("Customer.Country.Name eq ?", ["fr"])).OrderBy("Customer.Rank desc");
```

Source: `ReferencePathTests` (SQLite, PostgreSQL, SQL Server), golden files `reference-paths.sql`.

- Each distinct path is one `LEFT JOIN` on the reference column, reused by every use of the path in the query (`APathUsedTwiceIsJoinedOnce`). The query still returns one row per object, so paging and counts are those of the objects (`PagingAndCountsKeepOneRowPerObject`).
- A path field is always nullable: without a target (a null reference) it is null, and the [null rule](#c-null-semantics) applies, so `o.Customer.Name != "ann"` keeps an order without a customer (`AMissingReferenceReadsItsFieldsAsNullAndNotEqualKeepsTheRow`). In `Select`, read a value type as nullable (`(int?)o.Customer.Rank`); a non-nullable type is `SPO1013`.
- A soft-deleted target still joins: a reference loads a soft-deleted target too (`ASoftDeletedTargetStillFiltersAndSorts`). A target of another tenant or of companies the context does not see never joins: the join carries the target's row scope.
- Field access applies to the target's fields under the target's own grants.
- `SpoFilter` takes the same paths in every form (lambda, text, JSON), and the text sort `OrderBy("Customer.Name")` too (`AFilterOrATextSortWithAPathReadsWhatTheLambdaReads`). Evaluated in memory (a write gate), a path follows loaded references only; an unloaded reference, a read-only snapshot, or a target from another ObjectSpace is refused with `SPO1013` (`InMemoryAPathFollowsLoadedReferencesAndRefusesAnUnloadedOne`).
- `FindObject` takes a path in a lambda and in a `SpoFilter`, joined as `Where` joins it, with its values as parameters; it still reads the database and returns the first match by key (`FindObjectThroughAPathReadsWhatWhereReads`, `FindObjectThroughAPathKeepsAHostileValueAsAParameter`).
- Not yet: a fourth reference, a non-unique collection in a path, aggregates over a path (a path as a `GroupBy` key works, read as nullable: `GroupByAPathGroupsTheJoinedRowsAndAMissingReferenceIsTheNullGroup`), bulk statements with a path, and an explicit `Join` beside a path: all `SPO1013` (`ACollectionInAPathIsRefused`, `AFourthLevelAndABulkStatementThroughAPathAreRefused`).
- A local text filter or sort can follow the collection side of a one-to-one. For example, `SpoFilter.Parse<Customer>("Profile.Name eq ?", ["Ada"])` and `OrderBy("Profile.Name")` use the collection named `Profile` when its dependent reference declares `Unique = true`. The path yields null for missing or soft-deleted dependents. Collections remain collections in C#.
- In a local ObjectSpace, a path can reach the root or a derived class of an inheritance hierarchy. Own-table fields are joined as part of the target, and field grants and read filters apply to that class and its hierarchy.
- **Read filters apply inside the join:** the joined class's tenant, active companies, global filters and query filters of the data layer constrain the joined side, as the keyed load applies them. A row the context may not read does not match: the path reads as a null reference, the base row stays in the list, and no count, total, page, cursor or error changes or names it (`AHiddenTargetOfAPathActsAsANullReferenceInEveryForm`, `ATargetHiddenByAFilterActsAsANullReferenceThroughAPathInEveryListAndLeaksNothing`). A hidden target also hides the references behind it (`Customer.Country.Name` is null when the customer is hidden). A soft-deleted target stays readable through a path, as through every reference, and a query's `IgnoreFilter` or `IncludeDeleted` never widens a join. The reference itself is data of the base row: `Customer ne null` and `Customer.Id` say a reference is set and give its key, not whether the target is visible; `Customer.Name ne null` is false for a hidden target. Unsupported read-filter expressions still throw `SPO1013` and name the path.

## Conditions over children: Any, All and Count

`Where` takes a condition over a collection of the row, for a one-to-many and a many-to-many collection:

```csharp
orders.Where(o => o.Lines.Any());                       // at least one line
orders.Where(o => o.Lines.Any(l => l.Amount > 100));    // a line over 100
orders.Where(o => !o.Lines.Any(l => l.Amount > 100));   // no such line
orders.Where(o => o.Lines.All(l => l.Amount > 100));    // no line is 100 or less (true without lines)
orders.Where(o => o.Lines.Count() > 3);                 // Count() or Count(condition), compared with a constant
orders.Where(o => o.Tags.Any(t => t.Label == "late"));  // many-to-many, through the link table
```

Each one is a correlated `EXISTS`, `NOT EXISTS` or count in the `WHERE` of the query, never a join, so an owner appears once and paging and totals (`ToPage`, `ToPageAfter`, `Count`) stay right. The inner condition is the normal `Where` subset over the child's own columns. One nesting level is allowed (`Any` inside `Any`); a third is `SPO1013`.

**A child the context may not see is no child.** The whole filter pipeline runs inside the subquery: the child's soft delete (a soft-deleted child is never counted, whatever `IncludeDeleted` does on the owner), the tenant and the companies (a many-to-many link row too), the global filters and the query filters of the child's class, and field access. So a hidden child never makes an owner match for `Any`, never changes a `Count`, and never makes `All` false: an owner whose children are all hidden looks exactly like an owner without children (`Any` false, `All` true, `Count` 0). A condition on a child field the context may not read is refused (`SPO1169`) before anything runs. The same conditions exist for `SpoFilter` (lambda, JSON and text, see [Filters](filters.md)), and a query filter or a global filter may use them.

Refused with `SPO1013`: a child class in a class hierarchy, a reference path inside the inner condition, a collection condition beside an explicit `Join`, in a `FindObject`, a bulk statement or the filter of a keyed write, and `LongCount`. The in-memory evaluator of a filter follows a **loaded** collection only and fails with a typed error on an unloaded one: it never loads.

### Child totals in filters

Experimental. A filter can compare `Sum`, `Min` or `Max` over one stored child field with a constant. `Sum` accepts numeric fields supported by the provider. `Min` and `Max` also accept supported date and time fields. These totals use the same child scopes and field grants as `Any` and `Count`.

```csharp
var ordersWithLargeTotal = orders.Where(o => o.Lines.Sum(line => line.Amount) > 100);
var ordersWithoutLines = orders.Where(o => o.Lines.Max(line => (int?)line.Amount) == null);
```

`Sum` returns zero for an empty visible collection. `Min` and `Max` return NULL when no visible child has a value. Use a nullable selector to compare an empty result with null. These forms work in LINQ `Where` and in a [saved filter](filters.md#conditions-over-children) locally or through the middle tier.

### Child totals in projections and sorts

Experimental. Project a collection's `Sum`, `Min`, `Max` or `Count()`. Order by its `Sum`, `Min` or `Max`. The database computes these values under the same child scopes and field grants as the filter form. A projected `Min` or `Max` of an empty visible collection requires a nullable result.

```csharp
var largestOrders = orders.OrderByDescending(o => o.Lines.Sum(line => line.Amount))
    .Select(o => new { o.Id, Total = o.Lines.Sum(line => line.Amount), LineCount = o.Lines.Count() });
```

These forms work locally and through the middle tier. Offset paging uses the requested child total and the key tiebreaker. A child total is refused as a keyset sort.

## Subtype conditions in a filter

A `SpoFilter` for a class of a hierarchy may hold a subtype condition: `is(CreditNote, Reason eq 'damaged')` in text, `{ "is": "CreditNote", "filter": { … } }` in JSON, `x is CreditNote && ((CreditNote)x).Reason == "damaged"` in a filter lambda. `documents.Where(filter)` then returns the documents that are credit notes with that reason. With `not`, it returns every other document, also a credit note whose reason is null.

The condition is a lookup of the row's key among the subtype's rows. That lookup applies the subtype's tenant and company, its query filters, its global filters and its field grants, as a query of the subtype would. The text and JSON readers accept only the classes listed in `SpoFilterOptions.Subtypes`. A LINQ `Where` keeps its own rule: a field read through a cast needs `OfType<T>()` first. See [Subtype conditions](filters.md#subtype-conditions) for the grammar and the refusals.

## Distinct

`Select(...).Distinct()` renders `SELECT DISTINCT` over the projected columns; `Count()` after it counts the distinct rows. Order the query **before** `Select`, and with `Skip`, `Take` or `ToPage` every order key must be one of the selected columns (otherwise `SPO1013`). A column that does not compare exactly in SQL (see [Not supported yet](#not-supported-yet)) is `SPO1013`, as in `GroupBy`. On an entity query `Distinct()` changes nothing, because keys are unique. `Distinct` after `Skip` or `Take`, and with a comparer, is `SPO1013`.

## Join on keys

```csharp
var lines = space.Query<Order>().Where(o => o.Total > 100)
    .Join(space.Query<Customer>().Where(c => c.Region == "north"),
        o => o.CustomerId, c => c.Id, (o, c) => new OrderLine(o.Number, c.Name))
    .ToList();
```

Source: `JoinTests.JoinMatchesLinqToObjects`, `BothSidesKeepTheirSoftDeleteFilterUnlessIncluded`, `ANullKeyNeverMatchesAndANullableKeyJoinsToALiteEntity`, `ASelfJoinWorksOnTwoAliases` and `HostileValuesInBothFiltersStayData`.

- For code that has ids and wants a read-only shape, with or without a declared association. It runs as one `INNER JOIN` in SQL, never in memory. Only `Where` (and `IncludeDeleted()`) shapes a side before the `Join`; an `Include` or a `Distinct()` on a whole entity changes no row and is accepted; the second side must be a query of the same ObjectSpace.
- Each key is one column read as it is, and both columns are stored the same way (a `Guid?` foreign key joins a `Guid` key with `(Guid?)s.Code`). A row whose key is NULL matches nothing, as in LINQ.
- The result selector follows the `Select` rules above: columns of either side, used as they are, into an anonymous type, a record or a class. Results are never tracked.
- Both sides keep their soft-delete filter; use `IncludeDeleted()` on a side to see its deleted rows. The result is ordered by the primary keys of the two sides.
- The result is a list: `OrderBy`, `Take`, `Where`, `Count`, `First` and every other operator after the `Join`, `OrderBy`, `Skip`, `Take` or `Select` before it, a key that is not a plain column, the overload with a comparer, and a second side that is a list in memory all fail with `SPO1013` (`JoinTests.EveryOtherShapeIsNotSupported`, `ASecondSideThatIsNotAQueryOfThisObjectSpaceIsNeverJoinedInMemory`). `OrderBy` on a joined result is later work.

### Left join and a second join

```csharp
// Queryable.LeftJoin (.NET 10): every order, with a null customer name where there is no visible customer.
var lines = space.Query<Order>()
    .LeftJoin(space.Query<Customer>(), o => o.CustomerId, c => c.Id, (o, c) => new OrderLine(o.Number, c!.Name))
    .ToList();

// The query syntax writes the same left join as GroupJoin + SelectMany(DefaultIfEmpty); a second join follows on a pair of sides.
var rows = (from o in space.Query<Order>()
            join c in space.Query<Customer>() on o.CustomerId equals c.Id into cs
            from c in cs.DefaultIfEmpty()
            join s in space.Query<Shipper>() on c!.PreferredShipper equals (Guid?)s.Id
            select new { o.Number, c!.Name, s.Carrier }).ToList();
```

Source: `LeftJoinTests.ALeftJoinKeepsEveryLeftRowAndReadsAHiddenOrMissingRightSideAsNull`, `TheQuerySyntaxGroupJoinWithDefaultIfEmptyIsTheSameLeftJoin`, `TwoJoinsWorkInOneQueryInEveryCombination` and `AnotherTenantsRowsNeverMatchOnEitherSide`.

- Supported shapes: `Queryable.LeftJoin`, `GroupJoin` followed directly by `SelectMany(x => x.group.DefaultIfEmpty(), …)` (what the query syntax `join … into g from x in g.DefaultIfEmpty()` writes), and `Join`, chained one after another. Between joins the element is a pair of sides (`new { o, c }`, also nested as the query syntax nests it); a later key may read any side, and the chain ends in a result selector or a `Select` of columns. Each join is one `LEFT JOIN` or `INNER JOIN` in the same statement.
- Every joined side is read as a query of its class: tenant, active companies, soft delete (unless `IncludeDeleted()` on that side), named global filters, query filters, field access and the read grant of the class. For a left join these conditions and the side's own `Where` are part of the join's `ON`, so a row they hide reads as null and never removes or reveals a left row; an inner join drops the row, as before. In the read-only system ObjectSpace across tenants, a join matches rows of the same tenant only.
- A side a left join may leave empty reads null: read its values into a type that takes null, such as `(int?)c.Quantity` or `(Guid?)c.Id`; a plain value type, or a whole complex value of that side, is `SPO1013` (`AValueOfTheRightSideIsReadAsNullableOrRefused`). Write `c!.Name`; nothing is evaluated in memory, so there is no null reference.
- A join key or a filter on a field the context may not read is `SPO1169`, and a class it may not read is refused before any statement (`FieldAccessAndTheReadGrantOfTheRightClassApply`).
- `SPO1013`: a pair of sides or a group as the result, `GroupJoin` without that `SelectMany`, `SelectMany` without `DefaultIfEmpty`, `RightJoin`, a comparer, a key that reads two sides, and `Where`, `OrderBy`, paging or a terminal between or after the joins (`EveryOtherShapeIsNotSupportedAndNeverRunsInMemory`). A remote ObjectSpace refuses every join with `SPO1216`.

## GroupBy

```csharp
var report = space.Query<Order>().Where(o => o.Total > 0)
    .GroupBy(o => new { o.Region, o.Tier })
    .Where(g => g.Count() > 1 && g.Sum(o => o.Total) >= 100)
    .OrderByDescending(g => g.Sum(o => o.Total)).Skip(0).Take(10)
    .Select(g => new RegionTotals(g.Key.Region, g.Key.Tier, g.Count(), g.Sum(o => o.Total), g.Max(o => o.Placed)))
    .ToList();
```

Source: `GroupByTests` (run on SQLite, PostgreSQL and SQL Server against LINQ to Objects over the same rows) and `SqlRendererTests.AGroupedQueryIsOneStatementWithGroupByHavingAndAggregateOrdering`.

- **One statement.** The whole query is one `SELECT … GROUP BY … HAVING … ORDER BY …` with parameters; nothing is grouped in memory. `Where` before `GroupBy` is the `WHERE`; `Where` on the group (`g.Key`, `g.Count()`, `g.Sum(x => x.Col)` …) is the `HAVING`.
- **Keys.** One column (`GroupBy(x => x.Region)`) or several (`GroupBy(x => new { x.A, x.B })`, also a record or object initializer), each comparable in SQL (`decimal` on SQLite only with `SpoDecimalFormat.ScaledInteger`). Local queries also group by [supported scalar expressions](#arithmetic-projections-and-group-keys) over entity fields. A NULL key is a group of its own, as in LINQ (`GroupByTests.NullKeysFormOneGroupAsInLinq`).
- **Result.** `Select` can return a key or aggregate on its own, or combine keys and aggregates in an anonymous type, record or object initializer. If the source has no rows, there are no groups. Within a group, `Count()` and `LongCount()` count all rows. `Sum`, `Min`, `Max` and `Average` each read one input column and skip NULL values. When every value in the input column is NULL, `Sum` returns `0` and `Min`, `Max` and `Average` return `null`. An `int` sum that overflows throws `OverflowException` (`GroupByTests.AnAllNullGroupSumsToZeroAndHasNoMinOrAverage`, `AnIntegerSumThatOverflowsAnInt32ThrowsOverflowExceptionAsLinqDoes`). Results are never tracked (`GroupedResultsAreNeverTrackedAndSavingWritesNothing`).
- **Decimal.** `Average` of a decimal is the exact `SUM` divided by the `COUNT` as `decimal`, as in [Aggregates](#aggregates); because SQL cannot do that division exactly, `Where` or `OrderBy` on such a mean fails with `SPO1013` (`GroupByTests.TheMeanOfADecimalCannotBeFilteredOrOrderedInSql`, `ScaledDecimalGroupsAreExactAndMatchLinq`).
- **Order and paging.** `OrderBy`, `ThenBy`, `Where` and `Skip`/`Take` work on the group before the `Select`, or on the members of its result after it (`FiltersAndOrderAfterTheSelectUseTheResultMembers`, `OrderByKeysAndAggregatesWithSkipAndTakeMatchLinq`). Without an explicit order, unpaged groups have unspecified order. Paging without an explicit order uses the group keys, with NULL first. Ordering by a nullable aggregate puts NULL first in ascending order and last in descending order (`OrderingByANullableAggregateMatchesLinqToObjects`). `Where` and `OrderBy` after `Skip` or `Take` fail with `SPO1013` (SQL would filter before paging, LINQ after).
- **Terminals.** `ToList`, `First`, `FirstOrDefault`, `Single`, `SingleOrDefault`, `Any`, `Count` and `LongCount` (the number of groups), and their async forms (`FirstSingleAnyAndCountOverGroups`, `AsyncTerminalsAgreeWithSync`). Soft-deleted rows are not grouped unless `IncludeDeleted()` comes before `GroupBy` (`SoftDeletedRowsAreNotGroupedUnlessIncluded`).
- **Values are parameters.** Hostile text in keys, filters and orders stays data (`GroupByTests.HostileKeyValuesStayDataInKeysFiltersAndOrders`).
- **Refused with `SPO1013`:** enumerating the group (`ToList()`, `First()`, `Select(…)` or `GroupBy(…)` inside a `Select`), `Count` with a predicate, arithmetic on aggregates, the `GroupBy` overloads with an element or result selector, `GroupBy` after `Select`, `OrderBy`, `Skip`, `Take`, `Join` or `Include`, `Min`/`Max` of a string, `Sum` of a string, and keys or `Min`/`Max` on columns SQL cannot compare (`GroupByTests.EveryOtherShapeIsRefusedWithSpo1013`, `AKeyThatSqlCannotCompareExactlyIsRefused`).

## Showing the SQL

`query.ToSqlString()` returns the statement a query would run, without opening a connection or running anything:

```csharp
var shown = space.Query<Invoice>().Where(i => i.Total > 100).OrderBy(i => i.Number).ToSqlString();
Console.WriteLine(shown.Text);                 // SELECT ... WHERE ... "Total" > $p0 ... ORDER BY ...
foreach (var p in shown.Parameters)
    Console.WriteLine($"{p.Name}: {p.Type}");  // $p0: System.Decimal, and so on
```

- **Same pipeline as execution.** The text comes from the same translation, row scope and renderer as the run: the tenant and company conditions, soft delete, global filters and the query filters of the context are in it. The tests compare it with the statement that the provider sends.
- **No values by default.** `Parameters` holds the name and the .NET type of each parameter, so a filter value from a user, a tenant id or a user id cannot show up in the result. For finding a fault you can ask for the values, see [Parameter values](#parameter-values).
- **For diagnostics only.** The text names the tables and columns of the model, so do not show it to callers who must not learn the model, and do not use it as raw SQL: it is not an input for `SqlQuery` or `ExecuteSql` (see [raw SQL](raw-sql.md)). Includes and other statements that follow the main read are not shown.
- **With `UseSecurity`** the rights are loaded with the first read of an ObjectSpace. Before that read, `ToSqlString` answers as if the user had no rights (`SPO1168`), so ask after it.

### Parameter values

> Since `0.1.0-alpha.5`. Experimental.

A data layer that switches on `LogParameterValues()` (off by default; it logs one warning at startup) shows parameter values in command events and logger lines (`SpoTraceParameter.Value`), on statement spans (`db.query.parameter.<name>`) and from `ToSqlString(includeValues: true)`. Without the switch that call is the error `SPO1494`.

```csharp
d.Default(definition, provider, connectionString, o => o.LogParameterValues());
```

The log redacts each parameter using the field it belongs to. Protected, audit-excluded, audit-masked and security-relevant
fields stay redacted, including on joined tables. An ordinary field in the same statement can still show its value.
Binary values and parameters with no field link, such as paging counts, show as `<redacted>`. Displayed strings longer
than 256 characters are cut. For [raw SQL](raw-sql.md), authorize each argument you want to show with
`SpoSql.Loggable(value)`. Treat the logs of a layer that shows values as holding data. Exceptions never carry values.

Two analyzer warnings help find slow patterns at build time (both are normal warnings, suppress them where they are on purpose):

- `SPO0090`: `CommitChanges` or `CommitChangesAsync` in the body of a `for`, `foreach`, `await foreach`, `while` or `do` loop. One commit per object is one transaction per object; change the objects in the loop and commit once after it, or run the loop in a block of `ExecuteInTransaction`. Not reported: a commit after the loop, a commit on an ObjectSpace made inside the loop, a commit followed by `break`, `return` or `throw` (a retry loop), a commit under an `if` or `switch` (batching, every N objects), and a commit inside a local function or lambda (the analyzer does not follow calls).
- `SPO0091`: the lambda passed to `CreateServerCollection` calls `Skip`, `Take`, `ToPage`, `ToList` or another paging or materializing method on its query. The collection pages by itself, so the definition may only filter, sort and include.

## Not supported yet

Each of these fails with `SpoQueryNotSupportedException`, code `SPO1013` (see [error codes](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/error-codes.md)):

- Ordering `byte[]` columns, ranges and `Contains` over them (equality with `==` and `!=` is supported), and `decimal` columns on SQLite unless stored as `ScaledInteger`, and `DateTimeOffset` columns on SQLite unless stored as `TextUtc`. Equality on the `decimal` and `DateTimeOffset` columns is rejected too.
- `Last`, `LastOrDefault`, `ElementAt` and `ElementAtOrDefault` without an explicit order. `Min` and `Max` require supported column types. See [Additional terminals](#additional-terminals) and [Aggregates](#aggregates).
- `Select` with unsupported value expressions, and operators after `Select` outside the supported result and distinct forms (`ProjectionTests.RejectedShapesFailWithSpo1013`).
- `Distinct` after `Skip` or `Take`, and every `GroupBy` shape not listed under [GroupBy](#groupby). Source: `ProjectionTests.RejectedShapesFailWithSpo1013`, `GroupByTests.EveryOtherShapeIsRefusedWithSpo1013`.
- Collection predicates outside the [supported child conditions and totals](#conditions-over-children-any-all-and-count), and the reference paths listed under [Reference paths](#reference-paths); comparing the reference itself works, see [Comparing a reference](#comparing-a-reference). Join shapes outside the supported inner and left joins and their chains (notably a `RightJoin` or a terminal operator between joins). See [Join on keys](#join-on-keys).
- Column-to-column comparisons of different types or stored forms (`x.Qty == x.Rating` with `int` and `long`), and arithmetic and method calls outside the [supported scalar expressions](#arithmetic-projections-and-group-keys).

## Choosing LINQ, a view or raw SQL

- Start with **LINQ** (`space.Query<T>()`): it is type-safe, portable across SQLite, PostgreSQL and SQL Server, and automatically applies tenant mode, company mode, soft delete, global filters, query filters and field access.
- Use a **[mapped view](views.md)** (available since `0.1.0-alpha.5`) for reusable read-only reporting shapes.
- Use **[raw SQL](raw-sql.md)** (`space.SqlQuery<T>`) when you need window functions, CTEs or database-specific SQL outside the LINQ subset. Raw SQL is an explicit trust boundary with its own rules and refusals.

