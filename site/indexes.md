# Indexes and string lengths

<!-- spo-feature: declared_indexes, max_length -->
Available since `0.1.0-alpha.3`. Current pre-release: `0.1.0-alpha.11`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

A class declares its indexes with `[SpoIndex]` and the length of a text property with `[SpoMaxLength]`. Both become part of the schema: created with it, checked by `CheckOnly`, and changed by migrations. Examples below are taken from the tests named under each one.

## Declare an index

`[SpoIndex]` goes on the entity class and names the properties in column order. A class can have several.

```csharp
[SpoEntity("a89430b9-6c66-5fbe-b676-cb86a1b21316")]
[SpoIndex(nameof(Email), Unique = true, Condition = SpoIndexCondition.NotDeleted)]
[SpoIndex(nameof(LastName), nameof(FirstName))]
[SpoIndex(nameof(ExternalCode), Unique = true, Condition = SpoIndexCondition.NotNull, Name = "ux_customer_code")]
public partial class Customer : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(200)] public string Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); } = "";
    [SpoField(2), SpoMaxLength(100)] public string LastName { get => field; set => SetPropertyValue(nameof(LastName), ref field, value); } = "";
    [SpoField(3), SpoMaxLength(100)] public string FirstName { get => field; set => SetPropertyValue(nameof(FirstName), ref field, value); } = "";
    [SpoField(4), SpoMaxLength(40)] public string? ExternalCode { get => field; set => SetPropertyValue(nameof(ExternalCode), ref field, value); }
}
```

Source: `DeclaredIndexTests`.

- **`Unique`** makes it a unique index.
- **`Condition`** limits the rows the index covers: `NotDeleted` covers the rows that are not soft-deleted (so a soft-deleted row does not hold a unique value), `NotNull` covers the rows in which every indexed column that can be null has a value.
- **`Name`** is used as written, also under an application table prefix, and must be unique in the database. Without it the name follows the convention `ix_<table>_<columns>` or `ux_<table>_<columns>` for a unique index, shortened with a hash at the provider's name limit.

A member can be a reference: a reference is its stored field, so `nameof(Partner)` is the column that holds the partner's key. Its `[SpoKeyOf]` view (`nameof(PartnerId)`) names the same column; listing both is the same column twice (`SPO0056`). A collection has no column (`SPO0093`).

```csharp
// A code that is unique per partner among the contacts that are not deleted.
[SpoIndex(nameof(Partner), nameof(Code), Unique = true, Condition = SpoIndexCondition.NotDeleted)]
public partial class Contact : SPOBaseObject
{
    [SpoField(1), SpoAssociation("Partner-Contacts")] public Partner? Partner { get => field; set => SetPropertyValue(nameof(Partner), ref field, value); }
    [SpoField(2)] public int Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }
}
```

Source: `ReferenceIndexTests`.

## The default index of a reference

Every reference gets a plain index on its key column, so the list of children of a parent and the check before a delete do not scan the table. It is named `ix_<table>_<column>`.

- It is left out when another index of the table, without a condition, starts with exactly the reference's columns: a declared `[SpoIndex(nameof(Partner), nameof(Rank))]` serves the same lookups. An index with a condition (`NotDeleted`, `NotNull`) does not count: it does not hold the rows the condition leaves out, and the check before a delete also reads those.
- `[SpoAssociation("…", Index = false)]` leaves it out. This is for a reference that is never searched by its key, for instance a rarely used link on a large table; every index costs time on every write. It is refused (`SPO0094`) on a collection and on a unique reference, whose index is its constraint.
- A reference in a tenant or company table has its index with the same leading columns as the foreign key.
- For a database that already exists, a migration adds or drops the index like any other index: the diff of the model shows it. `CheckOnly` requires the indexes of the model and accepts more.

The build reports a wrong declaration (`SPO0055` to `SPO0059`, `SPO0093`). The model refuses a property without a column (`SPO1118`), `NotDeleted` on a class without soft delete (`SPO1119`), a name used twice (`SPO1120`) and an index the provider cannot make (`SPO1121`).

Not built: descending columns, expressions, included columns, full-text indexes.

## How the schema check treats indexes

`CreateOrCheck` creates the indexes with the tables. `CheckOnly`, the check after `Migrate` and the replay check require every index of the model by name, with its columns in order, its uniqueness and its condition. A missing index is `MissingIndex`, one with another shape `IndexDiffers`; both name the index. An index the model does not know is no difference: a database may have more indexes than the model.

An index key inherits its column's collation. A comparison or sort with an explicit collation can use the index only
when the database considers the collations compatible. Check the execution plan when the choice affects a frequent query.

SQLite and PostgreSQL compare each model index key with the collation of its existing column. An index that inherits the
column's collation passes, including on an externally managed table. A different key collation is `IndexDiffers`.
The difference identifies the index and key column, reports the column's collation as `ExpectedCollation`, and reports
the index key's collation as `ActualCollation`. `CheckOnly` reports the difference without changing the database.
SQL Server checks the physical column's collation, which also applies to an ordinary index key.

Source: `SchemaIndexTests`, `DeclaredIndexTests`.

## The typed unique violation

A save that breaks a unique index of the model throws `SpoUniqueViolationException`. On every provider `Constraint` is the index name and `Columns` are the index's columns, so an application can map the index to a message of its own (see [Error handling](error-handling.md)). The exception never holds a value.

## Declare the length of a text

```csharp
[SpoField(1), SpoMaxLength(200)]
public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
```

On a class, `[SpoMaxLength(n)]` sets the length of a `string` `Id`.

- **The counting rule.** The length is counted as .NET counts it: `string.Length`, in UTF-16 units. A character outside the Basic Multilingual Plane (many emoji) counts as two.
- **A longer value** fails the commit with `SpoValueException` `SPO1077` before a transaction is opened; nothing is written, and the object keeps its value. The message names the table, the column and the limit, never the value.
- **Columns.** PostgreSQL: `varchar(n)`. SQL Server: `nvarchar(n)` up to 4 000, `nvarchar(max)` above. SQLite: `TEXT`; SQLite stores no length, so there the rule lives only in Frelis SPO's check.
- A reference column and a link table column take the length of the key they hold.

Source: `MaxLengthTests`.

### Provider differences

- **PostgreSQL** counts `varchar(n)` in characters, .NET in UTF-16 units. A text Frelis SPO lets through always fits the column; the column alone would also accept some texts Frelis SPO refuses.
- **SQLite** has no length on the column. A value written past Frelis SPO (raw SQL, another tool) can be longer than the declared length.
- **SQL Server** cannot index `nvarchar(max)`: a text column in a declared index, and a text series field of a sequential number, needs a declared length (`SPO1122`).

### Widening and narrowing

A changed length is a migration: `ChangeMaxLength(table, column, previousMaxLength)`.

- **Widening** (a larger length, or removing the length) changes the column and loses nothing.
- **Narrowing, or giving a length to a column that had none,** can lose data, so the migration needs `AllowDataLoss`. It fails with nothing changed when a stored text is longer than the new length: shorten the data first.
- On SQLite the operation changes no column; narrowing still runs the check for a longer stored text.

Source: `MaxLengthTests`; `docs/architecture/migrations.md` has the statements per provider.
