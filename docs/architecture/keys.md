# Keys

**Status: tested** on SQLite and PostgreSQL for single-column keys of type `Guid`, `string`, `int` and `long` that the
application assigns (or Frelis SPO fills, for an empty `Guid`). Database-generated keys are experimental.
Root ObjectSpaces can create and refer to new rows locally and through the middle tier. A nested ObjectSpace refuses creation.
Composite keys are not part of 10.0.

## Target design at a glance

| Part | Status |
|---|---|
| Every object has one key, `Id`, typed by the base class's `TKey` | Available |
| An empty `Guid` key is filled with a UUIDv7 when the object is tracked; every Guid Frelis SPO creates is version 7 | Available |
| `Id` never changes after the first commit; a changed `Id` at commit is a typed error | Available |
| `GetObjectByKey<T>(key)` | Available |
| `Id` without a public setter on `SPOObject<TKey>` and `SPOBaseObject` (a protected one for the entity's own code); a chosen key through `CreateObject<T>(key)`; `SPOLiteObject<TKey>` keeps the public setter | Available |
| Identity map keyed by root type and `Id` across a hierarchy | Available, experimental |
| Keys per tenant and per company: the database key is (`tenant_id`, [`company_id`,] `id`) and two tenants may hold the same `Id`, two companies of one tenant may not | Available, experimental |
| Declaring a database-generated `int` or `long` key with `[SpoDatabaseKey]`, the created column and the schema check of an existing one; rows are read, changed and deleted | Experimental; SQLite (not in tenant mode) and PostgreSQL |
| Inserting with a database-generated key: `Id` is 0 until the insert reads it back (`RETURNING`); a failed commit leaves it 0 again; numbers have gaps | Experimental |
| References to new objects with a generated key (the save order waits for a new parent's key) and saving them in a transaction block | Experimental |
| Get-by-key fast path on the statement cache; `GetObjectsByKey` | Available, experimental |
| Composite keys | Later, and only as a mapping for existing databases |

The rest of this page describes what is built today.

## Purpose

States how assigned and generated row keys travel between the ObjectSpace and a provider. The same contract leaves room
for composite keys in a later version.

## Shape

- `SpoKeyValue` (`Frelis.SPO.Abstractions.Entities`) is the key of one row: one or more values, one per primary-key column,
  in key order. It is sealed and immutable, and two keys are equal when they hold equal values in the same order (the CLR
  type counts: `1` and `1L` differ). Values are never null and never arrays, because an array has no value equality.
- `ISpoConnection.ReadRow`, `Update` and `Delete` take a `SpoKeyValue`. The provider matches it against the table's
  primary-key columns in order; a key with another number of values is an `ArgumentException` before any SQL is built.
  Key values are always parameters; column names come from the schema, never from the key.
- `ISpoConnection.Insert` returns one value per generated column in schema order. The list includes the key of a row
  modeled with `[SpoDatabaseKey]`. An insert whose columns are all supplied returns an empty list.
- The identity map is keyed by entity type and `SpoKeyValue`. `EntityInfo` knows the key columns in key order.
- Every entity has exactly one key, `Id`, field 1000001, which is the table's primary key. Its type is the `TKey` of its base class: a non-nullable `Guid`, `string`, `int` or `long`. The generator checks it (SPO0017).
- The public ObjectSpace API has `GetObjectByKey<T>(SpoKeyValue)` and `GetObjectByKeyAsync<T>(SpoKeyValue, ...)`, which check
  that the key fits the entity's key (count and CLR type per property) and otherwise throw `ArgumentException`. `Guid`
  converts implicitly to a one-value key, so a `Guid` can be passed as it is.
- `SpoConcurrencyException` and `SpoChangeSummary` keep `Id` (a `Guid`) and add `Key`. For a key that is not a single
  `Guid`, `Id` is `Guid.Empty` and `Key` is the full key.

## Why

A provider for PostgreSQL, or an existing schema, may key rows by an integer, a text code or several columns, and may let
the database produce the value. If `Guid` stayed in the provider contract, each of these would change public signatures.
With an ordered key value in the contract, they are additive.

## Generated and planned key forms

- **Composite keys:** the generator would accept several key properties (with an order); nothing in `ISpoConnection`, the
  identity map or `GetObjectByKey<T>(SpoKeyValue)` changes. `CreateObject<T>()` only fills the key when it is a single `Guid`; a composite
  key is always set by the application.
- **Database-generated keys:** a schema column gets a "generated" flag; the provider leaves it out of the `INSERT` and
  returns its value from `Insert` (for example with `RETURNING`). The ObjectSpace writes the returned values into the entity
  before it is tracked under its key; until then an added entity with a generated key is tracked by reference only.
- **Non-`Guid` single keys:** see below. `GetObjectByKey<T>` with a `Guid` on such an entity is an
  `ArgumentException` (the key does not fit), as it is for any key of the wrong type.

## Key types

Existing settings-style tables key rows by a text code or an integer. Every base class takes its key type as `TKey`: `Guid`, `string`, `int` or `long`. Decisions:

- **Application-assigned keys are the default.** `CreateObject<T>()` fills the key only for a `Guid` (UUIDv7); for the other types it never
  invents a value. Database-generated integer keys are opt-in (`[SpoDatabaseKey]`): an identity column changes the insert path (the value comes back from the
  database) and the save order (a referrer needs the target's key before its own insert), so they are a separate option on the "generated" flag described above.
- **`string` rules:** not null and not empty (a null or empty key identifies nothing): `CreateObject<T>(key)` throws `SpoObjectSpaceException` SPO1065 before
  anything is tracked. Keys are compared **ordinally**: `"a"`, `"A"` and `"a "` are three keys; the identity map compares ordinally and both
  providers compare text keys by exact bytes in lookups and in the primary key (SQLite `BINARY`, PostgreSQL's deterministic collations).
  Frelis SPO sets no maximum length: the column is `TEXT` / `text` (`[SpoMaxLength]` applies to a key like to any string). The database may: PostgreSQL takes about 2700 bytes for one btree index entry (after its own compression), and the
  primary key is such an index, so an insert with a longer key fails with `SpoValueException` SPO1084 and writes nothing; SQLite has no such
  limit. The key is trimmed of nothing and normalised in no way.
  A row written outside Frelis SPO may have the empty key `''`: it loads, and its object is tracked, updated and deleted with that key.
  The not-empty rule is for new objects.
- **`int` and `long` rules:** any value, `0` and negative values included (a settings table may use them); two entities with the same key in one
  ObjectSpace are refused as for any key (`ArgumentException`), a duplicate in the database is the usual `SpoUniqueViolationException`.
- **A key another tracked object holds** is refused with one exception type, `ArgumentException`, on every path: `CreateObject(key)`,
  the `Id` setter of a new object (nothing is stored; the parameter is `value`) and the re-keying at the commit.
- **A key a new object left** (its `Id` was set to another value) is "retired" until the commit: a tracked link that still holds it is
  SPO1070. When `CreateObject` or a load starts tracking another object under that key, the key is that object's key again and a
  link to it saves.
- **While a call on the ObjectSpace runs** (a commit, a query), the `Id` setter of a new object is refused with SPO1010 and stores nothing,
  unless it is called from a hook or an event handler of that call; behind those the key rules run again.
- **An object that is not tracked** gets the "not tracked" error of the call (`Delete` SPO1012; `Load` and `Query(parent, collection)`
  SPO1035), also when its text `Id` is null.
- **References** to such an entity: the foreign-key property takes the key's type, or the nullable form of it (`string?`,
  `int?`, `long?`). The generator checks the type against the target's key for a reference and against the owner's key for a collection or
  inverse reference; a mismatch is SPO0028, which now names both types. Includes, `Load`, joins and the save order work on any key type; a
  foreign-key column is a column of the key's storage type.
- **`GetObjectByKey<T>(key)`:** `SpoKeyValue` converts implicitly from `Guid`, `string`, `int` and `long`. The CLR type counts: for a `long` key pass a
  `long` (`5L`); `GetObjectByKey<T>(5)` on a `long` key is an `ArgumentException`, like a `Guid` on a `string` key.
- **Base classes:** every base class (`SPOLiteObject<TKey>`, `SPOObject<TKey>`, `SPOBaseObject`) has `Id` as its key, field 1000001, typed by `TKey`. There is no `[SpoKey]`. SPO1067 and SPO1068 are retired; SPO0018 is retired too.
- **Schema:** the primary-key column has the key's storage type (`TEXT`/`text`, `INTEGER`/`bigint`); `CheckOnly` compares it like any column; the
  migration snapshot records it as the field's storage type, and the primary key by field number, so nothing in the snapshot format changed.

## Lifecycle of a generated key

A new generated-key object is tracked under its own placeholder and exposes `Id == 0`. References keep the
target object until the insert can use its actual key. The commit re-keys the tracked instance from the provider's
result. A readable remote insert matches the returned key with the position of the original change-set entry.

When an insert rolls back, the pending object and its references remain available for retry. A rollback can also
leave a gap in the database's generator. An application that needs an identifier when it constructs the object can
use a key assigned at creation. [Existing-database guide](../../site/existing-databases.md#keys-generated-by-the-database)

## Stable entity and field identifiers

The entity GUID and field numbers identify the model definition. Keep them in `spo-ids.json`
when the solution enables registry checks. The registry continues to reserve retired identifiers
and field numbers across an inheritance root. The [tooling guide](../../site/tooling.md#keep-entity-ids-and-field-numbers)
covers registry modes, merge order and IDE actions.

## Not in scope

- Composite keys as a feature (later; see `features.json`).
- Foreign keys and relations.
- The SQL dialect seam: the SQLite provider still writes its own key conditions.
