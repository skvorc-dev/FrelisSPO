# Audit and personal data

**Status: specified** for the 10.0 target. Built today: created and modified times (Available) and the `CreatedBy`,
`ModifiedBy`, `DeletedBy` stamps (built, not declared; the manifest keeps `audit_basics` planned), and the encryption of
personal and privacy fields (step F16, `personal_data_fields` tested, in no tagged build yet). The audit trail and the
request helpers are planned (steps F15, F17).

Three features that depend on each other: the audit trail records what happened, encryption protects personal and
confidential values (in the rows and in the trail), and the request helpers act per person. Sources: D-92, D-93, D-94,
D-102, D-143, D-144, step files P1-F15, P1-F16,
P1-F17.

Frelis SPO supports personal-data requests. It never claims that an application meets a law; the legal assessment is
the operator's.

## Audit trail — Planned (step F15, D-92)

| Level | Records | Where |
|---|---|---|
| Basic | Created, modified and deleted at and by | On the row; the floor, always on for `SPOObject<TKey>` |
| Changes | One entry per saved object | Audit tables |
| Values | Plus old and new values per changed field | Audit tables |
| Security | Plus denied attempts and lock timeouts | Audit tables |
| Reads | Plus who read what | Audit tables |

`UseAudit(level)` sets the model's level; `[SpoAudit]` per class wins, never below Basic. No call means Basic, and a
model where every class resolves to Basic has no audit tables and pays nothing.

- **In the save's transaction.** Entries are written on the server after the entity statements and before `COMMIT`
  ([commit pipeline](commit-pipeline.md)): a rollback leaves no entry and a commit never succeeds without its entries.
- **Append-only.** There is no call that updates or deletes an entry, except the audited purge.
- **Safe against renames.** Entities and fields are referenced by entity id and field number, with their names at the
  time next to them.
- **Field treatments.** `[SpoAuditExclude]` stores nothing; `[SpoAuditMask]` stores the value encrypted with a mask
  text; personal and confidential fields are stored encrypted and shown blanked; large values are recorded as size and
  a keyed hash.
- **Tamper-evident.** Each entry has a hash; a keyed seal chain covers ranges of entries; `Verify` checks them. Seals
  need a key provider unless the model says `NoSeals()`. The docs state the threat model: what this protects against
  and what it does not.
- **Read audit fails closed.** At level Reads, a read whose audit row cannot be written fails by default.
- **Reading the log.** `space.Audit` reads, decrypts and purges; before users and roles exist (step F14) only a system
  ObjectSpace may. `GetStateAt` and `Revert` rebuild and undo from the log (first scope).
- **Coverage.** Link changes, aggregated children, work on behalf of another user, migrations, level changes, system
  work, key and number administration, and custom entries written by application code (card P1.F15.15).
- Audit tables are system tables in the Frelis SPO-owned migration stream. Audit in a separate store is after v1
  (D-99).

## Personal-data and privacy fields — Tested (step F16, D-93)

`[SpoGdpr]` marks personal data, `[SpoPrivacy]` confidential data, `[SpoDataSubject]` the class that is the person.

