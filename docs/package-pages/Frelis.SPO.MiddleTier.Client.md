# Frelis.SPO.MiddleTier.Client

Use a remote ObjectSpace from a .NET client with the server's model. Development pre-release for .NET 10.
[Read the guide](https://spo.frelis.dev/middle-tier.html#set-up-the-client).

Add this version from your local feed with `dotnet add package Frelis.SPO.MiddleTier.Client --version {version} --no-restore`, then restore using the feed.
Register an HTTPS endpoint, the shared model `definition` and supply the bearer token from your sign-in.

```csharp
using Frelis.SPO.MiddleTier.Client;
using Microsoft.Extensions.DependencyInjection;

var token = Environment.GetEnvironmentVariable("SPO_BEARER_TOKEN");
services.AddSpoMiddleTierClient(definition, o =>
{
    o.BaseAddress = new Uri("https://orders.example.com/spo/");
    o.AccessToken = (_, _) => ValueTask.FromResult<string?>(token);
});
await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var factory = scope.ServiceProvider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
await using var space = await factory.CreateObjectSpaceAsync();
```
