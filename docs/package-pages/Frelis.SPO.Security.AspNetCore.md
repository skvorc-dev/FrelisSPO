# Frelis.SPO.Security.AspNetCore

Hand an authenticated ASP.NET Core identity to a scoped SPO security context. Development pre-release for .NET 10.
[Read the guide](https://spo.frelis.dev/security.html#aspnet-core-in-built-in-mode).

Add this version from your local feed with `dotnet add package Frelis.SPO.Security.AspNetCore --version {version} --no-restore`, then restore using the feed.
With an authenticated host, a registered built-in security model and sign-in endpoints outside this middleware, use the built-in identity mapping on your web application builder (`web` below). Import `Frelis.SPO.Security.AspNetCore`.

```csharp
web.Services.AddSpoAuthentication(o => o.BuiltInIdentity(SpoBuiltInIdentity.FromPrincipal));
var app = web.Build();
app.UseAuthentication();
app.UseSpoAuthentication();
```
