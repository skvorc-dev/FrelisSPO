# Frelis SPO templates

Generate a SQLite console app or model items. Development pre-release for .NET 10.
[Read the guide](https://spo.frelis.dev/tooling.html#start-with-a-template).

Install the packed templates with `dotnet new install ./Frelis.SPO.Templates.{version}.nupkg`.

| Template | Example |
|---|---|
| SQLite console application | `dotnet new spo-app -n Notes` |
| Entity in an existing project | `dotnet new spo-entity -n Note --base lite --key long` |
| Module in an existing project | `dotnet new spo-module -n Sales` |

The console application references the matching versions of Core and the SQLite provider. Make those packages available
to restore, then run `dotnet run --project Notes` to save and reload a note in `Notes.db` in the working directory.
The module class and the database file take the project's name: `-n My.Notes` gives `My_NotesModule` and `My_Notes.db`.
The example entity is `TextNote`.

In a project that references Core, the item templates create source files in the chosen output directory. A class is
in the global namespace unless you pass `--namespace`, for example `dotnet new spo-entity -n Tag --namespace Notes`. Register entity metadata in the module's `Entities` list, and register the module with
`SpoModelBuilder.AddModule<T>()`.

Quote project or item names that contain spaces. Generated C# identifiers can differ from the filenames.
Before registering an entity, check that its class name uses ASCII letters, digits and underscores and begins
with a letter or underscore. If the class name needs changing, rename its references as well.

The default entity uses `SPOBaseObject` and a Guid key. The `--base` choices are `base`, `lite` and `full`.
The `--key` choices are `guid`, `string`, `int` and `long`. For a non-Guid key, `base` uses the corresponding
`SPOObject<TKey>`. The template engine generates a random entity GUID. The **Assign a new entity ID** code fix creates
a version-7 entity GUID with a timestamp.

The app includes a `spo-ids.json` registry with `SpoIdRegistry` set to `Enforce`. The entity item adds a source file.
Use the **Synchronize registry** action on the missing-record diagnostic to record it in an existing registry.
