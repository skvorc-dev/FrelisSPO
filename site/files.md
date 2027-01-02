# Files and images

<!-- spo-feature: files_images -->
Available since `0.1.0-alpha.5`. Current pre-release: `0.1.0-alpha.11`.

> **Experimental.** The API may still change before the first preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

An object owns files and images through ordinary properties of the types `SpoFile` and `SpoImage`, or of classes derived from
them. A model has them only when it calls `UseFileStorage<TStore>`, where `TStore` is the application's enum of places content
is kept in.

`SpoFileBase.Sha256` exposes the byte array owned by the tracked file. Treat it as read-only. Copy it with
`ToArray()` before changing any bytes. Editing the returned array in place bypasses property change tracking.

## Privacy: read this first

- A file property marked `[SpoGdpr]` or `[SpoPrivacy]` encrypts the file content and name. The media type, size, hash and
  image dimensions are stored as ordinary metadata.
- Subject export includes file metadata. Set `IncludeFiles` on the streamed export to also include authorized content within
  `MaxFileBytes`. A subject's erasure destroys their key and withholds their protected file names and bytes. A commit that
  adds a protected file for an erased subject is refused with `SPO1481`.

### Encrypted content

```csharp
[SpoEntity("8b6a7ead-48c4-5623-ada4-c65cadd49bc7"), SpoDataSubject]
public partial class Employee : SPOBaseObject
{
    private SpoImage? passport;
    private SpoFile? contract;

    [SpoField(4), SpoAssociation("Employee-Passport"), SpoGdpr]
    public SpoImage? Passport { get => passport; set => SetPropertyValue(nameof(Passport), ref passport, value); }  // the employee's key

    [SpoField(5), SpoAssociation("Employee-Contract"), SpoPrivacy]
    public SpoFile? Contract { get => contract; set => SetPropertyValue(nameof(Contract), ref contract, value); } // the privacy key
}
```

- The content is encrypted with the key a protected field of the owning class would use: the key of the owner's data subject for
  `[SpoGdpr]` (the owner itself, or the end of its one path of references; `SubjectVia` picks one of several), the retention key for
  `[SpoGdpr(Retain = true)]`, the privacy key for `[SpoPrivacy]`, and the unattributed key when the owner has no subject and
  `SubjectRequired` is off (with it on, which is the default, such a commit fails with `SPO1335`). It needs a tenant key provider like
  every protected field (`SPO1333`).
- The cipher is AES-256-GCM in chunks of 1 MiB, the content key derived per file and bound to the tenant, the file's company and the
  file's id. A chunk that was changed, moved, dropped, repeated or taken from another file, a changed header, a cut-off or extended
  content: each fails the read with `SPO1316`, and no byte of a failing chunk reaches the reader. **The content is complete only when
  a read reached the end without an error.** After the person's key is destroyed, opening is `SPO1422`; a root key the provider does
  not give is `SPO1330`. A read never gives encrypted or empty content instead.
- `Size` and `Sha256` of the row describe the plain content; a store checks the encrypted bytes it took with their own length and
  hash. Every store holds the encrypted form: the database pieces, a folder, an application's store. `Verify` decrypts all of it.
- Content waits plain in staging (in memory, or in a temp file nobody can name) until the commit, which encrypts it in its
  transaction, where a new person's key is made. A pending upload of the middle tier is plain in its upload rows until a commit
  claims it or it expires.
- `MoveFilesAsync` preserves the ciphertext and verifies it by decrypting when the key is available. Data-key rotation streams
  the content under the replacement key and re-encrypts the name. The file row switches to the verified new content in one
  transaction. An interrupted write leaves the previous content readable. `CheckKeysAsync` counts both the name and the content.
- When the owner moves to another person (a reference on its path to the person changes), the same save encrypts the content and the name
  of its files again under the new person's key, in every store. The new copy gets a content id of its own; the old copy in a store outside
  the database is deleted after the commit. A failed save leaves the old copy in place. If a file cannot be read or written, the save fails
  and nothing moves. A synchronous save needs a store with a synchronous form (`SPO1618`). Files of `[SpoGdpr(Retain = true)]` and
  `[SpoPrivacy]` properties do not move, and neither does a file that was replaced before the move.
