# Personal-data and privacy fields

<!-- spo-feature: personal_data_fields -->
Available since `0.1.0-alpha.5`. Current pre-release: `0.1.0-alpha.10`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

Frelis SPO **supports** privacy requests: it can encrypt personal and confidential fields, keep a key per person, and make a person's data unreadable by destroying that key. It never claims that an application meets a law. The legal assessment, the retention periods and the decision to erase belong to whoever runs the application.

Everything below runs on the server (the data layer that holds the keys). A middle-tier client sees plain values the server decrypted for it and holds no key.

## Declaring fields

```csharp
[SpoEntity("d3f7f25a-6457-52a0-82c1-effe65f401f1"), SpoDataSubject]
public partial class Customer : SPOBaseObject
{
    [SpoField(2), SpoGdpr(Searchable = true, Normalize = SpoNormalize.TrimCaseFold)] public string Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); } = "";
}

public partial class Invoice : SPOBaseObject
{
    [SpoField(1), SpoAssociation("Customer-Invoices")] public Customer? Customer { get => field; set => SetPropertyValue(nameof(Customer), ref field, value); }  // the path to the person
    [SpoField(5), SpoGdpr(Retain = true)] public string CustomerName { get => field; set => SetPropertyValue(nameof(CustomerName), ref field, value); } = "";              // kept when the person is erased
    [SpoField(6), SpoGdpr] public string? DeliveryNote { get => field; set => SetPropertyValue(nameof(DeliveryNote), ref field, value); }                            // unreadable after erasure
    [SpoField(7), SpoPrivacy] public string? InternalNote { get => field; set => SetPropertyValue(nameof(InternalNote), ref field, value); }                         // confidential, not tied to a person
}
```

- **`[SpoDataSubject]`** marks the class whose objects are persons.
- **`[SpoGdpr]`** marks personal data. Its person is the object itself when its class is a data subject; otherwise the only path of at most three references that ends at a data-subject class. With several paths, `SubjectVia = "Customer"` names the first reference. A path that cannot be found is an error at build time (`SPO0118`, `SPO0119`) or, across assemblies, at activation (`SPO1312`).
- **`Retain = true`** keeps the value readable after the person is erased, for data the law requires on documents (a name on an invoice). It is encrypted under the tenant's retention key instead of the person's.
- **`[SpoPrivacy]`** marks confidential data that belongs to no person. It is encrypted under the tenant's privacy key and is not touched by erasing a person.
- **`SubjectRequired`** is a model setting, on by default: `UsePersonalData(o => o.SubjectRequired(false))`. With it on, saving a `[SpoGdpr]` value of an object that has no person is refused with `SPO1335`. With it off, a genuinely empty path uses the tenant's **unattributed key**, which no person's erasure destroys.
- Supported types: `string`, `int`, `long`, `decimal`, `double`, `bool`, `Guid`, `DateOnly`, `DateTime`, `DateTimeOffset`, enums and `byte[]`, nullable or not. Not on `Id`, a reference, a key property, a sequential number, a class of an inheritance hierarchy (`SPO1336`) or an unsupported type (generator errors `SPO0108` to `SPO0119`).

A row hidden by a read filter can still carry the stored reference to the subject. The save resolves ownership within its
own tenant and company scope. If it cannot resolve a non-null reference to an intermediate row within that scope, it fails
with `SPO1335`. When a save encrypts a personal field or file along a multi-hop path, it uses the current reference of
each stored intermediate row and holds it stable until that transaction ends. The same save shares the read of an
intermediate row across fields and files. This also applies when the audit trail records an old value after a clear or delete.
Saves of unrelated fields do not read or lock intermediate rows. If an update seals a value or file without checking a row
version, it checks that the holder's first reference still has the key it used. A concurrent change to that reference causes
`SPO1017`. A save that changes the reference itself seals for the new subject.

Changing a reference along the path also moves downstream personal values and files to their new subject. The move locks the
stored intermediate rows on the destination path before writing and uses the same resolved subject as the audit trail and any
value edited in the same save. A move of such values to an
erased subject fails with `SPO1481` and rolls back the reference change. A conflicting edit to a downstream value during the
move raises `SPO1017` and also rolls back the move. Already erased downstream values and files stay erased and require no
new key.

