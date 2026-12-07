# Query and security contract

**Status: tested** on SQLite and PostgreSQL for the rules marked Available (`queries` and
`sql_injection_regressions` in the feature manifest). Rules that belong to planned features say so.

The rules every query form obeys on its way to SQL. What the query forms are is on the [query](query.md) page; who
may see what is on [security and tenancy](security-and-tenancy.md). See also: `SECURITY.md`, [POC acceptance](../POC_ACCEPTANCE.md).

## Contract

| # | Rule | Status |
|---|---|---|
| 1 | Queries are compiled from a typed query model, never from string concatenation | Available |
| 2 | Every value (filter operand, key, paging value) reaches SQL as a parameter | Available |
| 3 | Identifiers (tables, columns, sort keys) come from validated metadata. A name supplied as input is resolved against metadata first; an unknown name is rejected | Available |
| 4 | `SqlIdentifier` validation (a letter or `_` first, then letters, digits or `_`, within the provider's declared length) is necessary and not sufficient for rule 3: it is a building block, not an allowlist | Available |
| 5 | The supported LINQ subset is explicit. An expression outside it throws `SpoQueryNotSupportedException` (SPO1013), which names the operator and never contains SQL text or values | Available |
| 6 | No silent client-side evaluation: a query that cannot be translated is rejected whole | Available |
| 7 | String matching is literal: `%`, `_` and `\` in user text match themselves | Available |
| 8 | A column whose stored form is not comparable in SQL on a provider cannot be filtered or sorted there | Available |
| 9 | A declared restriction the provider cannot enforce fails model activation | Available |
| 10 | Exceptions and messages never carry SQL text or values | Available |
| 11 | Dynamic sort and filter text accepts only stored, reference-path or alias names; the grammar is closed, with no functions and no raw SQL | Available, experimental |
| 12 | One filter pipeline applies tenant, company, soft delete, global filters and the query-filter seam to every read and write path; an empty set of allowed values renders `FALSE` | Available |
| 13 | `SpoFilter` has one SQL renderer and one in-memory evaluator with the same result | Available |
| 14 | Predicates are two-valued with C# null semantics in every query form | Available, experimental |
| 15 | Cursors are opaque, signed and versioned; a tampered cursor is an error that does not echo the token | Available, experimental |
| 16 | A view's literals are rendered by the dialect from typed values of the compiled definition, never from input | Available, experimental |
| 17 | Raw SQL is an explicit, separately named trust boundary. Every interpolated hole is a parameter; it is refused where it would bypass tenant, company, registered filters or audit unless explicitly accepted, and an accepted call is recorded | Available, experimental |
| 18 | A cached statement is keyed by its full shape and compared in full; tenant and company values are parameters, never part of a cached text | Available, experimental |
| 19 | `ToSqlString()` and traces show parameter names and types; values only on an explicit switch and never for protected fields | Available, experimental |
| 20 | A query that would need the plain value of an encrypted field is an error; exact matches go through a keyed-hash column | Available, experimental |

## Regression cases

Every SQL-producing feature ships injection regression cases against the real databases: quotes, boolean
tautologies, comments, semicolons, malicious sort names, bulk-like payloads and literal wildcard matching — Available
for today's features. The expected SQL of each provider is committed as golden files and compared
exactly, so a change to generated SQL shows up as a diff in review — Available.

## Trust boundaries

Application code that Frelis SPO runs or trusts, each documented as such:

| Boundary | Status |
|---|---|
| The connection-opened hook | Available |
| Raw SQL and data steps inside a migration | Available |
| Raw SQL reads and writes | Available |
| The file scan hook and key providers | Experimental |

## Not offered

A general SQL parser; per-class SQL overrides or custom CRUD statements; client-side filtering as a
fallback.
