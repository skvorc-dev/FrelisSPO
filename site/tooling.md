# Entity and migration tooling

<!-- spo-feature: id_tooling, id_registry_checks, id_registry_ide_fixes, dotnet_templates, migration_scripts, catalog_reader, entity_scaffolder -->
Available since `0.1.0-alpha.5`. Current pre-release: `0.1.0-alpha.11`.

The registry checks and IDE code actions have been available since `0.1.0-alpha.5`. The templates, migration export and database scaffolding are available since `0.1.0-alpha.7`.

## Start with a template

From the repository root, build and pack the matching runtime and template packages into a fresh local feed. Generate the example outside the repository so the repository's NuGet source mappings do not restrict its restore.

```bash
feed=$(mktemp -d)
dotnet build src/Frelis.SPO.Provider.SQLite -c Release
for package in Frelis.SPO.Abstractions Frelis.SPO.Core Frelis.SPO.Provider.SQLite; do
    dotnet pack "src/$package" --no-build -c Release -o "$feed"
done
dotnet pack templates/Frelis.SPO.Templates.csproj -c Release -o "$feed"
dotnet new install "$feed"/Frelis.SPO.Templates.*.nupkg
cd "$(mktemp -d)"
dotnet new spo-app -n Notes
dotnet restore Notes --source "$feed" --source https://api.nuget.org/v3/index.json
dotnet run --project Notes --no-restore
```

The example saves and reloads a note in `Notes.db` in the working directory. The module class and the database file take the project's
name: `-n My.Notes` gives `My_NotesModule` and `My_Notes.db`. The example entity and its table are named `TextNote`.
Do not name the project `TextNote` or `TextNote.` followed by more: that hides the entity in `Program.cs` (`CS0118`). Use the template package and runtime packages built from the same commit.

| Template | Command | Result |
| --- | --- | --- |
| SQLite console application | `dotnet new spo-app -n Notes` | A console app, an entity, a module and a registry in Enforce mode |
| Entity | `dotnet new spo-entity -n Tag --base lite --key long` | A tracked entity class in an existing project |
| Module | `dotnet new spo-module -n Sales` | A module with an entity list to fill in |

The entity template takes `--base base`, `--base lite` or `--base full`, and `--key guid`,
`--key string`, `--key int` or `--key long`. The defaults are `base` and `guid`. With a Guid key,
`base` selects `SPOBaseObject`. With the other keys, `base` uses `SPOObject<TKey>`. The `lite`
choice uses `SPOLiteObject<TKey>`. The `full` choice uses `SPOObject<TKey>` for every key type.
Use `-n` for the item or project name and `-o` to choose its output directory. The entity and module templates put the class in the
global namespace unless you pass one, for example `--namespace Notes`.
Quote a name that contains spaces. The template host derives C# identifiers from the name, so the
identifier can differ from the generated filename. Use distinct generated identifiers for items
in the same namespace.

A persistent entity class name must use ASCII letters, digits and underscores and start with a
letter or underscore. For example, an app project can be named `ČŠŽĐ`, but a generated persistent
class named `ČŠŽĐ` is refused with `SPO1003` when the model binds. Give that class an ASCII name
before registering it. An explicit table name still leaves the class name subject to validation.

The templates generate random version-4 entity UUIDs. The entity-ID code fix and the database
scaffolder create version-7 UUIDs with a creation timestamp. Register entity metadata in the
module's `Entities` list, then register the module with `SpoModelBuilder.AddModule<T>()`.

## Keep entity IDs and field numbers

Commit one `spo-ids.json` for the solution. The packed Core props search up from the project directory, and `SpoIdRegistryPath` can select an explicit file. The registry tracks entity GUIDs and field numbers using
the declaring type and assembly. A field number is reserved across its hierarchy. A retired record
continues to reserve the identifier after the original declaration is removed.

Set the `SpoIdRegistry` MSBuild property to choose how builds report discrepancies.

| Mode | Build behavior |
| --- | --- |
| `Off` | Skips the registry checks |
| `Warn` | Reports missing, retired or stale records as warnings. This is the default when a registry is present |
| `Enforce` | Reports those discrepancies as errors |

Without an IDE, add the records by hand. A new class `Tag` in the project `Notes` needs one entity record with the GUID from its
`[SpoEntity]` and one record for each `[SpoField]` number:

```json
{"kind":"entity","id":"4634acb3-e808-423d-8532-69dcc51bc9d2","class":"Notes.Tag","assembly":"Notes","status":"active","created":null},
{"kind":"field","owner":"Notes.Tag","root":"Notes.Tag","rootAssembly":"Notes","number":1,"name":"Text","status":"active","retired":null}
```

The generator checks the registry during builds. The IDE code actions apply registry edits. Caret completion is a separate trial and is not included in the shipped analyzer. Use a host that supports the Roslyn 5.0 compiler API and C# 14. The repository builds with
the .NET 10 SDK selected by `global.json`.

