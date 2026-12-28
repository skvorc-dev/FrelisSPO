# Text comparison and collations

<!-- spo-feature: text_collations -->
Available since `0.1.0-alpha.4.1`. Current pre-release: `0.1.0-alpha.10`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)). Collations work on SQLite, PostgreSQL and SQL Server.

By default Frelis SPO compares text using the provider's case-sensitive binary order. For ordinary BMP characters this agrees with .NET ordinal ordering, but a UTF-8 database can order supplementary characters differently from .NET's UTF-16 ordinal comparer. See the [PostgreSQL example](postgresql.md#1-ordinal-text-collation-via-collate-c). On SQL Server, values that differ only in trailing spaces [sort as equal](sql-server.md). That is right for
codes and keys, and wrong for names a person reads in a list: SQLite would sort "Čarobnjak" after "Zorro", and "ČOKOLADA" would not equal
"čokolada". `[SpoCollation]` on a `string` property gives its column a language's order and, if wanted, a case rule.

## Declare a collation

```csharp
[SpoEntity("5b0c7e2d-91a4-4f3e-8c6d-2e7f1a9b4c31")]
[SpoIndex(nameof(Code), Unique = true)]
public partial class Word : SPOBaseObject
{
    [SpoField(1)][SpoCollation("hr-HR")] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(2)][SpoCollation(SpoCollationAttribute.Unicode)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(3)][SpoCollation("hr-HR", IgnoreCase = true)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
}
```

- `SpoCollationAttribute.Unicode` (`"unicode"`) is the general Unicode order: č, ć, đ, š, ž sort as variants of c, d, s, z. It belongs to no
  one language.
- A culture name such as `hr-HR` is that language's alphabet: in Croatian `c < č < ć`, `d < dž < đ`, `s < š`, `z < ž`.
- `IgnoreCase = true` makes two texts that differ only in case equal: a unique index on `Code` refuses "čokolada" after "ČOKOLADA", and
  `Where(x => x.Code == "čokolada")` finds "ČOKOLADA". Accents still count: "cokolada" is another word.

Equality, `IN`, `OrderBy` and the column's indexes follow the collation. Texts the order cannot tell apart are ordered by code point
(case-sensitive) or by their lower case (ignoring case), so the order is total and the same on every run and machine with the same ICU
version. The write gates' in-memory check uses the same comparison, so a gate and a query agree. String matches (`StartsWith`, `EndsWith`,
`Contains`) do not follow the collation.

Tested in `CollationTests` (SQLite), `CollationConformanceTests` (SQLite, PostgreSQL, SQL Server), `TextCollationTests` (unit), and `PostgreSqlCollationsTests` and `SqlServerCollationsTests`.

## On SQLite

SQLite itself compares text byte by byte and folds the case of ASCII letters only. Frelis SPO registers its collations on every connection it
opens, and on an application's own connection before its first use: `spo_unicode` and `spo_unicode_ci` always, and `spo_<culture>` or
`spo_<culture>_ci` (for example `spo_hr_hr_ci`) for each one a model declares. The table declares them on its columns
(`"Code" TEXT NOT NULL COLLATE "spo_hr_hr_ci"`). A tool that opens the file without them can read the tables but cannot write to an index
that uses one.

Every connection also gets the function `spo_lower(text)`, which lower-cases any letter the same way on every machine (SQLite's own `lower()`
folds ASCII letters only). Use it in raw SQL or in an index of the application's own schema.

`CheckOnly` and `CreateOrCheck` compare each text column's collation with the model: a missing or different Frelis SPO collation is a
`ColumnDiffers` difference. Another collation the application gave a column of its own (for example `NOCASE`) is left as it was.

## On PostgreSQL

Each declared collation becomes an ICU collation of the current schema with the same name, created before the tables that use it, when the
schema is created and by a migration that creates a table or adds a column with it:

```sql
CREATE COLLATION IF NOT EXISTS "spo_hr_hr" (provider = icu, locale = 'hr-HR', deterministic = true)
CREATE COLLATION IF NOT EXISTS "spo_hr_hr_ci" (provider = icu, locale = 'hr-HR-u-ks-level2', deterministic = false)
CREATE TABLE "Word" (..., "Code" character varying(100) COLLATE "spo_hr_hr_ci" NOT NULL, "Plain" text COLLATE "C", ...)
```

- The locale is the culture name (`und` for `unicode`). Ignoring case is the ICU strength `level2` in a nondeterministic collation, so
  "ČOKOLADA" equals "čokolada" in comparisons, grouping and unique indexes, while accents still count.
- A text column without a collation keeps `COLLATE "C"` (ordinal), as before. String matches always compare with `COLLATE "C"`, so they stay
  ordinal on a collated column too.
- When an empty schema is created, its collations are committed first, in a short transaction of their own: PostgreSQL's
  `CREATE COLLATION` locks one catalog for the whole database until its transaction ends, so two schemas created at once in one database
  would otherwise wait for each other's tables and could run into `lock_timeout`. A creation that fails afterwards leaves the collations
  behind, and the next one accepts them. Not covered: on the application's own transaction there is no second one, and a collation that a
  later migration adds is created in the migration's transaction.
