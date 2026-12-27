# Frelis.SPO.Core

Activate models and use the ObjectSpace. Includes the C# source generator. Development pre-release for .NET 10.
[Read the guide](https://spo.frelis.dev/configuration.html).

Add this version from your local feed with `dotnet add package Frelis.SPO.Core --version {version} --no-restore`, then restore using the feed.
Define a model from its generated module. Add a provider package to open a database.

```csharp
using Frelis.SPO.Core.Model;

var definition = new SpoModelBuilder().AddModule<ShopModule>().Define();
```