**Built (step F16, cards P1.F16.1 to P1.F16.7):** the three attributes, their metadata and generator errors
(`SPO0108`–`SPO0119`), and the path to the data subject (the object itself, or the only path of at most three
references; `SubjectVia` picks among several). The build records a path it can see in full; activation resolves every
path against the whole model, across assemblies (`SPO1312`). A protected value is **encrypted at the commit and
opened after the read** (see [Read and write path](#read-and-write-path)); a `Searchable` field also has a keyed
hash that an equality finds (see [Searchable fields](#searchable-fields)). Keys can be rotated and
checked (see [Key rotation and key check](#key-rotation-and-key-check)) and destroyed per person or per tenant (see
[Destroying keys](#destroying-keys)). The chunked cipher for file content is built; file properties and stores come with
step F5d. `personal_data_fields` is `tested` in `features.json`, in no tagged build yet. The user-facing page with all
limits is [Personal-data fields](https://github.com/skvorc-dev/FrelisSPO/blob/main/site/personal-data.md). The erase,
export and restrict workflows with their audit entries are step F17.
**Built so far (cards P1.F16.1 to P1.F16.5):** the three attributes, their metadata and generator errors
(`SPO0108`–`SPO0119`), and the path to the data subject (the object itself, or the only path of at most three
references; `SubjectVia` picks among several). The build records a path it can see in full; activation resolves every
path against the whole model, across assemblies (`SPO1312`). A protected value is now **encrypted at the commit and
opened after the read** (card P1.F16.4, see [Read and write path](#read-and-write-path)); a `Searchable` field also has a keyed
hash that an equality finds (card P1.F16.5, see [Searchable fields](#searchable-fields)). Rotation of
keys, erasure workflows, file content and the feature manifest follow; `personal_data_fields` stays `planned` until they
are done.

**Internal code** (cards P1.F16.2a, P1.F16.3a and P1.F16.3c): the value codec, and the key table with its store and its
chain. Their formats are under [Stored formats](#stored-formats).

- **Encryption on the server only,** AES-256-GCM with .NET's own cryptography and no package (D-102).
- **A key per value,** derived for one use and bound to tenant, company, entity, field and row: a ciphertext moved to
  another row, field, company or tenant fails to decrypt.
- **A key chain** from a root key per tenant that the application supplies through a key provider, to company and
  purpose keys, to a key per person, to the key per value. Wrapped keys live in the same database as the data. Keys
  rotate. **A lost root key means lost data.**
- **Erasure by key.** Each person has their own key; erasing the person destroys it. Erased fields read as empty with
  a flag, and a save never overwrites them by accident. Fields the law requires on documents (`Retain = true`) stay
  readable.
- **Searchable fields.** `Searchable = true` adds a per-tenant keyed-hash column for exact matches
  ([details](#searchable-fields)). Any other query on an encrypted field is `SPO1013`, never client-side evaluation.
- **Fail closed.** An encrypted field without a registered key provider is an activation error; an unavailable key
  throws for that tenant's encrypted fields while other tenants keep working.
- **Nothing leaks.** Key material, plaintext and ciphertext never appear in logs, traces, exceptions, events or
  `ToSqlString()`.
- **File content** is encrypted in chunks under the same keys (card P1.F16.2b, [format](#encrypted-file-content-card-p1f162b)). The stream cipher exists; wiring it into file properties comes with the file steps (F5d), which do not exist yet.

### Read and write path

*Card P1.F16.4.* A class with a protected field is read and written on the boxed way (never through the generated typed
row code), so every value passes one step on each side. Objects keep plain values in memory.

- **Write.** In front of the first statement of a commit the values it will write are encrypted: the changed ones, and
  the ones whose key or bound data changed with the data subject (the first reference of the path changed). The key is
  the person's for `[SpoGdpr]`, the retention key for `Retain = true`, the privacy key for `[SpoPrivacy]`, and the
  unattributed key when `SubjectRequired` is off and there is no person. Without a person and with `SubjectRequired`
  on, the save fails with `SPO1335` before any statement. Keys are made in the commit's transaction on first need and
  reach the shared cache only when that transaction commits; a rollback (also of a block or an inner block) leaves
  none.
- **Read.** The rows a statement returns are opened before the objects take their values. A field the context may not
  read is not selected and is never decrypted. A value that does not open (moved to another row, field, company or
  tenant, or damaged) is `SPO1316`; a key id the tenant does not hold is `SPO1332`, never "erased".
- **Erased.** A value whose key is destroyed reads as null, or as the type's default for a value type, and
  `IsErased(obj)` / `IsErased(obj, propertyName)` tell it. A save never writes an erased value back: only a changed one
  is written, under a new key. (Destroying a key is storage-level in this card; the erasure workflows are step F17.)
- **Queries.** A protected field in `Where`, `OrderBy`, `GroupBy`, an aggregate, a projection, `FindObject`, a bulk
  assignment, a `SpoFilter` or a text sort is `SPO1013` naming the property. Nothing is evaluated in memory. Selecting
  the whole entity is fine. Streaming (`AsEnumerable`) of such a class is refused: the key lookup needs the connection
  the stream holds.
- **Not covered yet.** A class of an inheritance hierarchy cannot have a protected field (`SPO1336`). A reference
  further up a path of several references (not the first) that changes does not re-encrypt the value.

### Searchable fields

*Card P1.F16.5.* `[SpoGdpr(Searchable = true)]` and `[SpoPrivacy(Searchable = true)]` keep, next to the ciphertext, a hidden
column `<column>__h` of 32 bytes: `HMAC-SHA256(search key of the tenant, normalized value)`.

- **What matches.** Two values match when their normalized bytes are equal, and only then. `SpoNormalize.None` takes the
  value as it is; `Trim` removes surrounding white space (`char.IsWhiteSpace`); `TrimCaseFold` trims, applies Unicode
  normalization form C, then `ToUpperInvariant`. No culture takes part, on the machine of the writer or the reader. This
  is invariant upper case, not full case folding: the sharp s stays as it is, and the Turkish dotted and dotless i keep their own
  identity (a plain `i` becomes `I`, and neither `İ` nor `ı` matches it). A number, a date, a Guid or an enum matches by value; a
  decimal without regard to its scale (1.5 and 1.50), a `DateTimeOffset` by moment.
- **Queries.** `==` and `!=` in LINQ (also `x.Field == null`), and `==`, `!=` and `in` in a `SpoFilter`, compare the hash column with a
  binary parameter; the plain constant is in no command text and no parameter. `StartsWith`, `Contains`, an ordering,
  a range, `OrderBy`, `GroupBy`, an aggregate and a projection of the field stay `SPO1013`. A search runs on the server's
  ObjectSpace only (a remote ObjectSpace refuses it) and is translated on every call, not cached, since the hash depends on a key.
  The tenant's search key is read for it (and cached for a short time); a search never makes a key, so a tenant that never
  wrote a searchable value matches nothing.
- **Index.** A `[SpoIndex]` on a searchable field indexes its hash column, behind the tenant and the company, so a unique index
  refuses a duplicate normalized value within a company and allows it in another. Several null values are allowed.
- **What the database sees.** Everyone with access to the database sees which rows of a tenant hold an equal value (equal hashes
  of one tenant), though not the value. Another tenant's hash of the same value differs (the key differs). The same value in two
  fields of one tenant has one hash. A hash cannot be recomputed without the tenant's root key, so a guess needs the key.
- **Existing rows.** Turning `Searchable` on for a field that has rows, or changing its `Normalize`, adds or leaves hashes that
  do not match the stored values: the migration does not rehash (it cannot read the values). Rows written before have no hash, so an
  equality does not find them; rewrite their values (read, assign, save) to fill it. A rehash step is not built.
- **Server only, synchronous key read.** The hash of a query constant is made while the query is translated, which is synchronous:
  the tenant's search key is read from the key table or the key provider on the calling thread, at most once per cache interval.
- **Not offered.** Partial-match search on encrypted data; rotating the search key (every hash would need its plain value, which
  nothing holds). Hashes are cleared when a person is erased (see [Destroying keys](#destroying-keys)).

### Key rotation and key check

`factory.Keys` (`ISpoKeyMaintenance`, card P1.F16.3b) rotates a tenant's keys and checks which keys its values use. Every call is **system
work**: it needs a reason (200 characters at most), runs on a system ObjectSpace of that one tenant (the layer must allow system
ObjectSpaces, `SPO1131`), and reports through the model's trace like any other work. A per-batch hook for the audit step exists in the code
(`KeyRotationBatchWritten`); nothing listens yet.

- **Root rotation** (`RotateTenantRootAsync`). The keys that hang directly under the root are unwrapped with the current root (asked of the
  provider) and wrapped again under the new one, in **one transaction**; the tenant's `keys_version` is raised in the same transaction. A
  crash leaves the old wraps or the new ones, never a mix. The values are not touched, so the call is fast. A key wrapped under another key
  (a purpose or person key under its company key) keeps its wrap: only its parent's changes. With `SpoTenantKeys.StoredInDatabase` the new root
  replaces the stored one in the same transaction. After the commit **only the new root opens the tenant** (`SpoTenantKeyMismatchException`
  for the old one). The order for an external provider: store the new root where the provider reads it, then call (the call still asks for the
  current one), then switch the provider. A first save by another instance in the same moments, under a root that instance had cached, is the
  one hazard left: rotate when the tenant is quiet, and read the tenant's data afterwards. The same root again is refused (`SPO1420`).
- **Data-key rotation** (`RotateDataKeysAsync(tenant, kind)`, kind `Privacy`, `Retention`, `Unattributed` or `Person`). The active keys of the
  kind are retired and replaced by new ones (in one transaction); then every row of every table with a protected value is read in batches by key,
  each value under a retired key is opened and sealed again under the replacement (same bound data), and written with a **compare-and-swap**
  (`UPDATE ... SET col = @new WHERE <key> AND col = @old`). Zero rows changed means a save changed the value meanwhile: the saved value wins and the
  row is read again. No version or modified stamp moves, since the plain value did not change. Each batch is its own transaction, retired keys stay
  readable, so a crash or cancellation loses nothing; call again with `ResumeOnly` to finish (`MaxBatches` limits a call to a maintenance window).
  A value whose key is destroyed is counted as erased and left alone; a value that does not authenticate is counted as not moved. New saves of the
  instance use the new keys at once, other instances after their check interval (see below). The search key is never rotated: every hash would
  need the plain value of every row.
- **Key check** (`CheckKeysAsync`). Counts, per kind, the active, retired and destroyed keys, the values under each, the rows that still have a
  value under a retired key, and the key ids that values name and the key table does not hold. It reads the key id in each value's header and
  decrypts nothing. Destroy a retired key only when its values are zero, **and only after the check interval has passed since the rotation**.
- **Cost and memory.** A rotation or a check reads every row of every table with a protected value. Plain values pass through memory as .NET
  objects (strings cannot be zeroed); key bytes are zeroed.

### Destroying keys

- **A subject** (`space.PersonalData.DestroySubjectKeyAsync(subject, reason)`, card P1.F16.6). On a **system ObjectSpace** that is not limited to
  some companies (`SPO1421` otherwise), in one transaction: every key of the person (the active one and the retired ones a rotation left) becomes a
  tombstone, and the searchable hashes of the person's non-retained personal values are set to NULL, with one statement per table on the person's
  path (the person's own row, and every table that reaches the person through its references, soft-deleted rows included). The tombstone keeps the
  time and the reason and no key bytes; the owner of a person's tombstone is overwritten with the key id, since the row key of the person can be
  personal data. Do not put personal data in the reason. `Retain` fields stay readable and keep their hash; `[SpoPrivacy]` fields are untouched.
  The call is idempotent. A value written for the person afterwards gets a new key. Other instances see the erasure within their key check interval.
- **A tenant** (`factory.Keys.DestroyTenantKeysAsync(tenant, reason)`). Every key row of the tenant becomes a tombstone, retention keys and the
  search key included, so every protected value of the tenant reads as erased and a search by hash finds nothing. Rows and foreign keys stay. The root
  key (the application's, or the stored one of the database option) is not touched; it opens nothing any more. A later save of that tenant would make
  new keys, so take the tenant out of use first.
- **Limits.** A save that is running while the erasure commits, and got the person's key from a cache before it, can still write one value under the
  destroyed key and a fresh hash; erase a person when no save of that person runs, and check the person's rows afterwards. The path to a person is read when a value
  is written: if a reference in the middle of a path of more than one hop is changed to another person, the value is not sealed again until it
  is written. A restored backup holds the keys again; erasure is not applied to backups. Searchable hashes of a person that were cleared are not
  rebuilt.
  nothing holds). Clearing hashes when a person is erased comes with card P1.F16.6.

## Stored formats

Version 1. This section is the one description of what is stored; the code and its test vectors follow it, and a change
to anything here is a new version. Ids are 16 bytes in RFC 9562 (big-endian) order and integers are big-endian.

### An encrypted value (card P1.F16.2a)

| Part | Content |
|---|---|
| Column | `version (1) \| key id (16) \| salt (32) \| nonce (12) \| ciphertext \| tag (16)` |
| Key of the value | `HKDF-SHA256(person or purpose key, salt, info = bound data)`, 32 bytes, for one AES-256-GCM encryption with a random salt and nonce |
| Bound data (associated data) | `version (1) \| tenant id (16) \| company id (16) \| declaring entity id (16) \| field number (4) \| row key` |
| Row key | The rest of the bound data: UTF-8 text built from the typed key (a `Guid` as 32 lowercase hex digits with hyphens, an integer in invariant digits, a string as it is), whatever the provider stores |

The tenant and the company are the empty id when their mode is off. The header is not part of the associated data: a
changed salt or nonce fails the tag, and the header's key id has to be the id of the key used. A value that does not
authenticate is `SPO1316`.

Plain value, by the property's type (it carries no type or version of its own):

| Type | Bytes |
|---|---|
| `bool` | 1: 0 or 1 |
| `int`, `long`, the underlying value of an enum | The width of the type |
| `double` | Its 8 bits as an integer |
| `decimal` | The four 32-bit parts of `decimal.GetBits`, in that order, so the scale is kept |
| `Guid` | 16 |
| `DateOnly` | The day number, 4 |
| `DateTime` | The ticks of a UTC value, 8 |
| `DateTimeOffset` | The ticks of its clock time, 8, then the offset in minutes, 2 |
| `string` (UTF-8), `byte[]` | A 4-byte length, the bytes, and zero bytes up to a multiple of 16 |

### Encrypted file content (card P1.F16.2b)

| Part | Content |
|---|---|
| Stream | `header (61) \| chunk \| chunk \| …`; at least one chunk |
| Header (plain) | `version (1) \| key id (16) \| salt (32) \| nonce prefix (8) \| chunk size (4)` |
| Chunk | `ciphertext \| tag (16)`. Every chunk but the last holds exactly the chunk size in plain bytes (1 MiB; a reader accepts 1 KiB up to its own limit, 1 MiB by default); the last holds 0 to the chunk size, and 0 only in an empty file, so a content has exactly one encoding |
| Content key | `HKDF-SHA256(person or privacy key, salt, info = "spo-content-v1" \| tenant id (16) \| company id (16) \| file id (16))`, 32 bytes, one per file |
| Nonce of chunk *i* | `nonce prefix (8) \| i (4)`, *i* counting from 0 |
| Associated data of chunk *i* | `header (61) \| i (4) \| last-chunk flag (1: 0 or 1)` |

A chunk's plain bytes are released only after its tag verified. A changed header field, a chunk moved, repeated or dropped,
a chunk of another file or of another write of the same file, a file cut off at a chunk boundary (the chunk now last was
written as a middle one), a header with no chunk and bytes after the last chunk all fail with `SPO1316`, without telling the
reasons apart. A chunk is checked when it is reached, so **content is complete only when a read reached its end without an
exception**. A writer finishes a file only on an explicit completion call: one disposed without it leaves a file that cannot
be read. The format does not detect that an older, complete version of the same file is put back; that is the job of the
integrity values of the file row (size and SHA-256 of the plain content, step F5d). The file name is a protected field and
goes through the value codec. A destroyed key makes opening the content `SPO1422`.

### A searchable field's hash (card P1.F16.5)

| Part | Content |
|---|---|
| Column | `<column>__h`, a nullable binary column of 32 bytes behind every other column of the table; null when the value is null |
| Hash | `HMAC-SHA256(search key, input)`; the search key is the tenant's key of kind 5, a purpose key under the tenant root |
| Input, text | The text after normalization (see [Searchable fields](#searchable-fields)) as strict UTF-8, with no length prefix |
| Input, other types | The plain form of the type (above), except: a `decimal` without trailing zeros, a `DateTimeOffset` as the UTC moment in the `DateTime` form, a `double` with negative zero as zero |
| Migration number | The hash column is identified in a migration snapshot by the number of its field plus 2 000 000 |

### A wrapped key (card P1.F16.3a)

| Part | Content |
|---|---|
| Bytes | `version (1) \| nonce (12) \| encrypted key (32) \| tag (16)`, AES-256-GCM under the parent key with a random nonce |
| Associated data | `version (1) \| tenant id (16) \| key id (16) \| parent key id (16) \| kind (1) \| owner` |
| Parent key id | The empty id for a key under the tenant root |
| Kind | 1 company, 2 privacy, 3 retention, 4 unattributed, 5 search, 6 person |
| Owner | The rest of the associated data, UTF-8: empty for a purpose key of the tenant; the company id as text for a company key and a purpose key of a company; for a person key the subject's entity id, a colon and the row key text as above |

A key is 32 random bytes. The table `spo_keys` (application table prefix, stream `frankenspo-keys`) holds per tenant
the key id (a version-7 `Guid`), kind, owner, parent key id, wrapped bytes, state (1 active, 2 retired, 3 destroyed),
creation time and, for a destroyed key, its time and reason; the wrapped bytes of a destroyed key are removed. A unique
index allows one active key per tenant, owner and kind. The tenant is an ordinary column of the table (the empty id
without tenant mode) that every statement names. A company key hangs under the tenant root; purpose keys and person keys
of a company hang under the company key, all others under the root. The root key is not in the table.

### A tenant's root key and key version (card P1.F16.3c)

| Part | Content |
|---|---|
| Table | `spo_tenant_keys` (application table prefix, stream `frankenspo-tenant-keys`), one row per tenant (the empty id without tenant mode): tenant id, `root_form`, `root_key`, `keys_version`, creation time |
| `root_form` | 0 no root stored (the provider is elsewhere; the row only counts versions), 1 the root as it is, 2 the root wrapped under a server key |
| Wrapped root | The same layout as a wrapped key, under the 32-byte server key; associated data as for a key with the empty key id, the empty parent id, kind 0 and the owner `root` |
| `keys_version` | Raised in the transaction of every change that makes a cached key wrong (destroying a key); other instances compare it at most once per interval |

The root key is the application's: `ISpoTenantKeyProvider` gives it, from configuration
(`SpoTenantKeys.FromConfiguration`, for single-tenant applications and development), from the database
(`SpoTenantKeys.StoredInDatabase`) or from the application's own code. **With the database option and no server key the
root is stored as it is, so a copy of the database reveals the data; a warning (`SpoTraceEvent.TenantKeysUnprotected`)
is logged at every start.** With a server key a copy of the database is useless without it.

**First use of a tenant.** The chain asks the provider for the root, then unwraps one stored key that hangs under the
root: the stored keys are the check values. A root that does not open it is `SPO1331`; a provider that fails or returns
nothing is `SPO1330`; both for that tenant only. A tenant with no key yet has nothing to check, so the root is trusted
until its first key exists. The first root of a tenant is made by the explicit call `factory.CreateTenantKeysAsync(tenant)`,
which returns it once; Frelis SPO never makes a root on a first save, and never replaces one (`SPO1334`).

**Cache.** Unwrapped keys stay in memory for a short time (5 minutes by default, `UseTenantKeys(..., cacheTime)`). On a
cache hit the tenant's `keys_version` is read at most once per interval (10 seconds by default), so a key destroyed through
another instance is dropped there within that interval; the destroying instance drops it at once. Key bytes are zeroed
when they leave the cache. A key made inside a transaction is held until it commits, so a rolled-back save never leaves
the cache pointing at a key that no row has. Zeroing covers the cache's own arrays: a plain value in a tracked object,
and copies the runtime made before Frelis SPO got the bytes, stay in memory until they are released. A value that names a
key the table does not hold is `SPO1332`, never "erased".

## Request helpers — In progress (step F17, D-94)

A system ObjectSpace, created with a reason, offers per person through `PersonalData`:

| Helper | Does |
|---|---|
| Export (cards P1.F17.3a, P1.F17.3b) | Everything stored about the person as one consistent snapshot (`RepeatableRead`), in a versioned JSON v1 form (`format: "frelis.spo.subject-export"`, `version: 1`): the person's own row (every stored non-confidential, non-excluded, granted field plus key; references as `{ type, key }`), related rows 1..3 hops away with their personal fields (retained included), many-to-many link rows, and incoming non-subject references. Files and read history arrive in `P1.F17.3c` once F5d and F15 land on `main`. |
| Erase | Destroys the person's key. Rows are kept. It is final: a returning person is a new row |
| Restrict and lift | The person's data stays readable and cannot be changed; enforced by a built-in rule in the commit |
| Inventory (card P1.F17.1) | The model's personal-data fields with purpose, retention and legal basis from `[SpoGdpr(Purpose, Retention, LegalBasis)]` |
| Retention search | Reports data past its retention, from policy rows per company. It only reports; erasing expired data is an explicit call and never destroys a person's key |

### Subject export guarantees and limits (cards P1.F17.3a, P1.F17.3b)

- **One snapshot transaction.** `ExportSubjectAsync<T>` / `ExportSubject<T>` opens its own `RepeatableRead` transaction (`SPO1476` if called inside an existing transaction) and reads rows and key records directly from that snapshot without consulting the key cache for key state or touching the identity map.
- **Scope and field access.** Global filters and soft delete are bypassed (deleted rows still belong to the person), while tenant and company scope always apply (`SPO1421` outside a full single-tenant system ObjectSpace). Export is the one system-space operation that asks `ISpoFieldAccess` with the system context: columns denied for `Read` are never selected, alongside `[SpoPrivacy]` and export-excluded fields. No tenant or company ids appear in the JSON output.
- **Unattributed values are never exported.** When `SubjectRequired` is off, values encrypted under the tenant's unattributed key belong to no data subject and are never included in any person's export. Values encrypted under another person's live key (for example when a middle reference on a 2+-hop path was reassigned without rewriting the leaf row) are likewise omitted.
- **Erased subjects.** When all personal keys of the subject are destroyed, the export writes `state.value = "erased"` (with `state.at`) and includes only retained fields, keys and references.
- **Canonical JSON v1.** Streamed via `Utf8JsonWriter` (indented UTF-8 without BOM, periodic 16 KB flush, no reflection) with deterministic ordering (subject row first, then related rows by type CLR name and key; fields by field number; links by association and keys; references by type, via and key) and invariant value formats.

Nothing happens on its own: no background erasure and no automatic key destruction. Every action writes its audit
entry, with its reason, in the same transaction as its change.

## How the three fit

```mermaid
flowchart LR
    f["[SpoGdpr] / [SpoPrivacy] field"] --> enc["Encrypted in the row (F16)"]
    f --> log["Encrypted in the audit entry (F15)"]
    key["Person's key"] --> enc
    key --> log
    erase["Erase request (F17)"] -->|"destroys"| key
    erase --> entry["Audit entry with reason (F15)"]
```

Erasing a person makes that person's protected values unreadable in the rows and in the log alike. Identifiers in the
log (actor, row keys, reasons) stay readable on purpose.

## Key providers

Step F16 builds the key-provider interface (`ISpoTenantKeyProvider`) and two built-in providers: a root key from
configuration, and a root key stored in the database, wrapped by a server key when one is configured. D-93 and D-102
also name cloud key services as providers built as Frelis SPO's own HTTP clients. The step file has no card for them,
so they are not part of the planned 10.0 work described here.

## Not offered

Consent management; redaction of documents or images; background erasure; any statement of legal compliance.
