# Upgrading between versions

<!-- spo-feature: schema_migrations -->
Available since `0.1.0-alpha.1`. Current pre-release: `0.1.0-alpha.11`.

This page says how to move an application from one Frelis SPO build to the next: first the steps that hold for every upgrade, then
what each version needs. The alpha API is not stable yet, so read every version between yours and the target, oldest first.

## Every upgrade

### 1. Read the release notes

Each build has [release notes](https://github.com/skvorc-dev/FrelisSPO/tree/main/docs/release-notes). The sections
[below](#versions) list only what asks for action.

### 2. Back up the database

Take the backup before the new version touches the database, and check that you can restore it. For SQLite, see
[the update flow](shipping-sqlite-apps.md#the-update-flow). If files are kept in a [file-system store](files.md), back up that
directory together with the database.

If you use migrations, also make sure the snapshot of your last migration is committed. The next migration is
[scaffolded](migrations.md#scaffold-the-next-migration) by comparing the new model with it.

### 3. Update all Frelis SPO packages together

Reference the same version of every `Frelis.SPO.*` package, in every project of the solution. Update the templates and tools that
the team uses as well.

### 4. Rebuild and handle analyzer messages

Rebuild the whole solution, so the source generator writes the entity metadata again. This also applies to your classes derived
from a library class, such as `SpoUser`. A new version can add errors and warnings; the
[error code list](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/error-codes.md) explains each `SPO` code. Projects that
treat warnings as errors fail on a new warning until you fix or suppress it.

### 5. Check the database before you start

Ask for the migration status first. The call reads the database and changes nothing:

```csharp
var migration = await factory.GetMigrationStatusAsync();
if (migration.State is SpoMigrationState.Empty or SpoMigrationState.Pending)
    Console.WriteLine("Run the migrate step before the application starts.");
foreach (var script in migration.PendingUpdateScripts)
    Console.WriteLine($"Pending update script: {script.Module} {script.Id}");
```

- With [`SchemaMode` `CheckOnly`](existing-databases.md#check-the-schema-instead-of-creating-it) the application compares the
  tables with the model, lists the differences and runs no DDL. It does not look for pending update scripts. Use it when another
  deployment owns the schema, or against a copy of the database to see what differs.
- With `RequireCurrent`, the normal start of an application that uses migrations, the application checks the migration history
  and refuses a database that is behind or ahead. It also refuses to start while update scripts are pending.
- With the default, `CreateOrCheck`, a database that has tables must match the model. It does not upgrade an existing table.

### 6. Apply migrations

Run the migrate step (`factory.MigrateAsync()`, see [Data layers](data-layers.md#who-migrates-and-when)). It runs the pending
migrations, [update scripts and seeders](update-scripts.md). If the application's account may not change the schema, give the
administrator a [migration script](migrations.md#export-a-pending-migration-script) (since `0.1.0-alpha.7`).

`Frelis.SPO.Security` ships no migrations for its tables. When a version adds columns or tables to them, they go into the next
migration of your own application, as described for the version below.

### 7. Start one instance first, then the rest

Stop the instances of the old version before you migrate. Migrate, start one instance of the new version, check it, and then start
the others.

Only one migrate step works on a database at a time. A second one waits, and fails with `SPO1057` without changing anything if the
wait is too short; start it again after the first has finished. For a model with update scripts or seeders the wait is 30 seconds.
Without them, it is 5 seconds on PostgreSQL and SQL Server, and the busy timeout (5 seconds by default) on SQLite.

### 8. Middle tier: update client and server together

The client sends a fingerprint of its model with every request, and the server refuses a different one with `SPO1209` before it
does any work. The fingerprint is the only compatibility check: no package version is compared. A change of the model, or of what
the fingerprint covers in Frelis SPO, therefore stops old clients, whichever side you update first. Build both from the same
modules and the same Frelis SPO version, and replace them in one maintenance window. See [the middle tier](middle-tier.md).

### 9. Going back

Frelis SPO has no down-migrations. Migrations, update scripts and data written by the new version are not undone by installing the
old packages, and an old version can refuse the new schema. To go back, stop the application, restore the backup from step 2 and
install the old version. Data written after the backup is lost. If the ID registry file (`spo-ids.json`) was changed by the new
tools, restore it from source control too.

## Versions

### 0.1.0-alpha.11

[Release notes](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/release-notes/0.1.0-alpha.11.md)

What to do:

1. Read `Key` instead of `Id` on `SpoConcurrencyException` and `SpoChangeSummary`. The second member of `SpoChangeSummary` is
   `SpoKeyValue Key`; a `Guid` argument still converts implicitly, a deconstruction variable of type `Guid` needs the new type.
2. Load the saved object in the same ObjectSpace before calling `Audit.GetStateAt` or `GetStateAtAsync`; another object is refused with
   `SPO1012`. The snapshot uses the stored values, not your unsaved changes. `Revert` refuses to overwrite unsaved changes
   (`SPO1389`) unless forced.
3. Check that every data layer in your configuration names its `Database` or chooses its provider in code.
   A layer with `UseResolver` needs neither. See [Configuration](configuration.md).
4. If you catch the driver's exception around a bulk call, raw SQL, a streamed read or an audit call, catch `SpoTransientException` for a lost connection and
   `SpoTransientLockException` for a lock error. On SQLite also catch
   `SpoLockConflictException`: waiting does not solve that conflict. The driver's exception is the inner exception.

5. Rename the built-in migration streams once in every existing database that has the table `spo_migrations`, before the new version
   opens it. Put your table prefix in front of the name if you use one. A database without that table (created by `CreateOrCheck`, never
   migrated) needs nothing:

   ```sql
   UPDATE "spo_migrations" SET "stream" = REPLACE("stream", 'frankenspo', 'frelis-spo')
   WHERE "stream" IN ('frankenspo', 'frankenspo-types', 'frankenspo-keys', 'frankenspo-tenant-keys',
       'frankenspo-personal-data', 'frankenspo-audit', 'frankenspo-audit-reads', 'frankenspo.files');
   ```

   The statement leaves the streams of your own modules alone.

   Change the old names in your code too: the stream of migrations you generated for stored files (`frankenspo.files` becomes
   `frelis-spo.files`), and every `After` value that names a built-in stream, such as `frankenspo:1` or `frankenspo-types:1`. An old
   stream name in a file migration stops the model with `SPO1045`; an old `After` value is reported as a missing dependency.
6. If you installed the PostgreSQL schema change counter, run
   [its script](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/sql/postgresql-schema-change-counter.sql) again. It creates the
   schema `frelis_spo`. Then remove the old one:

   ```sql
   DROP EVENT TRIGGER IF EXISTS frankenspo_schema_change_end;
   DROP EVENT TRIGGER IF EXISTS frankenspo_schema_change_drop;
   DROP FUNCTION IF EXISTS frankenspo.count_schema_change();
   DROP TABLE IF EXISTS frankenspo.schema_change_counter;
   DROP SCHEMA IF EXISTS frankenspo;
   ```

   The last statement fails when the schema still holds objects of your own; decide what to do with them first.

If a call of `OpenObjectSpace` or `CreateObjectSpace` is ambiguous, name the arguments, for example `context:` or `options:`.

There is no other schema change.

### 0.1.0-alpha.10

[Release notes](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/release-notes/0.1.0-alpha.10.md)

Update soon if personal data in your application reaches its person through more than one reference (for example shipment, order,
customer) and those references change, or if you run bulk writes or retention runs while processing restrictions are set.

What to do:

1. Rename the changed members of the security API. The compiler reports each of them; the release notes have the
   [table of old and new names](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/release-notes/0.1.0-alpha.10.md#breaking-changes).
2. Rebuild every project with a class derived from `SpoUser`.
3. Check queries that compare a `DateTime` whose kind is `Unspecified`: they are refused with `SPO1013`.
4. With a restricted application role on PostgreSQL or SQL Server, check its rights on the tables between a personal value and its
   person and on `spo_subject_state`. See [PostgreSQL](postgresql.md) and [Privacy requests](privacy-requests.md).

There is no schema change.

### 0.1.0-alpha.9

[Release notes](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/release-notes/0.1.0-alpha.9.md)

Update soon if one of these fits your application. `0.1.0-alpha.8` has errors there that this version fixes:

- several threads that save at the same time, each with its own ObjectSpace (`InvalidOperationException`, "Collection was modified")
- filters on PostgreSQL over larger tables: `==` could not use an index
- roles that may manage security and are edited by users who are not administrators
- personal data with processing restrictions, retention runs or files
- a soft delete of an object with other changed fields: invalid values could be stored and came back with `Restore`

What to do:

1. Rename the changed types and members. The compiler reports each of them; the release notes have the
   [table of old and new names](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/release-notes/0.1.0-alpha.9.md#breaking-changes).
2. Rebuild every project with a class derived from `SpoUser` or from another `[SpoSecurityRelevant]` class.
3. Keep the keys the earlier version used, also for the audit trail. On PostgreSQL with an audit trail and a restricted application
   role, run `Migrate` or its script once as the owner of the schema before the application starts.
4. With an audit trail, verify it after the migration. If the only finding is `UnsealedPastLag`, seal it and verify again.
5. Code that does not start on `SpoMigrationState.Newer` should treat the new state `FeatureOff` the same way (`SPO1648`): the database
   has the tables of a feature the model has turned off.
6. Review who may restore and purge: `Restore` and `Purge` now use their own grants, and a restore that also saves changed fields
   needs `Write`.
7. Middle tier: update clients and servers together, and expose `SpoFile` or `SpoImage` with `SpoRemoteAccess.Delete` where users
   clear or replace files.
8. Look at code that relied on `ExecuteUpdate` or `ExecuteDelete` returning 0 without a grant: the call now throws `SPO1168`. A lost
   COMMIT of a bulk or raw SQL write now throws `SPO1014`, as `CommitChanges` does: check the stored data before you send it again.

### 0.1.0-alpha.8

[Release notes](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/release-notes/0.1.0-alpha.8.md)

Update soon if one of these fits your application. `0.1.0-alpha.7` has errors there that this version fixes:

- built-in sign-in on PostgreSQL or SQL Server
- `ReloadObject` after a commit that deletes an object with owned objects and fails
- a view over a class of a hierarchy, or over a shared class in company mode, that relies on a filter to hide rows
- row or field rules on data that some users may not see, above all with filters the users write themselves, with a searchable
  protected field, or with a field denied on a derived class only
- `Select` over paths of two or more references
- `ExecuteUpdate` on SQLite, or `SpoDecimalFormat.ScaledInteger` together with PostgreSQL or SQL Server
- `GroupBy` on a time that an adopted SQLite database stores as text
- user classes more than one level below `SpoUser`, with a role that may write them
- protected values saved inside a transaction of your own that you sometimes roll back

**Code**

- `ExecuteUpdate` refuses more, always before any statement runs:
  - copying a field into a column that it does not fit by declaration: a longer text (`SPO1077`), more decimal places or digits
    (`SPO1039`), another type or stored format (`SPO1013`)
  - reading an encrypted field on the right side (`SPO1013`)
  - setting what a commit protects, such as an owned object, a file reference or a series field (`SPO1177`)
  - `null` for a required property (`SPO1030`, or `SPO1013` for an expression that can be `null`)

  Load the objects and save them with a commit instead, or bring the value into the declared form first.
- `ExecuteUpdate` and `ExecuteDelete` with `WithoutHooks()` on roles, rules, grants and other security data are refused (`SPO1168`),
  also in a system ObjectSpace. Change them with a commit.
- **A password sign-in to a locked account returns `Failed`**, no longer `LockedOut`. Show one text for every `Failed`, for example "wrong
  name or password, or the account is locked for the moment".
- `ISpoUserService` has new members (`RemovePasskeys`, `ResetSecondFactor` and their async forms). Your own implementation must add them.
- Only a user with an administrative role can assign or imply a role that carries `security.manage` (`SPO1307`).
- A condition with `NaN` is `SPO1013` on SQLite and SQL Server. A text that is not valid Unicode is `SPO1317`, also in
  conditions and keys.
- **A row rule or query filter that looks through a reference** (`x => x.Customer.Region == region`) is refused with `SPO1649`:
  a global filter at the model's activation, a rule in code at `SpoSecurity.Create`, a data rule when it is saved. Before, such a rule
  made every read of its class fail. Compare fields of the class itself, for example a copied value.
- **A view over a class with a filter above or below it** in its hierarchy fails at activation (`SPO1339`), or is empty for the users
  the filter restricts, until the view [declares its own rule](views.md).
- **A view that reads children only through a value alias** (`Items.Count > 0 ? 1 : 0`) fails or is empty in the same way when the child
  class has a filter.
- **`ProtectField` on a complex value** (`[SpoValueType]`) now takes effect. Give the roles that need the value a member grant, and use
  `GetPropertyValue` in its getter (`SPO1170` otherwise).
- A filter with `==` on a searchable protected field, and an aggregate or a set statement on a base class, fail with `SPO1169` for a
  user who may not read the field on every class they reach.
- **A view over a shared class with a condition over company-owned children** is refused in company mode (`SPO1337`).
- **A reference between two company-owned classes with `ForeignKey = false`** is refused in company mode (`SPO1647`).
- `CheckNumbers` on an all-tenants ObjectSpace is refused (`SPO1172`). Run it per tenant.
- A middle-tier client now gets typed exceptions or their own codes for refusals that were `SPO1225` before, for example
  `SpoSubjectRestrictedException`. Check code that catches `SPO1225`.
- SQL Server: the driver is now Microsoft.Data.SqlClient 8. Check your connection strings and authentication against its
  [release notes](https://learn.microsoft.com/en-us/sql/connect/ado-net/microsoft-data-sql-client-release-notes#80-sts): pool waits
  count against `Connect Timeout`, `MultiSubnetFailover` has a new default, and Azure Attestation needs the Azure extension.

**Database**

- No action at the first start.
- **PostgreSQL with the audit trail:** the guard of an existing database keeps its earlier function. Replace it once, as the owner of the
  tables, in every schema that holds a `spo_audit` table:

  ```sql
  CREATE OR REPLACE FUNCTION "spo_audit_seq_guard_fn"() RETURNS trigger AS $spo$
  BEGIN
      IF current_setting('spo.audit_purge', true) = 'on' THEN
          IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
          RETURN NEW;
      END IF;
      IF TG_OP = 'UPDATE' AND OLD.seq IS NULL AND NEW.seq IS NOT NULL
          AND to_jsonb(NEW) - 'seq' = to_jsonb(OLD) - 'seq' THEN
          RETURN NEW;
      END IF;
      RAISE EXCEPTION 'Audit table % is append-only (SPO1381)', TG_TABLE_NAME;
  END;
  $spo$ LANGUAGE plpgsql;
  ```
- **Views keep their old SQL until they are created again.** Drop and create a view in a migration if it calculates decimals, takes
  parts of a date that can be `MinValue` or `MaxValue`, or uses `Length`, `ToUpper` or `ToLower` on SQLite text that can hold NUL.
- **Scaffold again** a migration that failed under alpha.7 while it switched tenant or company mode in a model with a view, or created
  a view in an application with a table prefix.
- **Check your data** if one of these ran under an earlier version. The release notes name the query or the rows to look for:

| What ran | What can be wrong |
| --- | --- |
| `ExecuteUpdate` that reads an encrypted field | The target column holds ciphertext. |
| `ExecuteUpdate` that copies one field into another, on SQLite | Text longer than `[SpoMaxLength]`; decimals that are off by powers of ten. |
| `ExecuteUpdate` with `+`, `-` or `*` on SQLite | Numbers outside the range of the property, or approximate ones. |
| `ExecuteUpdate` that sets a reference to an owned object or a file | Two rows share one owned object; deleting one deletes the other's. |
| `ExecuteUpdate` or `ExecuteDelete` with a condition that calculates decimals (`ScaledInteger` on PostgreSQL or SQL Server) or very large integers (SQLite) | The wrong rows were changed or deleted. |
| `ReloadObject` of an owner after its delete failed, and then another commit in the same ObjectSpace | Owned objects are deleted although their owner is not. |
| A commit through the middle tier, or of a nested ObjectSpace, that removed a many-to-many link and deleted the object at its other end | The link row is still there, and the link is back if the object is restored. |
| `GroupBy` on a time stored as text in an adopted SQLite database | Reports show a time in the year 1. Stored data is right. |
| Protected values saved after your application rolled back its own transaction in which the first protected value of a person or a tenant was saved | The values cannot be read after a restart. Read them while the process that wrote them still runs, and save them again after the update. |
| A file removed in a transaction that your application rolled back, with its content in a folder or a store of your own | The file's row is there again, but its content is gone. |
| A change of the reference that leads from a row to its person | The row's encrypted files are still under the former person's key and are lost when that person is erased. The old value in the audit entry is under the new person's key. |
| `ExecuteUpdate` by users on a class more than one level below `SpoUser` | Password hashes, `IsActive` and other account data may have been changed without the right to do so. |
| `ExecuteUpdate` or `ExecuteDelete` with `WithoutHooks()` that removed rights | Open sessions went on with the old rights. Restart the processes. |

**Run time**

- Moving a row with encrypted files to another person takes as long as writing the files again, and fails if one cannot be read. With a
  store that has only an asynchronous form, use `CommitChangesAsync` (`SPO1618`).
- The audit entry of such a move has two keys. An earlier version cannot decrypt it, so update all applications that read the audit together.
- `GetForUpdate` and a view row read by its key write a read entry for classes with the audit level `Reads`.
- `Audit.Verify` can report `SequenceGap` for entries that no seal covers. Store the number and hash of the newest seal outside the
  database, see [audit](audit.md#threat-model-and-tamper-evidence).
- `ExecuteUpdate`, `ExecuteDelete` and `ExecuteSql` check the user and the rules again inside their transaction. In a model with
  `UseSecurity` this costs one or two more reads for each statement.
- Integer and decimal calculations in a query that leave the range now fail with `SPO1262` on every database. SQLite went on with an
  approximate number before.
- `Sum` over a group without values is 0 everywhere, also in conditions and in the sort order.
- While a data subject's processing is restricted, a hard delete that would remove their link rows fails with `SPO1482`.
- Turning off a feature that still has tables in the database, such as the audit trail, fails in `Migrate` and `RequireCurrent` with
  `SPO1648`, which names the feature.
- A remote client gets an empty reference to a class the user may not read, as locally. Before, loading it failed with `SPO1168`.
- On a remote commit, server hooks now read the references of the loaded and saved objects that were null before.
- More refused writes are in the audit trail: refused bulk statements, refusals in the middle tier, and lock timeouts of classes of
  audit level `Security`.

### 0.1.0-alpha.7

[Release notes](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/release-notes/0.1.0-alpha.7.md)

**Code**

- Middle tier with built-in users: `MapIdentity` must set `SpoRemoteIdentity.SecurityStamp` from the token, or requests are refused
  (`SPO1207`).
- `ISpoSecurity.CompletePasskeyRegistrationAsync` returns `SpoPasskeyRegistrationResult`: read `Registered`, then `SignIn`.
- In a write gate, `SpoChangeEntry.Original` and `Current` take the name of the reference property (`Invoice`), not of the key
  property (`InvoiceId`).
- Some comparisons of whole-number columns with fractional constants, casts and mixed 64-bit integer and floating-point
  comparisons are now refused (`SPO1013`).
- PostgreSQL uses Npgsql 11: remove `Multiplexing` and `Write Coalescing Buffer Threshold Bytes` from connection strings.
- Upgrade the analyzers and tools of the whole team before you commit an ID registry that records scaffolded tables; older ones
  refuse it (`SPO0097`).

**Database**

- No schema change for the library's tables.
- **Check your data:** `0.1.0-alpha.6` could round a fractional constant compared with a whole-number column (`Qty == 3.5m` matched
  4). If such a condition drove an `ExecuteUpdate`, `ExecuteDelete` or any other change, check the affected rows.
- **Check your audit trail** in company mode: earlier entries without a company are now visible only to a system reader.
  [Company-owned changes](audit.md#company-owned-changes) has a query that counts them.

**Run time**

- An update of the middle tier needs client and server together.
- A global filter with `CanIgnore = false` hides the audit history of its class from ordinary readers, and audit reads follow the
  class and field permissions of ordinary queries.
- At the `Reads` level more entries are written, so plan for a larger audit table.
- SQL Server: the schema check refuses a table with generated keys that has an enabled `INSTEAD OF INSERT` trigger.

### 0.1.0-alpha.6

[Release notes](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/release-notes/0.1.0-alpha.6.md). It includes the fixes of
`0.1.0-alpha.5.1`, which was never released.

**Code**

- `ISpoSecurity.CreateContextAsync` now also takes the user's current security stamp.
- The build fails with `SPO0201` for a secret field of a security-relevant class, or a `[SpoSecret]` field, without export and
  audit exclusion. See [secret field exclusions](security.md#secret-field-exclusions).

**Database**

- With `Frelis.SPO.Security`, the next migration of your application adds the library's new security columns and, with built-in
  users, its new tables. Follow [the security table upgrade](user-administration.md#upgrade-a-database-from-010-alpha5). If you
  have no schema snapshot yet, export one **before** you update the packages.

**Run time**

- SQLite: a schema check that waits too long for the write lock now fails with `SPO1113` (transient) instead of `SPO1132`.
- PostgreSQL and SQL Server: numeric overflow, invalid dates and too long texts now raise `SpoValueException`.

### 0.1.0-alpha.5

[Release notes](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/release-notes/0.1.0-alpha.5.md)

**Code**

- A tracked property of a [complex value type](value-types.md) needs an explicit tracked setter; the build error has a code fix.
- Upgrade the tools of the whole team before you commit an ID registry that has the `rootAssembly` key; older tools refuse it
  (`SPO0097`).
- The packages target the .NET 10.0.16 runtime.

**Database**

- No action for a database of `0.1.0-alpha.4.2`. If you turn on auditing, files, security or views, their tables need a
  migration step like any other model change.

**Run time**

- SQLite: `OpenObjectSpace(connectionString)` now keeps connections open. Clear the pools before you replace or restore the file
  ([connection lifetime](shipping-sqlite-apps.md#connection-lifetime)).
- PostgreSQL and SQL Server: a connection that cannot be opened is now `SPO1260`.
- With auditing on, check [bulk calls](bulk.md#audit-of-bulk-calls) and [raw SQL writes](audit.md): they are audited, and some are
  refused.

### 0.1.0-alpha.4.2

[Release notes](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/release-notes/0.1.0-alpha.4.2.md)

**Code and database:** no action.

**Run time**

- Adding or removing a many-to-many link now counts as an update of both ends, also locally: query filters and write gates for
  Update apply, and a denial refuses the commit (`SPO1168`).

### 0.1.0-alpha.4.1

[Release notes](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/release-notes/0.1.0-alpha.4.1.md). Coming from
`0.1.0-alpha.2` or older, first read the
[notes of alpha.3](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/release-notes/0.1.0-alpha.3.md), which changed how
associations are declared.

**Code**

- System ObjectSpaces are off by default: set `AllowSystemObjectSpace` for each data layer that needs them, or
  `CreateSystemObjectSpace` fails with `SPO1131`.
- Your own implementations of `ISpoObjectSpace` need `FindObject<T>(SpoFilter)` and its async form, and
  `FindObject<T>(null)` needs a cast.
- New warnings `SPO0090` (commit in a loop) and `SPO0091` (a server collection that pages) can fail a build.

**Database:** no action.

**Run time**

- A query without `OrderBy`, `Skip` or `Take` no longer sorts by the primary key. Add `OrderBy` where code relies on the order.
- `AsEnumerable()` on a query streams: the ObjectSpace is busy (`SPO1010`) until the sequence is disposed. Call `ToList()` first if
  the loop uses the ObjectSpace.
- Assigning a `decimal` of the same value with another scale no longer marks the object as modified.
- SQLite pools connections, and `OnConnectionOpened` runs once per physical connection.
- PostgreSQL prepares repeated statements automatically. Behind PgBouncer in transaction mode, set `Max Auto Prepare=0` in the
  connection string.
