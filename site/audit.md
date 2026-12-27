# Audit trail

<!-- spo-feature: audit_levels -->
Available since `0.1.0-alpha.5`. Current pre-release: `0.1.0-alpha.8`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

Frelis SPO records who changed or read what and when at the level you choose, without requiring application-level audit code.
Audit rows for successful changes are written **on the server in the save's transaction**: a rolled-back save leaves no change entries, and a commit never succeeds without its required change entries. Security refusals and read auditing have separate rules described below.

## Levels

Configure the model-wide default with `UseAudit(level, configure)` and override per class with `[SpoAudit(level)]` (never below `Basic`):

| Level | What is recorded | Tables created |
|---|---|---|
| `Basic` (default) | `CreatedAt`, `ModifiedAt`, `DeletedAt`, `CreatedBy`, `ModifiedBy`, `DeletedBy` on the entity row (and read-only UTC `DateTimeOffset` views `CreatedAtOffset`, `ModifiedAtOffset`, `DeletedAtOffset`, non-persistent and refused in queries). | None (zero overhead). |
| `Changes` | One `spo_audit` row per inserted, updated, deleted, restored, or purged entity, plus many-to-many links (`LinkAdded`/`LinkRemoved`), aggregated owner links, migrations, level changes, and custom events. | `spo_audit`, `spo_audit_value`, `spo_audit_seal` (`frankenspo-audit` stream). |
| `Values` | Everything in `Changes`, plus one `spo_audit_value` row per changed field with old and new values according to its treatment. | Same as `Changes`. |
| `Security` | Everything in `Values`, plus `Denied` (write-gate / field-access refusals) and `LockTimeout` entries written on the same connection after rollback (never storing refused values). | Same as `Changes`. |
| `Reads` | Everything in `Security`, plus `spo_audit_read` and `spo_audit_read_key` rows for queries, pages, cursor pages, projections, aggregates, get-by-key, streams, and raw SQL reads; local and remote association loads and refresh (since `0.1.0-alpha.7`). | Adds `spo_audit_read`, `spo_audit_read_key` (`frankenspo-audit-reads` stream). |

When a data layer is activated, a class whose level differs from the last recorded one gets one entry of kind `LevelChanged`; `GetStateAt` refuses a time before a class was last raised to `Values` (`SPO1388`). In tenant mode a level belongs to the model, so the entry is written once, with an empty tenant id, and holds for every tenant: `Audit.Query()` of one tenant does not show it, a system ObjectSpace over all tenants (`SpoTenantScope.AllTenants`) does, and its `Seal()`, `Verify()` and `Purge()` work on the chain of these entries. Single-tenant audit operations (`ForObject`, `ReadsOf`, `Decrypt`, `GetStateAt`, `Revert`, `Stage`, `WriteNow`, `WriteNowAsync`, `WriteSecurityEventAsync`, `StageSecurityEvent`) are refused on `SpoTenantScope.AllTenants` (`SPO1181`). A database per tenant has its own entries. A purge that removes the last `LevelChanged` entry of a class writes a new one that repeats the level.

At level `Values` a new row writes a value row only for a field that differs from its type's default: none for `null`, `false`, zero (also the zero member of an enum), an empty text or byte array, `Guid.Empty` and the first date or midnight. In the entry of the creation, `null` and an empty text therefore look the same. A `DateTimeOffset` is written as its UTC instant, so the log does not hold its offset.

`Denied` and `LockTimeout` entries are written for a refused or timed-out save, bulk statement or row lock, also when the middle tier
refuses the write for a remote client. They are written after the refused work was rolled back. **In a transaction your application opened
itself** there is no moment after its rollback: the entry is written inside your transaction, so it stays only if you commit. Let Frelis SPO
open the transaction (`ExecuteInTransaction`) where refused attempts should stay on record. If writing such an entry fails, for example
because the connection is lost, the caller still gets the original refusal, and only the diagnostics name the missing entry.

