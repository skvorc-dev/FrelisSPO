# Scaffold and check an existing SQLite database

On main, ships with `0.1.0-alpha.7`.

Use an empty output folder. The demo creates a database with two related tables. Omit
`--demo` to read a database that already exists.

```bash
mkdir -p /tmp/spo-scaffold-example
dotnet run --project samples/SpoExample.Scaffold -- \
  /tmp/spo-scaffold-example/demo.sqlite /tmp/spo-scaffold-example/Generated --demo
```

Read the mapping report, then review the generated classes, module and `spo-ids.json`.
Keep the registry in the output folder if you regenerate the source so the next run
can reuse the identifiers and field numbers.

```bash
dotnet run --project samples/SpoExample.Scaffold/Verify \
  -p:ScaffoldedSource=/tmp/spo-scaffold-example/Generated -- /tmp/spo-scaffold-example/demo.sqlite
```

The verification program builds the generated model, registers its snapshot as an
adoption baseline and opens the layer with `CheckOnly`. To adopt the schema later, use
the reviewed baseline with the normal migration workflow.

To add a table with a database-generated key in a later version, mark its integral key with
`[SpoDatabaseKey]` and scaffold the migration from the committed model snapshot. The
[generated-key migration guide](../../site/migrations.md#generated-key-migrations) describes the provider SQL and replay checks.
