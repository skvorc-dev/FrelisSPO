# Personal-data requests

<!-- spo-feature: compliance_helpers -->
Available since `0.1.0-alpha.5`. Current pre-release: `0.1.0-alpha.11`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

Frelis SPO **supports personal-data requests**: inventorying declared fields, managing append-only retention policies per company, exporting a person's data as one consistent snapshot, permanently erasing non-retained personal data while keeping rows and foreign keys, restricting and lifting processing in the commit pipeline, and finding and explicitly erasing expired fields. The legal assessment, retention periods, and request workflows belong to the operator and the application.

Every helper below requires a **system ObjectSpace** scoped to a single tenant and all companies (`CreateSystemObjectSpace(reason, SpoTenantScope.ForTenant(tenantId))`). With a normal local ObjectSpace the operation is refused with `SPO1421`. A middle-tier ObjectSpace refuses these personal-data administration operations with `SPO1216`.

## Describing fields and the inventory

Personal-data fields declared with `[SpoGdpr]` (see [Personal-data fields](personal-data.md)) can carry `Purpose`, `Retention`, `RetentionFrom`, `LegalBasis`, `Retain`, and `ExportExclude`:

```csharp
[SpoEntity("1c9a6c9b-39ae-511c-b6c2-1d2bb64f1821"), SpoDataSubject, SpoCompanyOwned]
public partial class Customer : SPOBaseObject
{
    [SpoField(1), SpoGdpr(Purpose = "contact", Retention = "P2Y", RetentionFrom = nameof(ClosedOn),
                          LegalBasis = SpoLegalBasis.Contract, Searchable = true)]
    public string? Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); }

    [SpoField(2), SpoGdpr(Purpose = "billing", Retention = "P10Y", RetentionFrom = nameof(ClosedOn),
                          LegalBasis = SpoLegalBasis.LegalObligation, Retain = true)]
    public string? TaxNumber { get => field; set => SetPropertyValue(nameof(TaxNumber), ref field, value); }

    [SpoField(3)]
    public DateOnly? ClosedOn { get => field; set => SetPropertyValue(nameof(ClosedOn), ref field, value); }
}
```

- `definition.PersonalDataInventory()` (and `model.PersonalDataInventory()`) returns every declared personal and confidential field with its entity, kind, purpose, legal basis, default retention period, retention-from field, retained flag, searchability, subject path, and export-exclusion flag — ready as structured input for a record of processing.
- Build-time checks (`SPO0170`–`SPO0179`) and activation checks (`SPO1470`–`SPO1473`) enforce valid ISO 8601 duration grammar (`P<n>Y<n>M<n>D` or `P<n>W`), consistent retention/legal basis per purpose, and non-protected `RetentionFrom` date columns.

## Retention policy rows per company

The built-in schema stream `frelis-spo-personal-data` creates `spo_retention_policy` and `spo_subject_state` automatically whenever the model has protected fields or `[SpoDataSubject]` classes.

`sys.PersonalData.Policies` manages append-only retention policy rows:

- **`SetAsync` / `Set`**: appends a policy row for `(companyId, purpose, validFrom)` with a retention period (or `null` to retire a prior override), legal basis, optional law reference (control characters stripped, max 500 characters), and reason. Past `validFrom` dates require an explicit `backdate` reason (`SPO1479`). Duplicate `(company, purpose, validFrom)` rows are refused (`SPO1478`). Setting a company row without company mode is refused (`SPO1480`). Every write records a `SpoAuditKind.PrivacyPolicyChanged` audit entry in the same transaction.
- **`GetEffectiveAsync` / `GetEffective`**: resolves the active policy on a date with precedence **company override > tenant default > attribute default**. Retiring an override (`retention: null`) falls back to the attribute default.
- **`ListAsync` / `List`**: returns the tenant's full append-only policy history.
- **`CheckAsync` / `Check`**: reports four hygiene findings: declared purposes without policies, policy rows for unused purposes, company-specific rows for shared-only purposes, and stored rows whose `RetentionFrom` column is `NULL`.

## The subject set

At activation, Frelis SPO indexes every 1-to-3-hop reference path ending at a `[SpoDataSubject]` root class (`SubjectPathIndex`). For a person `P`, their subject set is:

