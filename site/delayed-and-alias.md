# Delayed and alias properties

<!-- spo-feature: delayed_properties, repeated_statement_warning, alias_properties -->
Planned, not released yet

> **Alpha API.** This page shows `main`. Delayed properties, the repeated-statement warning and boolean alias properties
> are built and tested on SQLite; alias properties that calculate a value (arithmetic) are planned and are not described here until they work.

## Delayed properties

Mark a big column with `[SpoDelayed]` and it is left out of every ordinary read of its entity. It is loaded when the code first reads the property.

```csharp
[SpoEntity("5e1d0a00-1c4b-4f6e-9a01-5e5e5e5e0001")]
public partial class Scan : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2), SpoDelayed] public partial byte[]? Image { get; set; }
}
```

Source: `DelayedPropertyTests` (`DlScan`).

**Where it may stand.** On a generated `partial` `[SpoField]` property of a reference type (`string`, `byte[]`) or of a nullable value type (`int?`). Not on `Id`, a reference, a sequential number, a complex value type or a non-nullable value type, because the default value of a property that was not read could be mistaken for data; each is a build error (`SPO0144` to `SPO0149`). On a property of a `[SpoBaseClass]` class it is error `SPO0181`: a base class has no delayed storage yet, so the attribute is refused rather than stored as an ordinary column. A class of an inheritance hierarchy may have one ([below](#in-an-inheritance-hierarchy)).

**What a read costs.**

- A query, a read by key, a reload and a refresh select `NULL` where the column would be, so the value never leaves the database and a row with a 5 MB value loads without reading it.
- The first read of the property loads the value with one keyed statement for that object and that property, then it is an ordinary property. A second read runs nothing.
- `space.LoadDelayed(scan, x => x.Image)` and `LoadDelayedAsync` load on purpose. Given a list (`space.LoadDelayed(scans, x => x.Image)`) they load one property of all the objects with one statement per batch of keys. They read nothing for an object whose value is loaded or was written by the code.
- `space.IsDelayedLoaded(scan, nameof(Scan.Image))` asks whether the value is in memory, without loading it. It is also the check for "was it written?" on a property that was never read: after a write it is true.

**The load obeys every rule of a read.** It is an ordinary scoped query over the key and the column: the tenant and the active companies, the read filter of the data layer, field access and the opening of protected values apply to it. A property the context may not read stays not granted (`SPO1169`) and is never loaded. A row that the context cannot read any more, or that is gone, is `SPO1021`; the property never reads as an empty value that looks like data. Source: `DelayedPropertyTests` (`ADeniedFieldIsNeverLoadedAndStaysNotGranted`, `TheLoadObeysTheReadFilterAndAHiddenRowLoadsNothing`, `TheLoadIsScopedToTheTenant`, `AProtectedDelayedValueIsOpenedWhenItIsLoaded`), `IsolationMatrixTests`.

**Write without read.** Setting the property stores the new value and loads nothing; the update writes the column. The old value is unknown, so `GetOriginalValue` of the property is the typed error `SPO1450` (it never answers a default), and so is `SpoSavingContext.Original<T>` in a saving hook. `Rollback` returns the slot to not loaded (not to `null`), as do `ReloadObject` and `Refresh`. After a commit the written value is the baseline and nothing is loaded.

**Strict mode.** With `UseExplicitLoading()` reading a delayed property that is not loaded is `SPO1033` (it names `LoadDelayed`); `LoadDelayed` and `LoadDelayedAsync` still work, because the code asks for them by name. In a browser host the lazy read is `SPO1091`, which names `LoadDelayedAsync`. An object that belongs to no ObjectSpace, or was read by a read-only query, cannot load it: also `SPO1033`.

**Queries.** A query may filter and sort on a delayed column (in SQL). A projection that names the column reads it with the row:

```csharp
var names = space.Query<Scan>().Where(s => s.Notes == "x").OrderBy(s => s.Notes).Select(s => s.Id).ToList();
var images = space.Query<Scan>().Select(s => new { s.Title, s.Image }).ToList();
```

**Not built yet.** Several delayed columns of one class loaded together (a group), and delayed values over the [middle tier](middle-tier.md) (`LoadDelayed` is `SPO1216` on a remote client, and the server withholds the value, so it reads as not granted there). File content has its own streaming.

### Groups

Delayed properties of one class that belong together can share a group name:

```csharp
[SpoField(2), SpoDelayed(Group = "media")] public partial byte[]? Scan { get; set; }
[SpoField(3), SpoDelayed(Group = "media")] public partial byte[]? Thumbnail { get; set; }
```

The first read of any member, and `LoadDelayed` on any member, loads every member of the group that is not loaded yet with **one** statement; with the list overload, one statement per batch of keys for all objects. Writing a member loads nothing, and a later load leaves the written value alone. A member the context may not read is left out (and stays `SPO1169`). In strict mode a read still throws; load the group with `LoadDelayed`. A group needs at least two delayed properties (`SPO0190`) and a name (`SPO0191`). Names are compared as written.

Experimental. Source: `DelayedGroupTests`.

## With protected fields

Experimental.

- **A delayed protected field** (`[SpoDelayed, SpoGdpr]` or `[SpoDelayed, SpoPrivacy]`) is left out of the default select like any delayed column. The first read loads it with one keyed statement and opens it with the key of its data subject; the plain value never reaches the trace. If the subject's key was destroyed the property reads as empty and `space.IsErased(obj, nameof(...))` is true, as for any protected field; the stored bytes are never returned.
- **A delayed searchable field** (`Searchable = true`) is found through its hidden hash column without loading the value: `Where(p => p.Email == x)` does not load `Email`. A write without a read changes the ciphertext and the hash together.
- **In a nested ObjectSpace** a not-loaded protected slot is copied as not loaded and the child loads and opens it itself; a slot the parent already loaded is copied loaded. After `Rollback` a written slot is not loaded again, not null.
- **`[SpoDelayed]` on a field of a `[SpoBaseClass]` class is not supported yet**: the field is stored and read like an ordinary column (it is not left out of the select).

Source: `DelayedProtectedTests` (Tests.Conformance, run on SQLite; the PostgreSQL and SQL Server wrappers run in the test gate).

## Alias properties

An alias is a get-only property written in ordinary C# that can also be used in a query. In memory the body runs as written; in a query the generator's copy of the same expression is put in its place, so the database and the code decide the same way.

```csharp
[SpoEntity("5e1d0a00-1c4b-4f6e-9a01-5e5e5e5e0010")]
public partial class Order : SPOLiteObject<int>
{
    [SpoField(1)] public OrderState State { get => field; set => SetPropertyValue(nameof(State), ref field, value); }
    [SpoField(2)] public bool Paid { get => field; set => SetPropertyValue(nameof(Paid), ref field, value); }
    [SpoField(3)] public int Qty { get => field; set => SetPropertyValue(nameof(Qty), ref field, value); }
    [SpoField(4)] public int? Reserved { get => field; set => SetPropertyValue(nameof(Reserved), ref field, value); }

    [SpoAlias] public bool IsOpenUnpaid => State == OrderState.Open && !Paid;
    [SpoAlias] public bool IsShort => Reserved < Qty;
}

var open = space.Query<Order>().Where(o => o.IsOpenUnpaid && o.Qty > 4).ToList();
```

Source: `AliasPropertyTests` (`AlOrder`), `AliasGenerationTests`, `AliasDiagnosticTests`.

**The first subset**. The alias is an expression-bodied, get-only instance property of type `bool` on an entity class, a class of an inheritance hierarchy included. Its body is built only from:

| Allowed | Notes |
|---|---|
| a stored property of the same class or one it inherits | a scalar `[SpoField]`; not protected, not delayed, not a reference, not `Id`, not another alias |
| literals, `null`, `default`, enum members, `const` | |
| `==`, `!=`, `<`, `<=`, `>`, `>=` | one side must be a property; enums and `Guid` only with `==` and `!=` |
| `&&`, `||`, `!` and parentheses | |

Everything else is a build error that names the alias and the construct (`SPO0150` to `SPO0167`): arithmetic, `?:`, `??`, `?.`, method calls, string operations, a member of another class (`Customer.Name`), a block body, `checked(...)` or `unchecked(...)` (the project-wide setting is ignored). Arithmetic and value aliases (`decimal Net => Total - Tax`) come later with a proof about overflow and the stored form of decimals; they are not accepted now rather than calculated differently in SQL.

**In a query.** An alias works where a condition works: `Where`, `Any`, `All`, `Count(predicate)` and a filter built from a lambda, negated and combined with other conditions. It becomes the same SQL as the expression written out, so values are parameters, and the field access, tenant, company and read-filter rules apply to its inputs: an alias over a field the context may not read is `SPO1169`, like the field itself. Sorting, grouping, selecting or comparing an alias with a value (`o.IsShort == true`) is `SPO1456`; write the expression out or use the alias alone. A condition the provider cannot translate (a `decimal` stored as text on SQLite) is `SPO1458`, naming the alias. Nothing is ever calculated on the client.

**Notifications.** A change of an input raises `PropertyChanged` for each alias that reads it, after the input's own event, and not otherwise.

**Activation.** The model is refused for a hand-written alias whose expression does not build or does not return its type (`SPO1454`), that reads something other than a plain stored property (`SPO1455`), or that has the name of a stored property (`SPO1457`).

**In filters of every form.** A boolean alias is a condition by itself in the text grammar (`IsOpenUnpaid`, `not IsShort`, `IsShort and Qty gt 4`), in the JSON form (`{ "alias": "IsShort" }`, which `ToJson` writes back) and in a lambda filter (`SpoFilter.FromLambda<Order>(o => o.IsShort)`). It takes no operator and no value (`IsShort eq true` is a syntax error). The renderer and the in-memory evaluator put the alias's expression in its place, so the SQL is the SQL of the LINQ form (golden `alias-conditions`), and field access, the tenant, the companies and the read filter apply to its inputs: an alias over a field the context may not read is `SPO1169`. `OrderBy("IsShort")` passes the name on and is `SPO1456`, as `OrderBy(o => o.IsShort)` is. Source: `AliasAndDelayedWiringTests`.

**Not built yet.** An alias as a default property of a class (`SPO0046`: a lookup label needs a value alias), aliases over references and over child collections, and in views. `[SpoAlias]` on a class that is no entity class is `SPO0153`.

## In an inheritance hierarchy

Both work on every class of a [hierarchy](inheritance.md). Source: `HierarchyAliasDelayedTests`, `HierarchyAliasDelayedGenerationTests`.

- **Delayed.** A delayed column may be in the root table, a parent-table column or a column of an own table. One statement returns rows of several classes, so a read of whole rows of any class of the hierarchy, by query or by key, selects every delayed column of the hierarchy as `NULL`. The first read loads the value from the table that stores it, joined to the root as the class's read is, under the same tenant, read filter (of the class and the classes above it) and field access; `LoadDelayed` with a list of objects of several classes is one statement. A delayed field of a parent entity is delayed in the classes below it too. Two own tables of sibling classes with a column of the same name, delayed in one and not in the other, are refused (`SPO1452`), because the read leaves columns out by name.
- **Alias.** A class with a persistent parent declares aliases, which may read the stored fields it inherits from its root and its parents. A query over a class sees its own aliases and those of the classes above it, never those of a class below it: in a query over the root, `((Contract)d).IsMulti` is `SPO1013`, like a field of that class; write `OfType<Contract>()` first. A change of an inherited input raises `PropertyChanged` for the aliases of every class of the chain that read it. An alias with the name of one above it is refused (`SPO0013` by the generator, `SPO1457` for metadata written by hand). `[SpoAlias]` on a `[SpoBaseClass]` or `[SpoNonPersistent]` class stays `SPO0153`.

## Alias properties

An alias is a get-only property written in ordinary C# that can also be used in a query. In memory the body runs as written; in a query the generator's copy of the same expression is put in its place, so the database and the code decide the same way.

```csharp
[SpoEntity("5e1d0a00-1c4b-4f6e-9a01-5e5e5e5e0010")]
public partial class Order : SPOLiteObject<int>
{
    [SpoField(1)] public OrderState State { get => field; set => SetPropertyValue(nameof(State), ref field, value); }
    [SpoField(2)] public bool Paid { get => field; set => SetPropertyValue(nameof(Paid), ref field, value); }
    [SpoField(3)] public int Qty { get => field; set => SetPropertyValue(nameof(Qty), ref field, value); }
    [SpoField(4)] public int? Reserved { get => field; set => SetPropertyValue(nameof(Reserved), ref field, value); }

    [SpoAlias] public bool IsOpenUnpaid => State == OrderState.Open && !Paid;
    [SpoAlias] public bool IsShort => Reserved < Qty;
}

var open = space.Query<Order>().Where(o => o.IsOpenUnpaid && o.Qty > 4).ToList();
```

Source: `AliasPropertyTests` (`AlOrder`), `AliasGenerationTests`, `AliasDiagnosticTests`.

**The first subset**. The alias is an expression-bodied, get-only instance property of type `bool` on a root entity class. Its body is built only from:

| Allowed | Notes |
|---|---|
| a stored property of the same class | a scalar `[SpoField]`; not protected, not delayed, not a reference, not `Id`, not another alias |
| literals, `null`, `default`, enum members, `const` | |
| `==`, `!=`, `<`, `<=`, `>`, `>=` | one side must be a property; enums and `Guid` only with `==` and `!=` |
| `&&`, `||`, `!` and parentheses | |

Everything else is a build error that names the alias and the construct (`SPO0150` to `SPO0167`): arithmetic, `?:`, `??`, `?.`, method calls, string operations, a member of another class (`Customer.Name`), a block body, `checked(...)` or `unchecked(...)` (the project-wide setting is ignored). Arithmetic and value aliases (`decimal Net => Total - Tax`) come later with a proof about overflow and the stored form of decimals; they are not accepted now rather than calculated differently in SQL.

**In a query.** An alias works where a condition works: `Where`, `Any`, `All`, `Count(predicate)` and a filter built from a lambda, negated and combined with other conditions. It becomes the same SQL as the expression written out, so values are parameters, and the field access, tenant, company and read-filter rules apply to its inputs: an alias over a field the context may not read is `SPO1169`, like the field itself. Sorting, grouping, selecting or comparing an alias with a value (`o.IsShort == true`) is `SPO1456`; write the expression out or use the alias alone. A condition the provider cannot translate (a `decimal` stored as text on SQLite) is `SPO1458`, naming the alias. Nothing is ever calculated on the client.

**Notifications.** A change of an input raises `PropertyChanged` for each alias that reads it, after the input's own event, and not otherwise.

**Activation.** The model is refused for a hand-written alias whose expression does not build or does not return its type (`SPO1454`), that reads something other than a plain stored property (`SPO1455`), or that has the name of a stored property (`SPO1457`).

**Not built yet.** Aliases in text filters, JSON filters and `OrderBy(string)`, an alias as a default property, aliases in class hierarchies, over references and over child collections, and in views.

## The repeated-statement warning

A loop that loads related objects or delayed values one at a time runs the same statement again and again. When one ObjectSpace runs the same reading statement (a get, a query or a load) more often than the threshold, the trace gets one warning for it, once per statement and ObjectSpace:

```text
The same Load statement on 'LzCustomer' ran 11 times in one ObjectSpace (the limit is 10), loading the association 'LzOrder.Customer' one object at a time. Load it for the whole list with Include or Load, so that one statement serves all objects. Statement: SELECT ...
```

The message names the operation, the entity, the count and the statement text with parameter markers; never a value or a key. When the load knows what it served it names the association (a lazy load that was not batched: objects loaded one by one, then a reference read on each) or the delayed property (use `LoadDelayed` with the list). A batched loop (a query, then the reference of each object) runs one load statement and gives no warning.

The threshold is `SpoDataLayerOptions.RepeatedStatementThreshold` or `SpoModelBuilder.UseRepeatedStatementThreshold(n)`: 10 by default, 0 switches the warning off. It is a warning only: no call fails, waits or changes, and without an active trace (`UseTrace`) nothing is counted. The hosting logger writes it at `Warning` under the event id 2400. Source: `RepeatedStatementWarningTests`, `RepeatedStatementWatchTests`.
