# Frelis.SPO.Hosting

Register a factory and a scoped ObjectSpace with Microsoft.Extensions.DependencyInjection. Development pre-release for .NET 10.
[Read the guide](https://spo.frelis.dev/configuration.html).

Add this version from your local feed with `dotnet add package Frelis.SPO.Hosting --version {version} --no-restore`, then restore using the feed.
In your service collection, pass the model `definition` and reference the chosen provider.

```csharp
using Frelis.SPO.Hosting;

services.AddSpo(definition, o =>
{
    o.Database = "sqlite";
    o.ConnectionString = "Data Source=notes.db";
});
```
