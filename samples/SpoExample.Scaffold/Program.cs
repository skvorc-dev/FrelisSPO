using Frelis.SPO.Tooling;
using Microsoft.Data.Sqlite;

if (args.Length != 2 && !(args.Length == 3 && args[2] == "--demo"))
{
    Console.Error.WriteLine("Usage: SpoExample.Scaffold DATABASE.sqlite OUTPUT-DIRECTORY [--demo]");
    return 2;
}

var databasePath = Path.GetFullPath(args[0]);
var destination = Path.GetFullPath(args[1]);
if (args.Length == 3)
{
    if (File.Exists(databasePath))
    {
        Console.Error.WriteLine("Choose a new file for the demo database.");
        return 2;
    }

    var createSettings = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false };
    await using var setup = new SqliteConnection(createSettings.ToString());
    await setup.OpenAsync();
    await using var schema = setup.CreateCommand();
    schema.CommandText = """
        CREATE TABLE customer (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            display_name TEXT NOT NULL
        );
        CREATE TABLE invoice (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            customer_id INTEGER NOT NULL REFERENCES customer(id),
            line_count INTEGER NOT NULL
        );
        CREATE INDEX ix_invoice_customer ON invoice(customer_id);
        """;
    await schema.ExecuteNonQueryAsync();
}

var readSettings = new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly };
await using var database = new SqliteConnection(readSettings.ToString());
await database.OpenAsync();
var catalog = await new SpoSqliteCatalogReader().ReadAsync(database);

var registry = Path.Combine(destination, "spo-ids.json");
var source = SpoScaffolder.Generate(catalog, new SpoEntityScaffoldOptions
{
    Namespace = "Scaffolded",
    AssemblyName = "SpoExample.Scaffold.Verify",
    IncludeInverseCollections = true,
    ExistingRegistryJson = File.Exists(registry) ? await File.ReadAllTextAsync(registry) : null,
});
Directory.CreateDirectory(destination);
foreach (var (name, text) in source.Files)
    await File.WriteAllTextAsync(Path.Combine(destination, name), text);
await File.WriteAllTextAsync(registry, source.RegistryJson);

foreach (var issue in source.Report.Issues)
{
    var location = issue.Column is null ? $"{issue.Schema}.{issue.Table}" : $"{issue.Schema}.{issue.Table}.{issue.Column}";
    Console.WriteLine($"{location} — {issue.Reason}");
}
Console.WriteLine($"Wrote {source.Files.Count} source files and the identifier registry to {destination}.");
return 0;
