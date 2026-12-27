# Frelis.SPO

SQLite ObjectSpace, model activation and source generator in one dependency. Development pre-release for .NET 10.
[Read the guide](https://spo.frelis.dev/first-steps.html).

Add this version from your local feed with `dotnet add package Frelis.SPO --version {version} --no-restore`, then restore using the feed.
Register your generated model module, then open a space against a SQLite file.

```csharp
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;

var definition = new SpoModelBuilder().AddModule<ShopModule>().Define();
await using var factory = SpoDataLayers.Create(d => d.Default(definition, o => o.UseSqlite("Data Source=notes.db")));
using var space = factory.CreateObjectSpace();
```