```text
Subject P (the person's own row)
  ├─ 1..3-hop rows holding personal fields along subject paths (e.g. Order -> OrderLine)
  ├─ many-to-many link rows attached to any row in the set
  └─ references only: rows pointing to P outside any personal-data path (type + key only)
```

- **Files and export-excluded fields:** related rows whose only personal data on the subject path is a `[SpoGdpr]` file or image property are included in the subject set and its export (including file metadata and authorized file content). Related rows whose only personal fields are marked `ExportExclude = true` remain part of the subject's membership for processing restrictions and retention checks, while their excluded fields stay out of the exported JSON.
- **References only:** rows that reference `P` through a non-subject path are listed by entity type and key only; another person's personal fields on a shared row are never expanded.
- **Unattributed values:** when `SubjectRequired` is disabled, values saved with no resolved subject are encrypted under the tenant's unattributed key. They belong to no person, never appear in any subject set or export, and are never erased by a person's erasure.

## Export (access and portability)

`sys.PersonalData.ExportSubjectAsync<T>(key, options)` / `ExportSubject<T>(key, options)` reads the subject set in **one snapshot transaction** (`RepeatableRead` on PostgreSQL, snapshot isolation on SQL Server, one read transaction on SQLite; refused inside an open transaction with `SPO1476`, missing subject `SPO1474`, row limit `SPO1475`).

- Ignores global query filters and soft delete (stored = exported); tenant and company scopes always apply.
- Excludes `[SpoPrivacy]` (confidential), `[SpoExportExclude]` / `ExportExclude = true`, and fields denied for `SpoOperation.Read` by `ISpoFieldAccess`. No tenant or company ids appear in the JSON. A subject class derived from `SpoUser` does not export its internal security stamp.
- `WriteJsonAsync(stream)` / `WriteJson(stream)` streams versioned JSON (`"format": "frelis.spo.subject-export"`, `"version": 1`) with stable ordering and canonical invariant values.
- For an erased subject, only retained values, keys, references and file metadata are included. Content whose key was destroyed is withheld.

### Files and read history

Both export forms include metadata for file and image properties of objects in the subject set. The optional JSON `files` array identifies each file and its owner and includes its name, media type, size, hash and image dimensions where available. When the file is confidential or the export caller cannot read its content, the metadata sets `withheld` to true. A file with `ExportExclude = true` has no metadata or content entry.

Use the overload with a destination stream to include file contents. The same snapshot transaction captures rows and writes the JSON. The `content` array holds consecutive base64 chunks. Decode each chunk in order to recover the original bytes. `MaxFileBytes` is the total readable file content budget. It defaults to 256 MiB. Exceeding it raises `SPO1484` before writing any output. Asking the handle form for file content raises `SPO1483`.

```csharp
var options = new SpoSubjectExportOptions
{
    IncludeFiles = true,
    IncludeReads = true,
    MaxFileBytes = 128L * 1024 * 1024,
};
await system.PersonalData.ExportSubjectAsync<Customer>(customerId, options, destination, cancellationToken);
```

When read audit is enabled, `IncludeReads` adds a `reads` array containing recorded readers for the subject set, newest first. `MaxRows` also limits the number of read entries, and `readsTruncated` indicates that matching reads were omitted. An individual entry's `keysTruncated` indicates that the original audit record reached its own key limit. With the audit trail enabled, the transaction records `PrivacyExport` and the system ObjectSpace's reason.

## Erase (final, rows kept)

`sys.PersonalData.EraseSubjectAsync<T>(key, reason)` / `EraseSubject<T>(key, reason)` runs in **one transaction**:

1. Records `Erased` in `spo_subject_state` (overriding any active restriction and bumping `state_version`).
2. Destroys all person keys (active and retired) and clears non-retained personal search hashes by key destruction when a key provider is configured.
3. Writes a `SpoAuditKind.PrivacyErase` audit entry with the reason (no personal values).

- **Rows and foreign keys stay intact.** Non-retained personal fields across all tables and prior audit entries read as erased (`IsErased == true`) and are no longer searchable.
- **What stays readable:** `Retain = true` fields (encrypted under the retention key) and `[SpoPrivacy]` confidential fields (encrypted under the privacy key) remain readable; unrelated fields are untouched.
- **Erased is final:** any later commit (including from a system ObjectSpace) that writes a personal, non-retained field of a row in an erased person's set fails before any statement with `SpoSubjectErasedException` (`SPO1481`). Retained and unrelated fields stay writable, and a returning person is created as a new row with a new key. Calling erase twice is idempotent (`AlreadyErased == true`).
- **Memory and backups:** ObjectSpaces that loaded plain values before erasure keep them in memory until released. Restoring an older database backup restores its key rows; manage backup retention separately.