### Describing a field

A personal or confidential field can say what it is for. The description changes no behavior of its own; it feeds the inventory, the retention search and the export of the [personal-data requests](privacy-requests.md).

```csharp
[SpoField(2), SpoGdpr(Purpose = "Billing", Retention = "P10Y", RetentionFrom = nameof(InvoiceDate),
                      LegalBasis = SpoLegalBasis.LegalObligation, Retain = true)]
public string CustomerName { get => field; set => SetPropertyValue(nameof(CustomerName), ref field, value); } = "";

[SpoField(3), SpoGdpr(ExportExclude = true)] public string? DeliveryNote { get => field; set => SetPropertyValue(nameof(DeliveryNote), ref field, value); }   // left out of the person's export
[SpoField(4), SpoExportExclude] public string? InternalMemo { get => field; set => SetPropertyValue(nameof(InternalMemo), ref field, value); }                  // a plain field of a data-subject class
```

- **`Purpose`** is a stable identifier of letters, digits and single dots (at most 64 characters): the key retention policy rows will use. Two purposes that differ only by case, and one purpose with two retentions or legal bases, are refused (`SPO0176`, `SPO0177`; `SPO1470`, `SPO1471` at activation across assemblies).
- **`Retention`** is the default period when no policy row applies: `P<n>Y<n>M<n>D` or `P<n>W`, no time part, longer than zero. It needs a `Purpose`. `P1Y` and `P12M` are different values (`SpoRetentionPeriod` keeps the parts as written).
- **`RetentionFrom`** names the stored date field the period counts from (`nameof(...)`); without it the creation time `CreatedAt` counts, so a lite class must name one. The field is a `DateOnly`, `DateTime` or `DateTimeOffset` of the same class or a class above it and is not itself protected: an encrypted date cannot be compared in SQL. A null date never expires.
- **`LegalBasis`** and the purpose describe the processing for a record of processing; Frelis SPO does not judge whether the basis holds.
- **`ExportExclude`** leaves a field out of the export of its person. It is the application's responsibility to decide that this is lawful. A plain field of a data-subject class uses `[SpoExportExclude]`. A reusable base or `[SpoSecurityRelevant]` class can declare the same exclusion for derived data subjects. `[SpoPrivacy]` fields may carry `Purpose` and `Retention` only; they are never exported.
- **The inventory:** `definition.PersonalDataInventory()` (also on a built `SpoModel`) lists every protected field with its entity, kind, purpose, legal basis, default retention, retention source, retained flag, searchability, subject path, subject-required flag and export exclusion. Confidential fields are listed too, with `Kind` set. A field inherited from a `[SpoBaseClass]` class is listed once for each concrete class.
- The column is stored as bytes, whatever the C# type. Objects in memory hold the plain values.

## The key chain

```text
tenant root key        supplied by the application (not stored, unless it chooses the database option)
  └─ company key       one per company, when company mode is on
       ├─ purpose keys privacy, retention, unattributed, search
       └─ person keys  one per data subject
            └─ key per value   derived for one encryption, bound to tenant, company, entity, field and row
```

> [!WARNING]
> **A lost root key means lost data.** Frelis SPO does not keep a copy of a tenant's root key unless you choose the database option below. Without the root key nothing under it can be decrypted: not by you, not by us. Back the root key up where the database's backups are not kept, and test the restore.

