# Shipping an application on SQLite

<!-- spo-feature: sqlite_file_safety, sqlite_connection_pool -->
Available since `0.1.0-alpha.4.1`. Current pre-release: `0.1.0-alpha.11`.

This page is for an application that ships with a SQLite file on one computer, used by one or several copies of the application at
the same time, with a local ObjectSpace. The customer's data lives in that file, so this page says what Frelis SPO sets when it opens
the file, what that guarantees, what it does not, and the order of steps for an update.

**Experimental.** The API may still change before the developer preview ([API stability](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/api-stability.md)).

## What the provider sets on every connection

| Setting | Default | Notes |
|---------|---------|-------|
| Journal mode | `WAL` for a file database; an in-memory database keeps its own | Readers do not block the writer and the writer does not block readers. A crash leaves a log that SQLite replays at the next open. The `-wal` and `-shm` files next to the database file belong to it: copy or move all of them, or none. |
| `synchronous` | `FULL` | A committed transaction survives a power loss. `SynchronousMode = SqliteSynchronousMode.Normal` is faster, but a power loss or an operating-system crash can lose the most recent committed transactions (the file stays consistent; a crash of the application alone loses nothing). Choose it only for data you can enter again. |
| `foreign_keys` | `ON` | Checked on every open, also for a pooled connection. |
| Busy timeout | 5 seconds | How long a statement waits for a lock another copy of the application holds. Set `SqliteProviderOptions.BusyTimeout` to change it. A commit waits for the write lock as long as the model's `UseLockWait` (10 seconds by default), not as long as the busy timeout. |
| Connection pool | On, for a data layer and for `OpenObjectSpace(connectionString)` | `PoolConnections = false` turns it off for the provider; `Pooling=False` in a connection string turns it off for that string. See [Connection lifetime](#connection-lifetime). |

```csharp
var layers = SpoDataLayers.Create(b => b.Default(definition, o => o.UseSqlite("Data Source=app.db", p =>
{
    p.BusyTimeout = TimeSpan.FromSeconds(8);
    p.SynchronousMode = SqliteSynchronousMode.Full;
})));
```

The journal mode is not an option: a shipped file database is always `WAL`.

## Connection lifetime

A data layer and `model.OpenObjectSpace(connectionString)` keep their SQLite connections open after the ObjectSpace is disposed, so the next
ObjectSpace reuses a connection that already has its text functions, collations and prepared statements (a get by key through
`OpenObjectSpace(connectionString)` costs about what it costs through a data layer). What this means for the application:

- **The file stays open.** A model keeps up to 8 idle connections per connection string, and the pools of its 16 most recently used
  connection strings (the one used least recently is closed when a 17th string is opened). They are closed when the model is disposed
  (`model.Dispose()`), when `model.ClearConnectionPools()` is called, or when the data layer is disposed. The model stays usable after
  either call: the next open starts a new pool.
- **Delete, replace or restore a database file.** Close the pools first. On Windows a file with an open connection cannot be deleted or
  replaced; on every system a connection kept open on a file that was replaced keeps reading the old file. A file that was deleted is
  noticed at the next open and its old connections are closed, but call `ClearConnectionPools()` before a backup restore.
- **The connection hook runs once per physical connection**, not once per ObjectSpace (see `SqliteProviderOptions.OnConnectionOpened`). Do
  not capture per-request state in it; read such state inside the function the hook registers, at call time.
- **Opting out.** `Pooling=False` in the connection string gives one connection per ObjectSpace, closed when it is disposed, and the hook
  runs for each. `PoolConnections = false` does the same for every string of the provider.
- **Not pooled:** an in-memory database (every open is a new database, as before) and a connection you pass in yourself.
- PostgreSQL and SQL Server connections are pooled by their drivers (`Pooling` in the connection string); the driver resets a connection
  when it returns to its pool, so their connection hook still runs for each ObjectSpace.

## Errors a user can see

- **Another copy of the application holds the write lock** longer than the wait: a `SpoLockTimeoutException` (`SPO1113`), a
  `SpoTransientLockException`. Nothing of the failed save was written and the changes stay pending, so the application can tell the
  user to try again, or run the work again with `Retries`. Reads keep working while the other copy writes (WAL).
- **The file is not a SQLite database, or its header is damaged:** a `SpoDatabaseFileException` (`SPO1194`) when the connection is
  opened, with `Problem` set to `NotADatabase` or `Corrupt`. Nothing is written to the file, no table is created, nothing is
  half-migrated. The application should offer to restore the last backup. Frelis SPO does not repair a file.

A file that is a valid SQLite database but belongs to another program, or to a newer or older version of your application, is not a
file error: the schema check reports it (`RequireCurrent` fails, `GetMigrationStatusAsync` names the state) and changes nothing.

## Values SQLite does not keep

SQLite has no `NaN`: a commit or `ExecuteUpdate` that writes one fails with `SPO1262`; the infinities are kept. A text with a surrogate without its pair is refused with `SPO1317` on every provider, local and remote: when it is written, and as a condition, a key or a raw SQL value. A row that an older build stored with U+FFFD in its place is found with `Where(x => x.Name.Contains("\uFFFD"))` or by its key. A lone surrogate that another program stored (SQL Server keeps one) can be found with your database tool. An `nvarchar(max)` column is read with it unchanged; the SQL Server driver reads a bounded `nvarchar(n)` column with U+FFFD in its place. This statement finds the rows with a surrogate without its pair, and no row with a complete pair:

```sql
DECLARE @high nvarchar(10) = N'[' + NCHAR(55296) + N'-' + NCHAR(56319) + N']';
DECLARE @low nvarchar(10) = N'[' + NCHAR(56320) + N'-' + NCHAR(57343) + N']';
DECLARE @notHigh nvarchar(10) = N'[^' + NCHAR(55296) + N'-' + NCHAR(56319) + N']';
DECLARE @notLow nvarchar(10) = N'[^' + NCHAR(56320) + N'-' + NCHAR(57343) + N']';
SELECT * FROM [YourSchema].[YourTable]
WHERE [YourColumn] COLLATE Latin1_General_100_BIN2 LIKE N'%' + @high
   OR [YourColumn] COLLATE Latin1_General_100_BIN2 LIKE N'%' + @high + @notLow + N'%'
   OR [YourColumn] COLLATE Latin1_General_100_BIN2 LIKE @low + N'%'
   OR [YourColumn] COLLATE Latin1_General_100_BIN2 LIKE N'%' + @notHigh + @low + N'%';
```

## The update flow

1. **Ordinary start:** use `SchemaMode` `RequireCurrent`. A database that is not current is refused and left unchanged.
2. **Detect pending migrations** at install or after an update, with `factory.GetMigrationStatusAsync()` (read only).
3. **Back up the file first.** Pick one:
   - the SQLite backup API, which is safe while other copies run:
     ```csharp
     using var source = new SqliteConnection("Data Source=app.db");
     using var target = new SqliteConnection("Data Source=app-before-update.db");
     source.Open();
     target.Open();
     source.BackupDatabase(target);
     ```
   - a plain file copy, **only while no connection is open** (close every copy of the application). Copy the `-wal` file with the
     database file if one is there, or none of the two is a consistent backup.

   Keep the backup until the update is verified.
4. **Run the explicit migrate step** (`factory.MigrateAsync()`, see [Data layers](data-layers.md) and [Migrations](migrations.md)).
   Migrations run under a database lock, so two copies started together never both apply.
5. **Open** the application with `RequireCurrent` again. If step 4 failed, restore the backup with the application stopped.
   Follow [Verify a restored backup before reopening](privacy-requests.md#verify-a-restored-backup-before-reopening)
   to reconcile any audit entries, privacy requests and issued numbers after the backup.

## What this guarantees, and what it does not

It guarantees:

- A committed transaction is on the disk when `CommitChanges` returns (`synchronous=FULL`), and a crash at any moment leaves a file
  SQLite recovers at the next open.
- A save either happens whole or not at all, also when another copy of the application interferes.
- A file that is not a database is never changed by Frelis SPO.

It does not:

- **Encrypt the file.** The file and its backups are readable by anyone who can read the disk. Use the operating system's disk
  encryption, or protected fields for chosen values.
- Protect against a failing disk, a deleted file or a bug: keep backups, and test restoring one.
- Make the file safe on a network share. SQLite file locking is not reliable there; use one computer, or a server database
  ([PostgreSQL](postgresql.md), [SQL Server](sql-server.md)).
- Notice damage deep inside a file that has a valid header. Run `PRAGMA integrity_check` on a backup if you need that.