- `CheckOnly` and `CreateOrCheck` compare each column's Frelis SPO collation with the model: a missing, different or undeclared `spo_`
  collation is a `ColumnDiffers` difference.
- Limits: the server needs ICU support (the usual builds have it; otherwise `CREATE COLLATION` fails). The order comes from the server's
  ICU library, not the application's; Frelis SPO does not record its version or rebuild indexes on PostgreSQL (PostgreSQL itself warns about
  a changed collation version). The login needs the right to create objects in the schema, as for tables.

## On SQL Server

SQL Server cannot create collations, so a culture maps to one of its version-100 Windows collations, `_CS_AS_SC` or, ignoring case,
`_CI_AS_SC` (accents always count, supplementary characters are one character). Every other text column keeps the database's
`Latin1_General_100_BIN2`.

| Culture (by full name, then language and script, then language) | Collation |
|------|------|
| `unicode`, `en`, `de`, `it`, `nl`, `pt` | `Latin1_General_100` |
| `hr` | `Croatian_100` |
| `bs`, `bs-Latn` | `Bosnian_Latin_100` |
| `sr-Latn`, `sr-Cyrl` (Serbian always with its script) | `Serbian_Latin_100`, `Serbian_Cyrillic_100` |
| `sl`, `cs`, `sk`, `pl`, `hu`, `ro`, `tr`, `lt`, `lv`, `et` | `Slovenian_100`, `Czech_100`, `Slovak_100`, `Polish_100`, `Hungarian_100`, `Romanian_100`, `Turkish_100`, `Lithuanian_100`, `Latvian_100`, `Estonian_100` |
| `fr`, `es` | `French_100`, `Modern_Spanish_100` |
| `sv`, `fi`, `da`, `nb` | `Finnish_Swedish_100`, `Danish_Greenlandic_100`, `Norwegian_100` |
| `el`, `ru`, `bg`, `uk` | `Greek_100`, `Cyrillic_General_100`, `Ukrainian_100` |

A culture outside the list is refused at activation (`SPO1237`). A string match on a collated column compares with
`COLLATE Latin1_General_100_BIN2`, so it stays ordinal. The schema check compares the column's collation as it compares its type.

Limits, stated honestly: the Windows collation tables are not ICU, so rare characters can sort differently than on SQLite and PostgreSQL
(the Croatian alphabet and the conformance cases agree); texts the collation cannot tell apart are not ordered by code point, so they tie
and the next key (at least the primary key) decides; several languages share one collation; a unique index needs a bounded text
(`[SpoMaxLength]`), as every index on SQL Server.

## When the collation data changes

On SQLite the order comes from the ICU library of the machine. An operating system or runtime upgrade can change it, and an index is only correct for
the order it was built with. Frelis SPO records the version of each collation it uses in the table `spo_collations` (never in
`PRAGMA user_version`, which belongs to the application). When the version differs, or the database has no record of it:

- `CreateOrCheck` and `Migrate` rebuild every index that uses that collation (`REINDEX`) and record the new version, inside the schema
  check's or the upgrade's transaction;
- `CheckOnly` changes nothing and reports each such index as `SpoSchemaMismatchKind.CollationVersionChanged`.

On iOS .NET compares with the functions of the operating system and has no version for them. The recorded version is then that of the
system (`os/27.0`), so the indexes are rebuilt after a system update, and when a file moves between iOS and another platform.

A database created by `Migrate` (or stamped) records the versions when its tables are created. Tested in `CollationTests` and
`CollationMigrationTests`.

## Set a model-wide default

`new SpoModelBuilder().AddModule<AppModule>().UseDefaultCollation("hr-HR", ignoreCase: true)` applies the collation to stored string properties without a `[SpoCollation]` declaration. An explicitly declared collation takes precedence. The effective collation applies to comparisons, ordering, and indexes.

On SQLite, `CheckOnly` reports a changed default as a column difference wherever the effective collation changes. For an existing table, author a migration that creates the replacement table with the new collations, copies its data, and recreates its indexes. A rebuild that drops the original table requires `AllowDataLoss` on the migration. `Migrate` applies that migration. The scaffolder includes the effective collation for new tables and columns.

## With migrations

A migration carries a column's collation in `SpoMigrationColumn.Collation` and `CollationIgnoresCase`:

```csharp
m.AddColumn("Word", new SpoMigrationColumn("Note", SpoStorageType.String, true) { Collation = "hr-HR", CollationIgnoresCase = true });
```

- On SQLite `CreateTable` and `AddColumn` write `COLLATE "spo_…"` on the column; the migration's connection gets every collation the
  migration names before it runs, also one the current model no longer declares. A collation this process cannot provide (an unknown culture,
  invariant globalization) is refused before anything runs (`SpoMigrationOperationException`, `Refused`).