- **Encryption** is AES-256-GCM through .NET's own cryptography; no package is used. A ciphertext moved to another row, field, company or tenant does not decrypt.
- **A key provider** gives the root key of a tenant. Two ship with Frelis SPO: `SpoTenantKeys.FromConfiguration` (from configuration, an environment variable or a secret store; for a single tenant and development) and `SpoTenantKeys.StoredInDatabase`. An application can implement `ISpoTenantKeyProvider` itself, for example over a customer's key service. A model with a protected field and no provider is an activation error (`SPO1333`); a provider that returns no key makes that tenant's protected fields unavailable (`SPO1330`) while other tenants keep working.
- **The database option** (`SpoTenantKeys.StoredInDatabase`) keeps each root in the table `spo_tenant_keys`. Without a server key from outside the database the root is stored as it is, so **a copy of the database reveals the tenant's data**; this only protects against a stolen column or a stolen data table. Frelis SPO logs a warning at every start in that case. With a 32-byte server key the roots are wrapped by it, and a copy of the database is useless without that key.
- **First keys.** `factory.CreateTenantKeysAsync(tenantId)` makes a tenant's root key and returns its 32 bytes. With the database option they are stored too; with any other provider you hand them to it. A tenant that has a root already is refused (`SPO1334`): a root is never replaced this way (see rotation below).
- **Backups.** Keys are stored wrapped in the same database as the data. A restored backup holds the destroyed keys again, so **erased data stays readable from an old backup while that backup and the root key exist**. Erasure is not applied to backups; decide how long you keep them.
- **What stays in memory.** Unwrapped keys are cached for a short time (5 minutes by default) and zeroed when dropped. Every call hands out copies that its caller zeroes. Plain values live in memory as ordinary .NET objects, strings included, which cannot be zeroed. Key bytes, plain values and ciphertext never appear in logs, traces, exceptions, events or `ToSqlString()`.

### Configuration

