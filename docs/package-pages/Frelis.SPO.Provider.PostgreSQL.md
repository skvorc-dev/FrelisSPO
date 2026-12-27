# Frelis.SPO.Provider.PostgreSQL

Connect a direct data layer to PostgreSQL through Npgsql. Development pre-release for .NET 10.
[Read the guide](https://spo.frelis.dev/postgresql.html).

Add this version from your local feed with `dotnet add package Frelis.SPO.Provider.PostgreSQL --version {version} --no-restore`, then restore using the feed.
Set `connectionString` from your application configuration and use it on your `SpoDataLayerOptions options`.

```csharp
using Frelis.SPO.Provider.PostgreSQL;

options.UsePostgreSql(connectionString);
```
