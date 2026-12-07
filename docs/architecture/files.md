# Files and images

**Status: specified** for the 10.0 target. Nothing on this page is available today; it is planned for step F5d.

Sources: D-90, D-102, D-143, step file P1-F5d.

## Shape — Planned (step F5d)

`SpoFile` and `SpoImage` are built-in persistent classes in their own tables (`spo_file`, `spo_image`), extensible by
inheritance. An object holds one as a property. A model that does not call `UseFileStorage` has no file tables and
pays nothing.

- **One owner.** Each file row belongs to exactly one property of one object, enforced by a unique index on the owner
  columns. Nothing is shared and nothing is deduplicated: every upload is its own copy, and the hash is an integrity
  check.
- **Written once.** Content is fixed once written; to change it, assign a new file. Replace, clear, delete, restore
  and purge follow the owner.
- **Streamed.** Content is never part of a `SELECT` on a file table and never held whole in memory.
- **Type from content.** The type is decided by the leading bytes, not by the name. Nothing is decompressed to detect
  a type and no image is decoded (headers only). A user's file name never reaches SQL text or a path on disk.
- **Limits.** Size, pixel and type limits come from options or configuration; a class or property limit can only be
  stricter.
- **Scan hook.** An optional scanner runs before content is stored; a scanner error stops the operation.

## Stores — Planned (step F5d)

The store is chosen by an application enum, globally, per class or per property (the property wins), and recorded per
row by name.

| Store | Content lives | Written |
|---|---|---|
| Database | In the database, native to each provider | With the rows, inside the transaction |
| File system | Under a configured root, named by the file's id | In the "stage out" phase, before the transaction opens |

The stage-out phase sits between the saving passes and the transaction of the
[commit pipeline](commit-pipeline.md). Files of deleted rows are removed from an outside store only after the commit.
Orphans are removed by `CleanupOrphanFilesAsync` and files move between stores with `MoveFilesAsync`, both only when
the application calls them.

D-90 and D-102 also name S3-compatible and Azure stores as optional packages built as FrankenSPO's own HTTP clients.
The step file has no card for them, so they are not part of the planned 10.0 work described here.

## With other features

- Tenant and company columns, the seams, transaction blocks and the commit result are wired in card P1.F5d.8.
- Content of a personal-data or privacy file field is encrypted in chunks (card P1.F16.2b; see
  [audit and personal data](audit-and-personal-data.md)).
- The audit trail records a file value as size and a keyed hash (step F15).
- File tables are system tables in the FrankenSPO-owned migration stream ([migrations](migrations.md)).

## Not offered

Image processing, thumbnails, deduplication, shared files, virus scanning itself (only the hook).