### Verify a restored backup before reopening

Restore the backup to an isolated target with application access and background jobs disabled. Recover external file stores to the corresponding point and use the key material authorized for that backup. In isolation, verify that representative protected content can be read with the recovered keys.

1. If the application seals its audit trail, verify the restored [audit chain](audit.md#threat-model-and-tamper-evidence). At the audit level `Basic`, or with `NoSeals()`, there is no chain to verify: note that in the external operations log and go on to step 2. Compare the database and chain identity, latest seal number, covered sequence and hash with records kept outside the restored database. A valid older chain can omit valid later entries. Preserve any surviving evidence of the missing interval and record the recovery in the external operations log.
2. Reconcile erasure and restriction requests after the backup from your independent request record. Use an authorized system ObjectSpace to reapply erasures for the original subject keys and restore the effective restrictions. Verify erasure for the affected non-retained fields and content, confirm the expected restriction state, and check that the audit trail records the replay operations when enabled. Keep the restored data isolated if you cannot account for requests in the lost interval.
3. Reconcile each [number series](sequential-numbers.md) with an independent record of issued numbers. `CheckNumbers` compares counters with restored rows. If a counter would reuse a number issued after the backup, use `SetNextNumber` to advance it above the highest reconciled number for that series. Include the applicable tenant, company, property and series values in the reconciliation.

Review the reconciliation before reopening application access or restarting background jobs.

## Restrict and lift

`sys.PersonalData.RestrictSubjectAsync<T>(key, reason)` and `LiftRestrictionAsync<T>(key, reason)` (and their synchronous twins) manage processing restrictions in `spo_subject_state`, each audited (`PrivacyRestrict`, `PrivacyLift`). Restricting an erased subject is refused with `SPO1481`.

- **Built-in commit rule:** inside every commit transaction (next to the write gate, before any write statement), any update, delete, insert, many-to-many link change, hook-created row (`OnSaving`), child ObjectSpace merged change, or `Audit.Revert` touching a restricted person's set fails with `SpoSubjectRestrictedException` (`SPO1482`). This includes owned `SpoFile` and `SpoImage` rows belonging to the subject or its related rows, as well as related rows whose personal data consists only of `ExportExclude = true` fields or `[SpoGdpr]` files. Bulk updates, deletes and purges on affected entity types (including file classes) are refused with `SPO1482`. A cached restriction may refuse before the write starts. The decisive bulk check reads stored restrictions while a shared tenant guard keeps them stable through the write transaction, including inside `ExecuteInTransaction`. An ordinary save that has passed its check before a restriction commits can finish as the earlier operation. Ordinary saves do not need the per-tenant lock. A hard delete, purge or bulk hard delete of an object linked to a restricted person's set counts as a link change, because it removes the link rows; a soft delete keeps them and is allowed.
- **System ObjectSpace override:** restriction applies to system ObjectSpaces too, unless the caller opens an audited `using (sys.PersonalData.OverrideRestriction(reason))` scope (refused outside a system ObjectSpace with `SPO1421`), which records an override audit entry in the commit transaction. For an override, the rule can resolve proposed membership for audit with ordinary scoped reads. A save that encrypts a personal field or file still takes the locks it needs for that operation.
- **Fast path:** while the tenant's cached `state_version` shows no restricted subjects, restriction checks add zero statements. With active restrictions, the commit uses parameterized `EXISTS` queries for stored membership and reads the relevant intermediate rows under transaction locks for proposed membership. It uses a staged intermediate reference when the same commit writes that reference. A hard delete also checks each link table that leads into a person's set.
- **Other application instances:** the instance that restricts, lifts or erases applies the change at once. For ordinary tracked saves, every other instance and every other data layer in the same process re-reads `state_version` at most every 10 seconds. During that interval an instance can still save a change to a person who was just restricted or erased. Where that matters, stop writes for that person first, or check the person's rows again after 10 seconds.
- **Reads and exports stay allowed** while restricted. After `LiftRestrictionAsync`, the state row is deleted and writes work again.
- **Documented gap:** raw SQL writes (`ExecuteSql`) bypass the ORM's entity pipeline and are not checked by the restriction rule.

SQLite uses its existing write transaction lock. On PostgreSQL and SQL Server, the database role for bulk writes that can affect a restricted subject, or for retention, needs permission to read and lock the tenant's version row in `spo_subject_state`. The first guarded write can insert that row if it does not exist. Bulk writes on unrelated classes do not read or lock this table. See [PostgreSQL locking privileges](https://www.postgresql.org/docs/current/sql-select.html#SQL-SELECT-DESCRIPTION).

## Retention search and explicit erase

Nothing expires or is erased automatically in the background: search reports, and erasure is an explicit call.

- **`FindExpiredAsync(asOf)` / `FindExpired(asOf)`** (read-only): computes calendar-clamped cut-offs (`today - effectivePeriod`: 31 March minus 1 month = 28/29 February; 29 February minus 1 year = 28 February) using the effective policy per company and purpose, compared as typed SQL parameters. Null `RetentionFrom` values never expire; purposes without a period appear in `PurposesWithoutPeriod`; erased subjects are excluded except for their retained fields; restricted subjects are marked (`IsRestricted == true`); fields on the same row are grouped by their purpose, retention date and subject path; `SubjectsWithNothingLeft` lists non-erased subjects with no non-null personal fields (including `ExportExclude = true` fields) or `[SpoGdpr]` file attachments left on the subject or its related rows.
  The compiler refuses a retention rule on a file property (`SPO0109`), so file properties never appear as expired items. `SubjectsWithNothingLeft` counts personal files when checking what is left.
- **`EraseExpiredAsync(items, reason, batchSize)` / `EraseExpired`**: processes items in batches. Each standalone batch takes and releases its tenant guard in its own transaction, so a restriction can take effect between batches. Inside a caller-owned transaction, the guard stays held until that transaction ends. Per item, executes one parameterized `UPDATE` setting the expired fields and their search hashes to `NULL`, incrementing `Version`, and stamping `ModifiedAt`/`ModifiedBy`, with both the report's `Version` and the re-evaluated cut-off in `WHERE`. Since `0.1.0-alpha.7`, the same statement also checks the report item's company for an owned row. An altered or obsolete company cannot select a different company's retention policy for the row. Rows changed concurrently or no longer qualifying are skipped (`SkippedChangedOrNoLongerExpired`), and restricted subjects are skipped unless overridden (`SkippedRestricted`). Each batch reads the guarded restrictions and verifies each item's current subject attribution inside its transaction. Writes one `SpoAuditKind.PrivacyRetentionErase` entry per erased row (reason only, no values). In company mode, since `0.1.0-alpha.7`, system privacy operations record the company of the affected owned row in the audit trail. **Never destroys any key.** A stale concurrent save with the old version fails with `SpoConcurrencyException`.
  The audit trail keeps the old values of the expired fields. Readers with decryption rights can read non-retained values until the person is erased or the entries are purged. Values marked `Retain = true` remain readable after erasure until the entries are purged.

## Error codes

| Code | Meaning |
|---|---|
| `SPO1421` | Personal-data helper called outside a full single-tenant system ObjectSpace |
| `SPO1470`–`SPO1473` | Activation-time field description / purpose consistency errors |
| `SPO1474` | Requested data subject does not exist in this tenant |
| `SPO1475` | Data-subject export exceeded `MaxRows` |
| `SPO1476` | Data-subject export called inside an existing transaction |
| `SPO1477`–`SPO1480` | Retention policy validation, duplicate key, missing backdate reason, company mode required |
| `SPO1481` | Write to a personal, non-retained field of an erased data subject (`SpoSubjectErasedException`) |
| `SPO1482` | Write touching a restricted data subject's set (`SpoSubjectRestrictedException`) |
| `SPO1483` | File content requested from the handle export |
| `SPO1484` | Readable file content exceeded `MaxFileBytes` |

See also [Personal-data fields](personal-data.md), [Audit trail](audit.md), and [Error codes](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/error-codes.md).

Source: `RetentionPolicyTests`, `SubjectSetTests`, `SubjectExportTests`, `SubjectEraseTests`, `SubjectRestrictionTests`, `RetentionTests` (conformance), `RetentionCutoffTests`, `RetentionPeriodTests`, `InventoryTests`, `SubjectExportJsonWriterTests` (unit), `ProtectionDiagnosticTests` (generators).
