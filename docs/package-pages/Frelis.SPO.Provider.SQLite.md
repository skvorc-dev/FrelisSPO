# Frelis.SPO.Provider.SQLite

Use SQLite with a local database file. Development pre-release for .NET 10.
[Read the guide](https://spo.frelis.dev/first-steps.html).

Add this version from your local feed with `dotnet add package Frelis.SPO.Provider.SQLite --version {version} --no-restore`, then restore using the feed.
Configure the connection on your `SpoDataLayerOptions options`.

```csharp
using Frelis.SPO.Provider.SQLite;

options.UseSqlite("Data Source=notes.db");
```