- The tenant and company switches rebuild a table with the Frelis SPO collation of each column and of its indexes; another collation
  (for example `NOCASE`) is still refused (`SPO1152`).
- The scaffolder writes the collation into the C# migration, the script and the snapshot (only when one is declared, so the snapshot and its
  hash of a model without collations do not change). A new table or column may have one; a collation that is added to, removed from or
  changed on an existing property is refused (`SpoScaffoldRefusalKind.CollationChange`), because SQLite keeps it in the table's declaration
  and the table and its indexes would have to be rebuilt.
- On PostgreSQL `CreateTable` and `AddColumn` create the ICU collation first (`IF NOT EXISTS`) and write `COLLATE "spo_…"`; on SQL Server they write the mapped Windows collation, and a culture outside the list is refused before anything runs.
- A script run outside Frelis SPO (for example in the `sqlite3` shell) needs the same collations on its connection, or SQLite refuses the
  `CREATE TABLE`.

Tested in `CollationMigrationTests` (SQLite), `MigrationBuilderTests` and `StreamSnapshotTests` (unit), and the migration renderer tests of
PostgreSQL and SQL Server.

## Order one query by a culture

A query can sort a text column in a culture's order with LINQ's own `OrderBy` and `ThenBy` overloads that take a comparer. Frelis SPO
recognises the culture comparers of .NET and renders the order in SQL; it never sorts on the client.

```csharp
var croatian = CultureInfo.GetCultureInfo("hr-HR");
var words = space.Query<Word>()
    .OrderBy(x => x.Title, StringComparer.Create(croatian, ignoreCase: false))   // c < č < ć, d < dž < đ
    .ThenBy(x => x.Code, StringComparer.Create(croatian, ignoreCase: true))
    .ToList();
// ORDER BY "Title" COLLATE "spo_hr_hr" ASC NULLS FIRST, "Code" COLLATE "spo_hr_hr_ci" ASC NULLS FIRST, "Id" ASC NULLS FIRST
```

- The comparer is `StringComparer.Create(culture, ignoreCase)`, `culture.CompareInfo.GetStringComparer(CompareOptions.None)` or
  `CompareOptions.IgnoreCase`, or `StringComparer.InvariantCulture` / `InvariantCultureIgnoreCase`, which order by `unicode`.
- The column needs no `[SpoCollation]` of its own, and the query's order wins over the one the column declares. Paging (`Skip`, `Take`),
  `First` and a group key (`GroupBy(...).OrderBy(g => g.Key, comparer)`) follow it. With `ignoreCase: true` texts that differ only in case
  are equal for the order, so the next key decides.
- **The model must declare the collation.** Frelis SPO registers (SQLite) or creates (PostgreSQL) only the collations a model declares, so
  the culture and case rule must appear in a `[SpoCollation]` of some property of the model. `unicode`, both case rules, is always there
  on SQLite and SQL Server; on PostgreSQL it must be declared too. Use the same
  culture name: `hr` and `hr-HR` are two collations. Otherwise the query is refused with `SPO1236`, naming the column and the culture.
- Any other comparer (`StringComparer.Ordinal`, `OrdinalIgnoreCase`, one of your own, a culture comparer with other options such as
  `IgnoreNonSpace`) and a comparer on a column that is not text are refused with `SPO1013`: SQL would ignore them. A `null` comparer orders
  as without one.
- On PostgreSQL the key renders `COLLATE "spo_hr_hr"`, the ICU collation of the schema; on SQL Server `COLLATE Croatian_100_CS_AS_SC`,
  the mapped Windows collation. A provider without Frelis SPO collations refuses it with `SPO1235`.
- The text sort `OrderBy(string)` has no culture syntax; use the LINQ form.

Tested in `CollationOrderingTests` and `SqliteCollationGoldenTests` (SQLite), `CollationConformanceTests` (all three providers), and
`PostgreSqlCollationGoldenTests` and `SqlServerCollationGoldenTests`.

## What is refused

Each of these fails when the model is activated, before anything is opened (fail closed):

| Case | Code |
|------|------|
| An unknown culture name, or any collation in a process with invariant globalization (`InvariantGlobalization=true`), where every culture would compare by code point | `SPO1232` |
| A collation on a provider of the application, which has no Frelis SPO collations | `SPO1233` |
| On SQL Server, a culture outside the list of Windows collations | `SPO1237` |
| A collation on a property that is not text, an enum or a reference | `SPO1006` |

These fail when a query is translated, before any SQL runs:

| Case | Code |
|------|------|
| An order by a culture on a provider without Frelis SPO collations | `SPO1235` |
| An order by a culture whose collation (culture and case rule) the model does not declare, or a sort variant such as `de-DE_phoneb` | `SPO1236` |
| An order with another comparer, or with a comparer on a column that is not text | `SPO1013` |

## Not built yet

- A culture in the text sort `OrderBy(string)`, and an order by a culture the model does not declare.
- Changing the collation of an existing column in a migration (a table rebuild).
- Accent-insensitive comparison and sort-key columns (after `10.0.0`).
