# Frelis.SPO.Provider.SqlServer

Connect a direct data layer to SQL Server 2022 or newer through SqlClient. Development pre-release for .NET 10.
[Read the guide](https://spo.frelis.dev/sql-server.html).

Add this version from your local feed with `dotnet add package Frelis.SPO.Provider.SqlServer --version {version} --no-restore`, then restore using the feed.
Set `connectionString` from configuration and use it on your `SpoDataLayerOptions options`. Configure snapshot settings first.

```csharp
using Frelis.SPO.Provider.SqlServer;

options.UseSqlServer(connectionString, sql => sql.Schema = "app");
```
