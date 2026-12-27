# Frelis.SPO.Tooling

Inspect an existing SQLite or PostgreSQL catalog and generate a persistent model. Development pre-release for .NET 10.
[Read the guide](https://spo.frelis.dev/tooling.html#scaffold-source-from-an-existing-database).

Add this version from your local feed with `dotnet add package Frelis.SPO.Tooling --version {version} --no-restore`, then restore using the feed.
Read a SQLite database catalog and generate source and registry content in memory.

```csharp
using Frelis.SPO.Tooling;
using Microsoft.Data.Sqlite;

await using var connection = new SqliteConnection("Data Source=existing.sqlite;Mode=ReadOnly");
await connection.OpenAsync();
var catalog = await new SpoSqliteCatalogReader().ReadAsync(connection);
var result = SpoScaffolder.Generate(catalog);
```