## Company-owned changes

Since `0.1.0-alpha.7`, a row's audit entries at `Changes` or higher use the company of the row in the save, also when the current company differs. The link's two keys and company come from the link write itself. Removing a link by hard-deleting or purging an endpoint writes `LinkRemoved` even if the other endpoint was never loaded. Hard deletes and cascades preserve each row's company before it goes. Bulk changes use the company returned by each changed row. System privacy restriction, lift, export, erasure and retention events for company-owned rows use the scoped row company as well. A save fails if a required company cannot be resolved.

For read auditing (`Reads`) in company mode, queries, keyed reads, loads, streams, projections and subject exports on a company-owned class record the company of each loaded row. When a read returns rows from multiple active companies, Frelis SPO writes one read audit entry per company with its own row count, key list and truncation flag. Ordinary projections use the company of each source row, including when a projection selects no company field. Aggregates, grouped or distinct projections, raw SQL reads and `stream-start` write one entry per active company when more than one company is active. `Denied` and `LockTimeout` entries also carry the row's known company when available.

> **Known issue in `0.1.0-alpha.6`.** In company mode with change auditing enabled, adding or removing a company-owned link could fail the commit, an implicit link removal could lack an entry, and audit entries for a hard delete or a system privacy operation could have a null company. A company-owned class using the boxed row path could also get the caller's current company instead of the row's company. An audit reader in another active company with audit permission could see entries treated as shared. Fixed in `0.1.0-alpha.7`.

Since `0.1.0-alpha.7`, audit queries, history reconstruction and purge accept UTC boundaries with 100 ns ticks. The comparison against stored whole-microsecond timestamps is exact, including inclusive and exclusive endpoints. Old audit entries stay intact, including their seal hashes. For a class that currently requires company ownership, a row-specific entry or read entry with a null company is visible only to a system reader. An ordinary reader cannot reconstruct or revert an object's history across a hidden entry. For a shared class, old null-company entries remain shared because their former ownership cannot be inferred. Older entries with an incorrect non-null company cannot be identified or repaired automatically. Intentionally company-independent, keyless events follow their documented visibility.

An administrator can count legacy entries that need review for each company-owned class using its stable entity ID. For the default audit table names, bind `@owned_entity_id` to that class's ID:

```sql
SELECT COUNT(*) FROM spo_audit
WHERE company_id IS NULL AND entity_id = @owned_entity_id
  AND entity_key IS NOT NULL;
```

For read audit entries, count from `spo_audit_read` with the same company and entity conditions (there is no entity-key column in that table). Include `tenant_id = @tenant_id` when checking one tenant in tenant mode. Use the actual table names if the model adds a prefix or schema. This check is read-only and does not change the audit trail.

## Field treatments

Precedence: **`[SpoAuditExclude]` > `[SpoGdpr]` / `[SpoPrivacy]` > `[SpoAuditMask]` > `Hash` (binary) > `Plain`**.

| Marker / Type | Stored in `spo_audit_value` | Shown in `space.Audit` | Key |
|---|---|---|---|
| None (scalar / reference key) | Invariant text | The value | — |
| `[SpoGdpr]` | AES-256-GCM ciphertext | `[gdpr]` | Person's key |
| `[SpoPrivacy]` | AES-256-GCM ciphertext | `[privacy]` | Tenant privacy key |
| `[SpoAuditMask]` | AES-256-GCM ciphertext + mask hint | `****1234` (last 4 chars) | Audit purpose key |
| `[SpoAuditExclude]` | Nothing (`null`) | `[excluded]` | — |
| `byte[]` (unprotected) | Byte length + keyed HMAC-SHA256 | `[42 KB]` | Audit purpose key |
| `byte[]` with `[SpoGdpr]` / `[SpoPrivacy]` | Byte length only | `[42 KB, gdpr]` | — |