| IDE action | When to use it |
| --- | --- |
| **Assign a new entity ID** | Assign a version-7 GUID when the declared ID is missing, invalid, duplicated or retired |
| **Assign the next free field number** | Add a field number across the full hierarchy, skipping active and retired reservations |
| **Fix All** for field numbers | Allocate distinct field numbers together in a document, project or solution |
| **Use SetPropertyValue in this setter** | Enable tracking for a supported field-backed setter |
| **Synchronize registry** | Add missing records, retire stale records for the assembly, and write the registry in canonical order |

The registry writer sorts entity and field records and puts one record on each line. When two branches
add records, keep both additions, then build with Enforce and synchronize if needed. If both branches
chose the same number for one hierarchy, assign a free number before that number is used to store data.

## Export migration SQL

An administrator can call `GenerateMigrationScriptAsync` or `GenerateMigrationScript` on the
ObjectSpace factory for a fixed or resolved layer. A resolved layer takes the same target key as its migration status and migration calls. Review the SQL and history writes, then
run the script against the same starting database state. A pending update script or seeder can supply
provider SQL through `ISpoScriptableStep`. `SPO1646` names any pending steps without a declaration.

The [migration guide](migrations.md#export-a-pending-migration-script) shows the export call and the
two-pass workflow for a switch or rebuild that depends on an earlier schema change.

## Scaffold source from an existing database

The `Frelis.SPO.Tooling` package reads SQLite and PostgreSQL catalogs and generates entity classes, a
module and `spo-ids.json`. Read the catalog through the provider's reader, then pass it to
`SpoScaffolder.Generate`. The reader needs an open connection and reads only the catalog. For example:

```csharp
using Frelis.SPO.Tooling;
using Microsoft.Data.Sqlite;

await using var connection = new SqliteConnection("Data Source=existing.sqlite;Mode=ReadOnly");
await connection.OpenAsync();
var catalog = await new SpoSqliteCatalogReader().ReadAsync(connection);
var result = SpoScaffolder.Generate(catalog, new SpoEntityScaffoldOptions
{
    Namespace = "Scaffolded",
    AssemblyName = "MyApp",
    IncludeInverseCollections = true,
});
```

`result.Files` contains the generated C# source, `RegistryJson` contains the registry and `Report.Issues` lists the omissions. Generation itself writes no files. The caller reviews and saves them. `SpoCatalogReadOptions` can restrict the schema and include or exclude table names, or strip a prefix for the suggested names. On PostgreSQL set `DefaultSchema` to the schema you want omitted from attributes (for example `public`) and set `AssemblyName` to the generated project's assembly name.

| Catalog shape | Generated mapping |
| --- | --- |
| Single non-null Guid, string, int or long key | The matching entity base class and physical key column |
| Recognized audit and legacy system columns | Full object with explicit system-column and legacy mappings |
| Other supported table | Lite object with the mapped key and fields |
| Supported column | Tracked C# property with a stable field number and the original physical name |
| Foreign key to a mapped primary key | Reference and optional inverse collection |
| Supported index, length, precision or database-generated key | The corresponding metadata attribute |
| Composite key or unsupported table/key identifier | Report entry and skipped table |
| Unsupported ordinary column | `SkipTable` (default), or `OmitColumn` to generate the remaining class with a comment |
| View | Report entry; map a read-only view explicitly if needed |

Ordinary columns that share a name with an inherited member get a distinct C# name and keep their original physical
column mapping. For example, an ordinary `Version` column can become `Version2` with `[SpoColumn("Version")]`.
When the catalog has the audit columns, the scaffolder can interpret a non-null integer `Version` as the concurrency
counter. If the real counter is `row_version`, set `SystemColumns = new SpoScaffoldSystemColumns { Version = "row_version" }`
in the scaffold options. If the table has no concurrency counter, use a name absent from the table so the ordinary
`Version` column is generated as a field.

Validate the compiled model in `CheckOnly` before writing. In SQLite, built-in audit timestamps use `INTEGER` columns
holding .NET ticks by default. A model configured with the `TextUtc` DateTime format uses `TEXT` columns for those
timestamps. If `CreatedAt` and `ModifiedAt` are text business fields, configure the corresponding `SystemColumns` names
to keep them out of the system-role match or migrate the columns to the model's audit representation.

Read the report before compiling. Review the marked columns and constraints with the database owner.
A database can expose a differently named column through an application-owned view where that is a
better mapping. Keep the registry and pass it back as `ExistingRegistryJson` on the next generation. For scaffolded records the registry matches the physical schema and table within the assembly, keeping the registered class name, entity ID and field numbers. New tables get free class names. Older files without physical bindings are upgraded on an unambiguous regeneration; a partial set of colliding legacy class names requires a manual mapping. The upgrade matches by class name and looks only at the tables you select. Before you regenerate from such a file, check that each class in it belongs to the table you select, and review the changed registry before you commit it. Upgrade older analyzer/tool builds before committing a file with the new `tableSchema` and `tableName` keys.

Use the generated module to open the existing schema in `CheckOnly` mode. Export and review a
baseline snapshot before adopting it into migrations. Follow the [schema check](existing-databases.md#check-the-schema-instead-of-creating-it)
and [migration baseline](migrations.md#adopt-an-existing-database) instructions.
