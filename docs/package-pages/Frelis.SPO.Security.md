# Frelis.SPO.Security

Add model-level roles and access rules for built-in or external identities. Development pre-release for .NET 10.
[Read the guide](https://spo.frelis.dev/security.html).

Add this version from your local feed with `dotnet add package Frelis.SPO.Security --version {version} --no-restore`, then restore using the feed.
Use your own generated module and map the external identity before opening a user space.

```csharp
using Frelis.SPO.Core.Model;
using Frelis.SPO.Security;

var definition = new SpoModelBuilder()
    .AddModule<ShopModule>()
    .UseSecurity(o => o.ExternalIdentity())
    .Define();
```