When a save moves a row to another person, a changed `[SpoGdpr]` value has two keys: the old value stays under the former person's key and
the new one goes under the new person's key. Without a former person the old value is under the unattributed key. If the former person's key
is already destroyed, the old value is not recorded and reads as `[erased]`.

### The identifier rule

Identifiers (`actor`, row keys `entity_key` / `related_entity_key`, `reason`, mask hints, custom entry messages) stay readable on purpose so the log remains usable to meet legal duties and defend claims.
**Protected values** (personal, confidential, masked) are encrypted and become permanently unreadable (`[erased]`) when the corresponding key is destroyed.
Use `Guid` keys for `[SpoDataSubject]` entities (a `string` key emits analyzer warning `SPO0130`).

## Who, when, on behalf, and causation

- **`actor`**: `Context.UserId` (capped at 250 chars), `system:<reason>` for a system ObjectSpace, or `anonymous` when unset. A user id that itself starts with `system:` (in any case) is written as `user:<id>`, so it never reads as a system actor; `ByActor` takes the written text.
- **`occurred_at`**: Always the model's `TimeProvider` UTC time at save (even when `KeepSuppliedAuditTimes()` keeps imported row timestamps).
- **Acting on behalf**: `SpoExecutionContextBuilder.WithOnBehalf(name, id)` is accepted **only** when `ISpoAuditAccess` grants `SpoAuditPermission.Impersonate` (or in a system ObjectSpace); otherwise commits fail closed with `SPO1382`.
- **`correlation_id` / `causation_id`**: Cleaned of control characters and capped at 200 characters; transaction blocks supply a default correlation id.
- **Reason and correlation id of your commits**: set `space.AuditReason` (up to 1000 characters) and `space.AuditCorrelationId` (up to 200)
  before `CommitChanges`. They belong to the next commit: a **successful** commit clears both (also one with nothing to write; inside a
  transaction block, the block's commit), and so does `Rollback`; a **failed** commit keeps them, so a retry carries them. A nested
  ObjectSpace writes nothing: its values are not carried to the parent, set them on the root. A value that is empty, too long or holds a control character is `SPO1393`: nothing is cut. Without a
  correlation id nothing is invented (a transaction block still supplies its own); passing the current trace id
  (`Activity.Current?.TraceId.ToString()`) links the entries to your traces. They cover the entries a `CommitChanges` writes (custom entries
  included) and the entries of a bulk call (kinds `BulkUpdate`, `BulkDelete`, `BulkPurge`, with the plain reason), not raw writes (a raw write takes its own reason, see below). A value set here wins over the context's item; a reason Frelis SPO writes itself (a revert) stays.
  A remote ObjectSpace works the same way ([middle tier](middle-tier.md#audit-reason-and-correlation-id)). Reasons stay readable: no personal data.

  ```csharp
  space.AuditReason = "price correction, ticket 4711";
  space.AuditCorrelationId = Activity.Current?.TraceId.ToString();
  space.CommitChanges();
  ```
- **`client_info`**: Off by default (`CaptureClientInfo(false)`) because IP addresses are personal data.

## Audit of raw SQL writes

`ExecuteSql` knows no rows: the statement is the application's text. On a class at level `Changes` or higher the call is refused (`SPO1383`) unless it names the table in `SpoSqlWriteOptions.Tables`, sets `AcceptUnaudited = true` and gives a `Reason`. It then writes **one** entry of kind `RawWrite` in the statement's own transaction, so the change and the entry stand or fall together. The entry names the entity of the first audited class in `Tables`, carries no key and no value rows, and its reason is `raw-write: tables=<names> rows=<count> hash=<16 hex> reason=<your reason>`: the table names come first, the hash is of the statement text with every hole as `?`, so neither a value nor a caller's text can change what the entry names. The entry always names every table whole: when the names are too many for the 1000 characters of the reason (with the row count and hash) the call is refused (`SPO1383`) before any SQL. The entry belongs to no company, so a reader of any company meets it if they may read every class whose table it names. Since `0.1.0-alpha.7`, an ordinary company reader sees the class, time, actor and statement hash; the table list, row count and reason are available to a system reader. `GetStateAt` and `Revert` still apply the stored marker whatever the read access to the class the entry is filed under. Without `Tables` on a model that has such a class the call is refused, because the statement could change any of them.

`GetStateAt` of an object of a named class reports every field as unknown (`"raw-write"`) for the time before a later `RawWrite` that named its table; commits older than that raw write still count. `Revert` across a `RawWrite` of the class's table is refused (`SPO1389`), also with `force`. Read the entries with `Audit.Query().ByKind(SpoAuditKind.RawWrite)`. The entry is part of the seal chain like any other.

## Threat model and tamper evidence

Frelis SPO provides layered tamper evidence. PostgreSQL and SQL Server install guard triggers with the audit tables. On an existing database, `CreateOrCheck` and `Migrate` reconcile the guards. `CheckOnly` reports a missing, disabled or outdated guard as `SPO1004` with `AuditGuardMissing`. SQLite has no audit guard trigger.

1. **Append-only API**. The audited, system-only `Purge` is the API for deleting eligible audit rows.
2. **PostgreSQL guard triggers (`SPO1381`)**. Audit tables reject `TRUNCATE`. Row guards allow the sealer's first assignment of `seq` when every other column stays the same, and allow the audit purge for the duration of its operation.
3. **SQL Server guard trigger (`SPO1381`)**. The trigger checks updates and deletes. It allows the sealer's first assignment of `seq` when every other column stays the same, and allows the audit purge for the duration of its operation. A refusal rolls back the transaction. Through Frelis SPO writes the refusal is a `SpoObjectSpaceException` with code `SPO1381`.
4. **SHA-256 entry hashes (`entry_hash`)**: Computed on every entry and its value rows in canonical format version 1 when written.
5. **Keyed HMAC-SHA256 seal chain (`spo_audit_seal`)**: A background sealer (or `systemSpace.Audit.Seal()`) assigns monotonic `seq` values to entries older than `SealLag` (must exceed `UseLockWait`, `SPO1380`) and appends chained HMAC seals keyed from the tenant's key chain. Without a tenant key provider, activation fails closed (`SPO1387`) unless you explicitly opt out with `UseAudit(..., a => a.NoSeals())`.
6. **What remains possible**: the seals prove what they cover, not that nothing was removed. Someone with write access to the database, past the guard, needs **no key** to remove the newest entries together with their seals, to remove the whole log, or to delete the seals so that the sealer seals a rewritten log again from the start. With the sealing key as well (including root keys stored unwrapped in the database), they can forge any chain. To notice this, regularly store the number and the hash of the newest seal outside the database and check that this seal is still there with the same hash. Protect root keys outside the database.

Keep ownership of the audit tables and schema changes with a migration role. Grant the runtime role only the access it needs. In SQL Server, reserve permission to truncate audit tables for the migration role because `TRUNCATE TABLE` does not fire the update and delete trigger.

### Canonical entry hash format (version 1)

External verification tools can recompute `entry_hash = SHA-256(bytes)` from:
1. Format version byte `0x01`.
2. 20 entry fields in fixed order (`tenant_id`, `id`, `company_id`, `occurred_at` ISO-8601 `"O"` UTC, `actor_id`, `actor`, `on_behalf_id`, `on_behalf`, `kind` decimal int, `entity_id`, `entity_name`, `entity_key`, `row_version` decimal long, `related_entity_id`, `related_entity_key`, `transaction_id`, `correlation_id`, `causation_id`, `reason`, `client_info`), each encoded as `0x00` for null or `0x01 || uint32_be(utf8_len) || utf8_bytes`. (`seq` and `entry_hash` are excluded.)
3. `int32_be(value_count)` followed by value rows sorted ascending by `field_number`, each encoded as `int32_be(field_number)`, `field_name`, `int32_be(treatment)`, `old_value`, `new_value`, `old_hint`, `new_hint`, `key_id` (values exactly as stored, including ciphertext).

## Level `Reads`

> **Known issue in `0.1.0-alpha.6`:** Remote list, page, cursor, projection and scalar reads could return data without read audit entries, and a remote get-by-key on a model with read auditing could throw `SPO1217` after receiving its answer. Local bounded query terminals, association/delayed loads and refresh could also read database rows without recording them. Fixed in `0.1.0-alpha.7`.

- **`SpoAuditFailure.Block` (default)**: Inserts `spo_audit_read` and `spo_audit_read_key` on the read's own connection before returning results; if the insert fails, the read fails. Since `0.1.0-alpha.7`, the ObjectSpace remembers the failed entries with their original ID, time, actor, sanitized filter and capped keys. Its next read or commit first retries the owed entries. This includes identity-map and pending-object results, loaded generated references and collections, and asynchronous loads. If the audit store remains unavailable, the call fails again and the caller's unsaved changes remain in the ObjectSpace. A retry of an entry already written uses its original ID and does not add a duplicate.

  An owed entry written inside an ObjectSpace-owned transaction remains owed until that transaction commits. A rollback of the transaction or of a savepoint containing the write makes it owed again. The ObjectSpace retains only failed read records, with a fixed limit of 100 failed reads per open transaction. Once the limit is reached, further reads fail until the transaction ends. The commit still has to write any unpaid entries before it can succeed. When the ObjectSpace works inside a transaction your application owns, read entries, including repaid ones, stand or fall with that transaction: if your application rolls it back, they are gone. Inside an open transaction, a Block-mode audited read on a provider supporting savepoints uses a savepoint and its release around the audit insert, adding provider-specific statements.

  This guard controls what a new ObjectSpace call or a generated navigation access returns. State-only checks, such as `IsDelayedLoaded`, `IsNewObject` or `IsModified`, remain available during an audit outage. In-process application code and lifecycle hooks may already hold object references and scalar values. A rolled-back transaction also removes successful read entries written in it. For an application-owned transaction, dispose its ObjectSpace and open a new one after an external rollback, as with the other ObjectSpace state.

  > **Known issue in `0.1.0-alpha.6`:** A failed Block-mode read audit could leave rows in the identity map, and later reads could return those rows without retrying the failed audit. Fixed in `0.1.0-alpha.7`.
- **`SpoAuditFailure.Log`**: Buffers read entries in an in-process channel flushed every 500 ms or 200 entries (and on `SpoDataLayer.Dispose()`). Up to ~500 ms of read entries can be lost on an abrupt process crash.

Since `0.1.0-alpha.7`, the transaction boundary for Block-mode audit writes from lifecycle hooks follows the ordinary commit phases:

| Hook phase | Where the read entry is written | Effect of a rollback |
| --- | --- | --- |
| `OnSaving` / `OnDeleting`, before a normal commit opens its transaction | Immediate short read-audit transaction | A later failed commit leaves that earlier read entry in place. |
| `OnSavingServer` and other reads during an open commit transaction | The running commit's transaction | A rollback of the commit or its savepoint removes its read entries. |
| `OnSaved` / `OnDeleted`, after a normal commit ends | Immediate short read-audit transaction | This read has its own outcome. |
| Any phase while a caller-owned transaction or `ExecuteInTransaction` block remains open | The caller's transaction or the block's transaction | Rolling back that transaction removes its read entries. |

Remote client hooks that read before sending a commit make independent server read requests. The server records those reads on its own request connection. Log mode keeps the background channel, separate from the connection of a running commit.

> **Known issue in `0.1.0-alpha.6`.** An audited physical read from a server-side saving hook could attempt to start a second transaction and fail the commit. The new audit coverage for bounded `First` and `FindObject` reads also requires this correction to preserve successful hooks in alpha.7. Fixed in `0.1.0-alpha.7`.

- **Filter text**: Stored structurally with `?` in place of every filter value (never literal values).
- **`ReadKeyCap` (default 1 000)**: Records up to `ReadKeyCap` keys per read and sets `truncated = true` when more keys were returned. Since `0.1.0-alpha.7`, the maximum accepted cap, `int.MaxValue`, also works for entity lists, delayed loads and privacy exports; the truncation probe cannot overflow.
- **Middle tier (since `0.1.0-alpha.7`)**: The server records `get-by-key`, `query`, `page`, `cursor`, `projection` and `aggregate` reads under the authenticated caller’s tenant and current company. Every association or include target list that it sends gets a `load` entry for the target class. The public `Refresh` route, batched get-by-keys and reference-by-key loads use `refresh`. Entity reads with no visible rows and empty projections write no entry, while a scalar aggregate writes one without keys even when there were no matching rows. A bounded list sent for `First` or `Single` is recorded as the list it was. An identity-map hit needs no new read. A content-only file download does not add another object-read entry; delayed loads are refused on a remote ObjectSpace. The commit’s internal refresh does not add a separate read entry.
- In a **local ObjectSpace** (since `0.1.0-alpha.7`), `First`, `Single`, their default-returning forms, `ElementAt` and `FindObject` record the bounded entity reads as `page` (or `projection` for selected values, including grouped results). Association loads, including include and lazy-load targets, and delayed-property reads use `load`; `Refresh` and `ReloadObject` use `refresh`. The audit records physical materialized rows, with the audited class and capped keys (including the candidates read when `Single` refuses multiple results). Objects or collections served entirely from memory or an ancestor ObjectSpace make no new entry. Pending objects and link changes are excluded from load counts.
- **Streaming (since `0.1.0-alpha.7`)**: Each physical stream writes a `stream-start` entry for every audited class before the data statement runs, with zero rows and no keys. After the reader closes, a `stream` entry records the rows actually yielded and their keys up to `ReadKeyCap`. This includes an empty stream, early break or disposal, an exception in the consumer or reader, and cancellation. A Block-mode start failure prevents the data statement and leaves the zero-row start/end pair owed for retry. An end failure on normal completion is thrown. On early disposal, exception or cancellation, an end failure leaves the record owed, preserving the original outcome. Block mode records on the stream's connection and its existing transaction boundary. Log mode keeps its best-effort buffered behavior.

  > **Known issue in `0.1.0-alpha.6`:** A stream stopped early could return rows without writing a read audit entry. Fixed in `0.1.0-alpha.7`.
- **Limits**: Objects served from the identity map without a database query are not recorded. Raw SQL reads on a model with any `Reads`-level class must declare `SpoSqlOptions.Tables` (`SPO1384`); they record statement hash and row count without row keys. Read tables are not yet included in the HMAC seal chain.

## Reading, decrypting, purging, reconstructing, reverting, and custom entries

- **Permissions**: Without a registered `ISpoAuditAccess`, only a system ObjectSpace may read, decrypt, purge, seal, or verify (`SPO1385`). Reads enforce tenant/company scope, `ISpoQueryFilter`, and `ISpoFieldAccess` (denied fields render as `[denied]` and cannot be decrypted). Since `0.1.0-alpha.7`, the audit uses the current ObjectSpace’s ordinary row and field permission decisions, including the built-in security package and hierarchy restrictions. An entry holds no row a filter could be evaluated on, so a non-system reader must be able to read every row of a class to see its entries. A constant-true filter restricts nothing. A read restriction on an ancestor or on one of the class’s possible descendant types hides that class’s history, including reads of that class, `GetStateAt`, `Revert`, and `Count`. `Decrypt` checks that the supplied entries are still visible under the requesting ObjectSpace’s scope and masks withheld fields even when an entry came from an earlier permission snapshot. The database leaves those entries out before it applies `Skip` and `Take`, so a page is short only at the end of the log and `Count` is the number of entries paging returns. Entries about no object (a custom entry without one) are no class's and stay visible. Pages and counts send the restricted table names for raw-write entries in a single parameter.

  **Behavior change in `0.1.0-alpha.7`.** Named global filters with `CanIgnore = false` are part of the class's read restriction, including filters declared by an ancestor or descendant. A mandatory row filter hides that class's entire audit history from ordinary readers, even if its own row happens to pass. Use a system ObjectSpace when privileged audit access is required, or declare `CanIgnore = true` for a convenience filter. Ignorable global filters do not restrict history; registered query filters still apply.

  For `LinkAdded` and `LinkRemoved` (since `0.1.0-alpha.7`), a non-system reader must be able to read both endpoint classes without a row restriction. A restriction on a hierarchy base also restricts its derived classes. When an implicit link removal names an unloaded endpoint by its declared association class, any restricted descendant makes that endpoint hidden. A stored base-class ID is treated the same way when the base is concrete, because the entry format cannot distinguish the two cases. The audit query uses the stored class IDs and does not read endpoint rows. A system reader can see both ends.

  > **Known issue in `0.1.0-alpha.6`.** With change auditing enabled, a read restriction declared on a base class could leave entries of a derived class visible to an audit reader. With built-in security, ordinary audit reads could also hide all class history even with an unrestricted read grant. Decryption did not recheck current class visibility. Fixed in `0.1.0-alpha.7`.

  > **Known issue in `0.1.0-alpha.6`.** With change auditing enabled, the reader checked only the primary class of a many-to-many link audit entry. An authorized audit reader could see a related class and row key even when that class was read-restricted. Fixed in `0.1.0-alpha.7`.

- **`space.Audit.ForObject(obj, includeAggregated)`**, **`space.Audit.Query()`**, **`space.Audit.ReadsOf<T>(key)`**: Read history newest-first with shown values. `ReadsOf` batches read-id lookups so histories with thousands of read entries stay within every database's parameter and expression limits.
- **`space.Audit.Decrypt(entries)`**: Requires `SpoAuditPermission.Decrypt`; writes one `AuditDecrypt` entry per call; destroyed keys return `[erased]` (`IsErased = true`). The old and the new value may belong to two people; then only the erased one reads `[erased]`, and `IsDecrypted` is true as well.
- **`systemSpace.Audit.Purge(olderThanUtc)`**: System-only; removes only whole sealed ranges older than `olderThanUtc`, writes an `AuditPurge` entry and a purge seal in the same transaction, keeps its own entry, and preserves chain verifiability.
- **`space.Audit.GetStateAt(obj, atUtc)`** and **`space.Audit.Revert(obj, transactionId, force)`** (first scope: scalar fields and reference keys of one object; children and link membership are later): `GetStateAt` refuses times before the last `LevelChanged` to `Values` (`SPO1388`) and returns `null` before `Create`; `Revert` applies an `Update` commit's old values through normal setters so the next commit runs hooks, write gates, and version checks and records `SpoAuditKind.Revert` (a save that writes none of the reverted values, for example after `Rollback` or a reload, is an ordinary update) (`SPO1389` for refusals; `force: true` overrides only later-change conflicts, never erased/excluded/hashed values). If a failed transaction leaves the reverted changes pending, a successful retry records them as a revert.
- **Custom entries**: `space.Audit.Stage(code, message, about)` enqueues a `SpoAuditKind.Custom` entry committed atomically with `CommitChanges` (cleared on `Rollback`); `WriteNow` and `WriteNowAsync` write immediately. Codes must be 1–128 ASCII letters, digits, `.`, or `-`; messages are stored readable and must not contain personal data.
- **Personal-data request entries**: retention policy changes (`PrivacyPolicyChanged`), subject erasure (`PrivacyErase`), processing restriction and lift (`PrivacyRestrict`, `PrivacyLift`), and explicit retention erasure (`PrivacyRetentionErase`) write entries in the same transaction as their action; see [Personal-data requests](privacy-requests.md).