With the hosting package the section `Keys` of the layer chooses the provider ([Configuration](configuration.md#tenant-keys)); in code it is `UseTenantKeys(provider)` on the data layer.

## What can and cannot be queried

An encrypted value cannot be compared, sorted, grouped, summed, projected, used in `FindObject`, a bulk assignment or a `SpoFilter`: each of these is `SPO1013` naming the property. Nothing is evaluated in memory. Selecting the whole entity works, and so does a field the query does not mention.

A field with `Searchable = true` also has a hidden column `<column>__h`, `HMAC-SHA256(search key of the tenant, normalized value)`, behind the ciphertext. `==`, `!=` (also against `null`) and `in` find rows by it; `StartsWith`, `Contains`, an ordering or a range are still `SPO1013`. The plain constant is in no SQL text and no parameter. `Normalize` is `None`, `Trim` or `TrimCaseFold` (trim, Unicode normalization C, invariant upper case; no culture takes part, and the Turkish dotted and dotless i keep their own identity). A `[SpoIndex]` on a searchable field indexes its hash, so a unique index refuses a duplicate normalized value within a company.

**What someone with access to the database can still learn:**

- which rows of one tenant hold an **equal value** in a searchable field (their hashes are equal), though not the value; the same value of another tenant hashes differently;
- whether a value is **null or not null** (a null value is a null column);
- the **approximate length** of a text or `byte[]` value, to within 16 bytes (the plain form is padded to a multiple of 16);
- the type of every protected column, the number of rows, and when rows changed (the row stamps stay plain).

A hash cannot be recomputed without the tenant's root key, so guessing a value needs the key.

## Rotation and the key check

From audit level `Changes` on, audit entries pair a data-key rotation with its completion, including after a resume. [Key rotation audit](audit.md#key-rotation)

`factory.Keys` (`ISpoKeyMaintenance`) is system work: it needs a reason (200 characters at most), runs on a system ObjectSpace of one tenant (the layer must allow system ObjectSpaces, `SPO1131`) and is traced.

- **`RotateTenantRootAsync`** wraps the keys directly under the root again under a new root, in one transaction. The values are not touched. Afterwards only the new root opens the tenant. The same root again is refused (`SPO1420`).
- **`RotateDataKeysAsync(tenant, kind)`** (`Privacy`, `Retention`, `Unattributed`, `Person`) retires the active keys of a kind, makes new ones and moves the values to them in batches, each batch its own transaction with a compare-and-swap write, so a save that happens in between wins. A crash or a cancel loses nothing; call again with `ResumeOnly` to finish. The search key is never rotated.
- **`CheckKeysAsync`** counts keys per kind and state, the values under each, the rows still under a retired key and the key ids a value names that the table does not hold. It decrypts nothing. Destroy a retired key only when its count is zero.

Limits: rotating the root while another instance of the application saves for the same tenant can leave a key created under the old root; **rotate when the tenant is quiet** and read its data afterwards. A rotation reads every row of every table with a protected value.

## Destroying keys

From audit level `Changes` on, direct key destruction records an entry with the operation. [Key destruction audit](audit.md#key-destruction)

- **A subject:** `space.PersonalData.DestroySubjectKeyAsync(person, reason)` on a system ObjectSpace that is not limited to some companies (`SPO1421` otherwise). In one transaction every key of the person becomes a tombstone and the searchable hashes of the person's non-retained values are cleared. Afterwards those values read as erased (`null` or the type's default, with `IsErased(obj)` and `IsErased(obj, "Property")` true), a save never writes an erased value back, and a search by the erased value finds nothing. `Retain` fields and `[SpoPrivacy]` fields stay readable. The call is idempotent. Do not put personal data in the reason.
- **A tenant:** `factory.Keys.DestroyTenantKeysAsync(tenant, reason)` makes every key of the tenant a tombstone, so every protected value of the tenant reads as erased. Rows stay. Take the tenant out of use first: a later save would make new keys.
- The key caches of the data layer drop the keys at once. A transaction with snapshot isolation that was open before still reads the keys as they were, and may put them back into the cache until the next key check; other instances see a destruction within their key check interval (10 seconds by default).

## Exporting a data subject

`space.PersonalData.ExportSubjectAsync<T>(key, options, ct)` (and sync `ExportSubject<T>`) exports everything stored about one data subject in a single `RepeatableRead` snapshot transaction and serializes it as versioned UTF-8 JSON (`format: "frelis.spo.subject-export"`, `version: 1`) via `export.WriteJsonAsync(stream, ct)` / `export.WriteJson(stream)`.

- **Requires a full single-tenant system ObjectSpace** (`SPO1421` otherwise) and **its own transaction** (`SPO1476` if called inside `ExecuteInTransaction` or an application transaction). Missing subjects throw `SPO1474`; exceeding `MaxRows` (default 100 000) throws `SPO1475`.
- **What is exported:** the subject's own row (every stored non-confidential, non-excluded, granted field plus key; references as `{ type, key }`), related rows 1..3 hops away with their personal fields (including `Retain = true`), many-to-many link rows, and incoming non-subject references (type, key, and reference name only). Soft-deleted rows are included; global filters are bypassed; tenant and company boundaries always apply; tenant and company ids never appear in the JSON.
- **What is never exported:** `[SpoPrivacy]` confidential fields, `[SpoExportExclude]` / `ExportExclude = true` fields, fields denied for `Read` by `ISpoFieldAccess` (export asks `ISpoFieldAccess` with the system context and never selects denied columns), and **unattributed values** (when `SubjectRequired` is off, values under the unattributed key belong to no person and are never exported).
- **Erased subjects:** when the subject's personal keys are destroyed, the export reports `state.value = "erased"` and includes only retained fields, keys and references.
- **Files and read history:** both export forms include file metadata. Use the `ExportSubjectAsync` overload with a destination stream and `IncludeFiles` to add the contents of readable files (up to `MaxFileBytes`, 256 MiB by default); `IncludeReads` adds the person's read audit history, up to `MaxRows` entries. Experimental.

## File content

- A file property carrying `[SpoGdpr]` or `[SpoPrivacy]` encrypts the file's name and content under the key of the
  owning class's data subject or protection purpose. The media type, size and hash remain plain.
- Subject export can include authorized names and content. Subject erasure makes the affected names and content
  unreadable and refuses new protected writes for that subject. See [Encrypted content](files.md#encrypted-content).

The cipher is AES-256-GCM in chunks of 1 MiB, each bound to its file, its position and a last-chunk flag, so a chunk moved,
repeated, dropped or taken from another file, a changed header and a cut-off file fail with `SPO1316`. The format is in
[Audit and personal data](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/architecture/audit-and-personal-data.md).

## Limits

These are known and deliberate. Plan around them.

- **No rehash on a changed `Searchable` or `Normalize`.** Turning `Searchable` on for a field with rows, or changing its `Normalize`, leaves hashes missing or wrong; the migration cannot read the values. Rewrite the values (read, assign, save) to fill them.
- **One hash for one value in a tenant.** The same value in two fields of one tenant has one hash.
- **Rotation races.** Rotating a root while another instance saves for that tenant can create a key under the old root: rotate when the tenant is quiet.
- **A save already running during an erasure** that took the person's key from its cache before the erasure committed can still write one value and hash under the destroyed key. Erase when no save of that person runs and check the person's rows afterwards.
- **A row that moves to another person takes its data along.** When a reference on the path to the person changes, the first one or one in between, the save encrypts the personal values of the rows behind it again under the new person's key: also values the caller may not read, delayed values that are not loaded, and the content and names of files. Retained and confidential data keep their key. A value that is already erased stays erased. The audit entry of the save keeps the old value under the former person's key (see [Audit trail](audit.md#field-treatments)). Moving large files makes that save as slow as writing them again.
- **The database-option root remains.** `DestroyTenantKeysAsync` leaves the stored root of the database option in place; it opens nothing any more, but it is still a copy of a secret.
- **Server only.** `factory.Keys` and `space.PersonalData` exist on the server's factory and ObjectSpace. On a middle-tier client `factory.Keys` throws `NotSupportedException`. The `space.PersonalData` accessor is present, but its operations refuse the remote ObjectSpace (`SPO1216`). A client never holds a key. `IsErased` is always false on a client in this build.
- **No queries on encrypted values** except the exact match of a searchable field; streaming (`AsEnumerable`) of a class with a protected field and a projection of a protected member are refused.
- **A class of an inheritance hierarchy cannot have a protected field** (`SPO1336`).
- **Backups and logs** you keep outside the database are yours: erasure does not reach them.
- **Request workflows and audit trail:** see [Personal-data requests](privacy-requests.md) for retention policies, subject export, final erasure, processing restriction, and retention search/erase, and [Audit trail](audit.md) for the tamper-evident audit log.
- **Files** use these keys for the names and content of file properties marked `[SpoGdpr]` or `[SpoPrivacy]`. Data-key rotation
  re-encrypts both, and `CheckKeysAsync` reports both. See [Files and images](files.md#encrypted-content).

## Error codes

| Code | Meaning |
|---|---|
| `SPO0108`–`SPO0119` | Declaration errors at build time |
| `SPO1013` | A query that would need the plain value of an encrypted field |
| `SPO1312` | A path to the data subject that does not resolve at activation |
| `SPO1316` | Stored bytes that cannot be decrypted (damaged, moved, foreign, cut off) |
| `SPO1317` | A text value that is not valid Unicode |
| `SPO1330`, `SPO1331` | Root key unavailable; root key does not open the tenant's keys |
| `SPO1332` | A value names a key the tenant does not hold (never read as erased) |
| `SPO1333`, `SPO1334` | No key provider for a model with protected fields; the tenant has keys already |
| `SPO1335` | A personal value without a data subject |
| `SPO1336` | A protected field in an inheritance hierarchy |
| `SPO1420` | Root rotation with the root the tenant already has |
| `SPO1421` | Personal-data operation on a space that is not a full single-tenant system ObjectSpace |
| `SPO1422` | The content of a protected file whose key was destroyed |
| `SPO1474` | Requested data subject does not exist in this tenant |
| `SPO1475` | Data-subject export exceeded `MaxRows` |
| `SPO1476` | Data-subject export called inside an existing transaction |
| `SPO1477`–`SPO1480` | Retention policy validation, duplicate key, backdate reason required, company mode required |
| `SPO1481` | Write to a personal, non-retained field of an erased data subject |
| `SPO1482` | Write touching a restricted data subject's set |

The full list is [Error codes](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/error-codes.md).

Source: `ProtectedFieldTests`, `SearchableFieldTests`, `KeyRotationTests`, `KeyDestructionTests`, `KeyProviderTests` (conformance), `ContentCipherStreamTests`, `ValueCodecTests`, `ProtectionRuntimeTests` (unit), `ProtectionDiagnosticTests` (generators).
