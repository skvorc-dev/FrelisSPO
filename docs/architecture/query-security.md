# Query and security contract

**Status: tested** on SQLite and PostgreSQL for the rules marked Available (`queries` and
`sql_injection_regressions` in the feature manifest). Rules that belong to planned features say so.

The rules every query form obeys on its way to SQL. What the query forms are is on the [query](query.md) page; who
may see what is on [security and tenancy](security-and-tenancy.md). Sources: D-32, D-33, D-45, D-46, D-61, D-105,
D-127, D-136, `SECURITY.md`, [POC acceptance](../POC_ACCEPTANCE.md).

## Contract

| # | Rule | Status |
|---|---|---|
| 1 | Queries are compiled from a typed query model, never from string concatenation | Available |
| 2 | Every value (filter operand, key, paging value) reaches SQL as a parameter | Available |
| 3 | Identifiers (tables, columns, sort keys) come from validated metadata. A name supplied as input is resolved against metadata first; an unknown name is rejected | Available |
| 4 | `SqlIdentifier` validation (a letter or `_` first, then letters, digits or `_`, within the provider's declared length) is necessary and not sufficient for rule 3: it is a building block, not an allowlist | Available |
| 5 | The supported LINQ subset is explicit. An expression outside it throws `SpoQueryNotSupportedException` (SPO1013), which names the operator and never contains SQL text or values | Available |
| 6 | No silent client-side evaluation: a query that cannot be translated is rejected whole | Available |
| 7 | String matching is literal: `%`, `_` and `\` in user text match themselves (D-45) | Available |
| 8 | A column whose stored form is not comparable in SQL on a provider cannot be filtered or sorted there (D-46) | Available |
| 9 | A declared restriction the provider cannot enforce fails model activation (D-33) | Available |
| 10 | Exceptions and messages never carry SQL text or values (D-32, D-40) | Available |
| 11 | Dynamic sort and filter text accepts only stored, reference-path or alias names; the grammar is closed, with no functions and no raw SQL (D-91) | Planned (step F18) |
| 12 | One filter pipeline applies tenant, company, soft delete, global filters and the query-filter seam to every read and write path; an empty set of allowed values renders `FALSE` | Available (step F10) |
| 13 | `SpoFilter` has one SQL renderer and one in-memory evaluator with the same result (D-127) | Available for the lambda form (step F10, proven equal by `SpoFilterEquivalenceTests`); text and JSON forms in step F18 |
| 14 | Predicates are two-valued with C# null semantics in every query form (D-143) | Planned (step F18) |
| 15 | Cursors are opaque, signed and versioned; a tampered cursor is an error that does not echo the token | Planned (step F18) |
| 16 | A view's literals are rendered by the dialect from typed values of the compiled definition, never from input | Planned (step F19) |
| 17 | Raw SQL is an explicit, separately named trust boundary. Every interpolated hole is a parameter; it is refused where it would bypass tenant, company, registered filters or audit unless explicitly accepted, and an accepted call is recorded (D-136) | Available (steps F21, F22; audit entries in step F15) |
| 18 | A cached statement is keyed by its full shape and compared in full; tenant and company values are parameters, never part of a cached text (D-133) | Planned (steps F6b, F6) |
| 19 | `ToSqlString()` and traces show parameter names and types; values only on an explicit switch and never for protected fields (D-105, D-138) | Planned (steps F18, F23) |
| 20 | A query that would need the plain value of an encrypted field is an error; exact matches go through a keyed-hash column (D-93) | Planned (step F16) |

## Regression cases

Every SQL-producing feature ships injection regression cases against the real databases: quotes, boolean
tautologies, comments, semicolons, malicious sort names, bulk-like payloads and literal wildcard matching — Available
for today's features. From step F2 the expected SQL of each provider is committed as golden files and compared
exactly, so a change to generated SQL shows up as a diff in review (D-105 (4)) — Available. Planned features add
their own cases: every input form of step F18, key lists of step F5c, the warm cache of step F6b.

## Trust boundaries

Application code that FrankenSPO runs or trusts, each documented as such:

| Boundary | Status |
|---|---|
| The connection-opened hook (D-57) | Available |
| Raw SQL and data steps inside a migration (D-68) | Available |
| Raw SQL reads and writes (D-136) | Available (steps F21, F22) |
| The file scan hook and key providers (D-90, D-93) | Planned (steps F5d, F16) |

## Not offered

A general SQL parser; per-class SQL overrides or custom CRUD statements (D-105 (6)); client-side filtering as a
fallback.