- External stores receive opaque content ids that differ from the logical file id: each commit attempt writes new content under a locator of its own (a UUIDv7) and the row names it, so two requests that carry the same file id and the same bytes never share a copy, and a request whose commit fails takes back only the copy it wrote. A retry of a failed commit that places the same new file in a database store drops the locator of the failed attempt, so the content is read under the file's id. Rotation makes a new locator the same way. Superseded content becomes
  eligible for ordinary orphan cleanup after the store's grace period.
- Protected names are stored as ciphertext and the public name column is empty on both individual and batched inserts.
  A granted object read opens the protected name. A destroyed key yields an empty name. In a model with protected file names,
  SQL filters, sorts, projections and unchunked entity streaming that require those names are refused with `SPO1013`.
- Databases created by pre-release builds with the earlier file schema must be recreated. The schema check reports `SPO1004`
  with that instruction.
- `CopyAsync` decrypts and stages the plain content; the copy's commit encrypts it under the key of the copy's own property, or
  stores it as it is when that property has no attribute.
- `Searchable`, `Purpose`, `Retention` and `RetentionFrom` on a file property are `SPO0109`; the content is not searchable and has no
  retention of its own. An attachment (a file class with a reference back to its object) cannot be encrypted. A content that was
  stored before its property was marked is not encrypted afterwards, and opening it fails with `SPO1316`.

## Declaring and using

```csharp
public enum Stores { Database, Disk }

builder.UseFileStorage<Stores>(f => f
    .AddDatabase(Stores.Database)
    .AddFileSystem(Stores.Disk, "/srv/app/files")
    .Default(Stores.Database)
    .MaxSize("50MB")
    .AllowedTypes("image/*", "application/pdf"));

card.Photo = await SpoImage.FromStreamAsync(space, stream, "photo.jpg", cancellationToken);
await space.CommitChangesAsync(cancellationToken);

using var content = await card.Photo.OpenReadAsync(cancellationToken);
```

Each file belongs to exactly one property of one object. It is saved, deleted, restored and purged with its owner; assigning
another file or `null` deletes the old one at the commit. Giving an owned file to a second property is refused (`SPO1601`);
`await file.CopyAsync(space)` makes an independent copy. [Cloning the owner](clone.md) copies its file and image properties and assigns each copy to the new owner at commit. A file class with a reference back into an `[SpoAggregated]`
collection gives an object any number of attachments.

## What is checked

Content is read once. Its size and SHA-256 are counted while it is read, its type is told from its bytes (never from its name),
and an image's width and height from its header. Nothing is decompressed and no image is decoded. SVG, HTML and other markup are
neither images nor plain text. Limits come from the builder, from a store, and from `[SpoFileLimit]` on a property or a class;
every limit that applies holds. When constructed in code, `[SpoFileLimit]` copies its media types and exposes them through the
read-only `AllowedTypes` list. `UseScanner` adds the application's own check: a refusal, an error, no answer and the call's
timeout all keep the content out.

The type detected at intake is kept on the row in a column Frelis SPO sets (`spo_detected_type`; the application cannot set it, and a
commit that tries is `SPO1083`). `MimeType` stays editable, but only within the family of that type: a text file may be renamed
`text/csv`, an image keeps its own image type, anything may become `application/octet-stream`, and a type a browser runs (HTML, XML
families such as SVG, scripts) is never accepted. A commit that names another type is refused with `SPO1605` (`TypeMismatch`), also
from a middle-tier client. A file row made before the column existed has no detected type and takes only `application/octet-stream`
(reading, renaming and everything else still work; copying the file re-detects the type from its bytes into the copy).

`FileName` is untrusted display text: it is checked against the content at intake only, and the application may change it later to
anything. The library never uses it for a path, a SQL text or a header; its own download route answers every file with one fixed
media type and `nosniff`, whatever `FileName` and `MimeType` say. An application that serves files itself must do the same, or
serve them as attachments with a type of its own choosing, never from `MimeType` and `FileName` alone.

## Stores

A new file goes to the store named with `[SpoFileStorage]` on its property, else on the class that declares the property, else
on the file's class, else to the default store. The row keeps the store's name.

| Store | Where content is | In the commit's transaction |
|-------|------------------|-----------------------------|
| `AddDatabase` | Tables `spo_file_content` and `spo_image_content`, in pieces | Yes |
| `AddFileSystem` | One file per content, named by the content's locator (see below) | No: written before it, removed after it |
| `Add` (your `ISpoFileStore`) | Wherever the store puts it | No, as above |

