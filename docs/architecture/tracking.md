# Tracking

**Status: tested** on SQLite and PostgreSQL for scalar properties (`change_tracking` in the feature manifest).
`Rollback`, `ReloadObject`, `Refresh`, the state readers and `GetOriginalValue` are tested too ([ObjectSpace](objectspace.md));
delayed properties (`[SpoDelayed]`, step F5e) are tested on SQLite; the not-loaded state is built for both reasons (a field the context may not read, a delayed value not read yet).

How an ObjectSpace knows what changed. Sources: D-30, D-45, D-76, D-106, D-119, step files
P1-F2 and P1-F4. The user guide is
[site/tracking.md](../../site/tracking.md).

## Changes are noticed in the setter — Available (D-106)

1. Every persistent field has a fixed **slot** number. `Id` is slot 0 on every level; slots 1–8 are the system fields
   of `SPOObject<TKey>`; a class's own fields follow in field-number order.
2. `SetPropertyValue` compares the new value with the current one using a per-type comparer chosen at activation
   (D-30, D-45): `decimal` by value (`0.00` equals `0`), `DateTime` by ticks and kind, `DateTimeOffset` by ticks and offset,
   `byte[]` by content, strings ordinally.
3. On a real change it copies the old value into a per-object old-value store (on the first change of that slot since
   the last commit), sets the slot's **change bit**, raises `OnChanged` and `PropertyChanged`, and registers the object
   as modified with its ObjectSpace.
4. While an object is loading, the setter only stores.
5. An unchanged loaded object allocates nothing extra.

Consequences:

- A save writes only the changed columns.
- Setting a value back to its original keeps the bit set.
- A `byte[]` edited in place is not noticed; assign a new array.
- Values FrankenSPO writes itself (stamps, version, soft delete, a generated key) never mark the object as changed.
- An object is not thread-safe and belongs to one ObjectSpace.

## Baselines — Available (D-30)

| Baseline | Meaning |
|---|---|
| Working | The values in memory |
| Flushed | Values written in a still-open transaction; exists only inside a save |
| Committed | Values durably committed; the old-value store holds them for changed slots |

- A successful commit clears the bits and the old values.
- A failed or cancelled commit, or a version conflict, keeps them: the user's values stay and stay dirty, and the
  committed baseline does not move.
- After an uncertain commit, tracking claims neither outcome ([commit pipeline](commit-pipeline.md)).

Inside a transaction block (step F7, Planned) an inner commit writes at once, and acceptance waits for the block.

## Notifications

- `PropertyChanged` and the `OnChanged` override — Available.
- `PropertyChanging` and the `OnChanging` override (D-119) — Available. They run after the
  equality check and before the value is stored; they notify and do not veto.

## Partial loads

- Today a partial result is a `Select` projection (an optional read-only shape for speed, not a layer), never a tracked entity with missing values — Available.
- **A per-slot "not loaded" state — Available.** Step F10 introduced it for fields the user is not granted (reading one
  throws); step F5e added a second reason, delayed properties (`[SpoDelayed]`), which load on first read. An unloaded
  slot is always distinguishable from a loaded null. A nested ObjectSpace copies the state and loads through its root.

## Planned additions

| Addition | Step |
|---|---|
| Live collections: adds and removes tracked, both ends kept in step | F5c ([associations](associations.md)) |
| A third mask for values the server side of a save changed | F11 ([commit pipeline](commit-pipeline.md)) |
| Change versions on the parent side for nested-commit conflicts, allocated only when a child exists | F5b (built, [ObjectSpace](objectspace.md)) |

## Not offered

Snapshot comparison at save time; proxies or runtime-generated subclasses; tracking of objects outside an ObjectSpace.
