# Frelis.SPO.MiddleTier

Serve selected ObjectSpace operations over HTTP using the host's authenticated identity. Development pre-release for .NET 10.
[Read the guide](https://spo.frelis.dev/middle-tier.html#set-up-the-server).

Add this version from your local feed with `dotnet add package Frelis.SPO.MiddleTier --version {version} --no-restore`, then restore using the feed.
Start with an ASP.NET Core builder (`web` below) that registers SPO and authentication, then import `Frelis.SPO.MiddleTier` and expose a model type for reads.

```csharp
web.Services.AddSpoMiddleTier(o => o
    .Expose<Product>(SpoRemoteAccess.Read)
    .MapIdentity(user => user.FindFirstValue("sub") is { } id
        ? new SpoRemoteIdentity { UserId = id }
        : null));

var app = web.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapSpoMiddleTier("/spo");
```