Space that removed content leaves inside a database file is given back by the database's own means (`VACUUM` on SQLite).
**No two models or databases may share a folder.** Back up the database and the folders together.

## Reading, copying and deleting

`OpenReadAsync` gives the content as a stream; a new file reads from what is waiting to be committed. `VerifyAsync` checks stored
content against the row's length and SHA-256, and `VerifyOnRead()` checks while reading. The database store writes content in
1 MiB rows, with a shorter final row when needed. It reads one piece at a time through the file's ObjectSpace. SQL Server uses
a sequential reader for each piece. Use the stream on that ObjectSpace's thread and before disposing the ObjectSpace. A commit that removes a file row for good deletes its content after the commit (inside a transaction block, after the
block's commit); a failure there is traced (`FileContentNotDeleted`) and leaves the content for the cleanup. A soft-deleted file
keeps its content. In the database store a transaction block that rolls back, an inner block too, takes the rows and the content it
wrote with it and keeps what was stored before (`DatabaseFileBlockTests`).

A synchronous upload, read or commit needs a store, and a scanner, with the synchronous interfaces.

## Soft delete and migrations

The file tables belong to the module stream `frelis-spo.files`, whose migrations the application scaffolds. Soft delete is on
by default and set per file type with `SoftDelete<SpoFile>(false)` or `SoftDelete<SpoImage>(false)`. Switching it off while
soft-deleted rows exist is refused (`SPO1600`): purge them first. Without soft delete on the file type, the files of a
soft-deleted object stay with it. Registering the first database store adds the content tables, which is a migration too.

## Maintenance

On a system ObjectSpace, `space.Files` removes content no row explains (`CleanupOrphanFilesAsync`), counts file rows nothing
points at (`FindOrphanFileRowsAsync`, a report only) and moves content between stores (`MoveFilesAsync`). Nothing runs on its
own. No content younger than one hour is removed; transaction blocks must be shorter than the age a cleanup is given. A commit
that fails after content was written to a folder or a store of your own leaves it for that cleanup, and so does a commit in a transaction of the application that removes or moves a file.

A lost connection during a maintenance scan reports `SPO1260`. The next database call on the same system ObjectSpace opens
a fresh connection when Frelis SPO owns the connection. For cleanup or a move that processes several items, check which items
already completed before running it again.


### Purge orphan file rows

Available since `0.1.0-alpha.7`.

`PurgeOrphanFileRowsAsync()` defaults to a read-only preview. It lists old file rows whose known owner's property no longer points
at them. The grace period is measured from the file row's last update. It defaults to 24 hours and has a one-hour minimum. Rows
with an unknown owner class or property stay in the database.

```csharp
var preview = await system.Files.PurgeOrphanFileRowsAsync(maxKeys: 50);

// When the application explicitly requests removal, use a clean, tenant-scoped system ObjectSpace.
var removed = await system.Files.PurgeOrphanFileRowsAsync(dryRun: false, maxKeys: 50);
```

A preview reports the total eligible count and up to `maxKeys` ids. Execution rechecks the selected rows in a serializable
transaction and reports the ids actually removed, up to the same limit. It needs Changes auditing or higher on each file class.
Normal deletion hooks and audit entries apply. File classes with soft delete are purged, and classes without it use their
ordinary hard-delete path. On a tenant model, run each write within one tenant. Company scopes apply to file rows and their owners.

## Isolation: what restricts an owner

A file row carries none of the rules of the object that owns it. Frelis SPO therefore refuses rather than lets a rule be
bypassed.

| Restriction on a class that owns files | What happens |
|----------------------------------------|--------------|
| `[SpoGlobalFilter]` | The model is refused when it is defined (`SPO1630`) |
| A key the database generates | The model is refused (`SPO1632`): a file names its owner by a key that does not exist yet |
| Company-owned, in company mode | Allowed: the file and content tables are then company-owned, a file has the company of its owner, and a file of another company is not found (see below). A model that also has a class that is not company-owned owning files is refused (`SPO1629`): one file table serves every owner |
| A registered `ISpoQueryFilter` restricting its reads, or a missing read grant, for the context | Reading file rows of that kind directly is refused before any statement (`SPO1631`) |
| A field rule withholding any field of the owner class from the context | The same (`SPO1631`) |
| A field rule withholding the file property itself | Every read of the owner is refused (`SPO1170`): an owned reference is a field the library needs |

Reading a file through its owner (`card.Photo`, `card.Attachments`) works as always: the owner was restricted first.
Filters registered for a file class itself restrict file rows like any rows. Tenant mode isolates file and content tables like
every table.

In company mode, when a company-owned class owns files, the tables of files and of database content carry the hidden company
column like the tables of the owner. A new file takes the company of its owner (not the current company, when the owner is of
another active company), its pieces take the company of the file, and every read, update and delete of files, direct or
through the owner, sees the active companies only. The unique owner index leads with the tenant and the company. Raw SQL goes around these rules, as everywhere.

A system ObjectSpace has no current company. When creating a file for a company-owned object in a system space, call
`space.SetCompanyOf(file, companyId)` on the new file before assigning it to the owner. Use the same company as the
owner. The save requires a company for the new file and reports `SPO1153` if it cannot resolve one.

## Reading through the middle tier

A middle-tier client reads the content of a file it has read: `OpenReadAsync` (and `OpenRead`) and `VerifyAsync` work on a remote
ObjectSpace. The content is streamed, one piece in memory on each side, over the `file` route.

- The client names only the file. The server finds its owner from the row and gives the content only when the caller can read that
  owner: tenant, row filters, read grants and soft delete hold. The file's class and the owner's class must both be exposed for
  reading. Anything else answers like a file that is not there (`SPO1619`).
- The client checks the length and the SHA-256 of the row on what arrives (`SPO1615` when it differs), so a transfer cut off on the
  way is never taken for the file.
- `SpoMiddleTierOptions.FileTimeout` and `SpoMiddleTierClientOptions.FileTimeout` (10 minutes) bound one transfer. The client's bound
  runs while the stream is open. `MaxFileTransfersPerUser` (4) bounds the transfers of one user on one server instance; one more is
  refused (`429`).
- No file name and no content is put into a header or a log.

## Uploading through the middle tier

`SpoFile.FromStreamAsync` (and `FromStream`, and the image and subclass forms) works on a remote ObjectSpace. The content is sent
inside that call, over the `upload` route, and the next commit that names the object claims it.

- The server reads, counts, hashes, types and scans the content as for a local file; nothing a client says is trusted. A refusal is
  the same `SpoFileRejectedException`, from the same call (the scanner's reason code does not travel). Property and store limits are
  checked at the commit, as locally.
- Until a commit claims it, an upload waits in two system tables of the `frelis-spo.files` stream, `spo_file_upload` and
  `spo_file_upload_piece`, so any server instance can take the commit. A model that serves remote clients
  (`UseMiddleTierRequestLog`) with file storage has them: scaffold a migration.
- An upload can be claimed once, for one hour, by the same user in the same tenant and current company, for a file of the same
  class. The claim is part of the commit's transaction: a commit that fails leaves the upload for the next try, but only so many
  times: after `MaxFailedCommitsPerUpload` (3 by default) commits that took the upload's content out and failed for good, the server
  consumes the upload, deleting its row and staged bytes, and a later commit that names it is answered like any other missing upload.
  The failures are counted outside the failed transaction; a commit whose outcome is uncertain, a cancellation before the content is
  written and a commit that succeeds do not count, and commits that fail at the same time may count as one. Anything else answers
  like an upload that is not there (`SPO1619`).
- Bounds, each refused before anything can be claimed: `MaxUploadBytes` (128 MB, `413`), `MaxPendingUploadsPerUser` (100, `429`),
  `MaxPendingUploadBytesPerUser` (512 MB, `429`) and `MaxFileTransfersPerUser`. Uploads that arrive at the same time are each
  checked on their own, so a user can pass the two pending bounds by the transfers that run.
- The write rules are asked when a commit claims the upload, not when the content arrives. A user who may not create a file can
  therefore keep uploads up to these bounds until they expire; set the bounds with that in mind.
- A new file has no readable content on the client until it is committed. After the commit the client's object does not show the
  store and the owner; read the row again for them.
- Expired uploads of a user are removed with that user's next upload, and all of them by `Files.CleanupOrphanFilesAsync` on the
  server, after its grace period.
- A browser client may buffer an upload in memory: that is the browser's request, not the library's.

## Configuration

The limits, the switches per family, the staging folder and file-system stores can come from the section `Spo:Files`; see [Configuration](configuration.md#file-settings). The code of `UseFileStorage` wins over it.

## Not yet

`CopyAsync` into or out of a remote ObjectSpace, encrypting existing files when a property is newly marked,
and encrypted attachments.
