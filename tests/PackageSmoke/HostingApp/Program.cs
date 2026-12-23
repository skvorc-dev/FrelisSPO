using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Hosting;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Client;
using Frelis.SPO.Security;
using Frelis.SPO.Security.AspNetCore;

var modules = new[]
{
    typeof(SpoMiddleTierOptions).Assembly.GetName().Name,
    typeof(SpoMiddleTierClientOptions).Assembly.GetName().Name,
    typeof(SpoSecurityOptions).Assembly.GetName().Name,
    typeof(SpoAuthenticationOptions).Assembly.GetName().Name,
};
Console.WriteLine($"Restored optional modules: {string.Join(", ", modules)}.");

#if SPO_RELEASE_PREREQUISITES
var tooling = System.Reflection.Assembly.Load("Frelis.SPO.Tooling");
var conformance = typeof(Frelis.SPO.Tests.Conformance.ProviderFixture).Assembly;
Console.WriteLine($"Restored release test and tooling packages: {tooling.GetName().Name}, {conformance.GetName().Name}.");
#endif

// The data layer comes from configuration only: the application names the provider by its key (D-85).
var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
{
    ["Spo:Database"] = "sqlite",
    ["Spo:ConnectionString"] = "Data Source=:memory:",
    ["Spo:SchemaMode"] = "CreateOrCheck",
});
builder.Services.AddSpo(new SpoModelBuilder().AddModule<HostingSmokeModule>().Define(), builder.Configuration);
using var host = builder.Build();

// The startup check activates the layer here: a wrong schema would throw.
await host.StartAsync();
var id = Guid.Empty;
await using (var scope = host.Services.CreateAsyncScope())
{
    var space = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
    var note = space.CreateObject<HostedNote>();
    note.Text = "hosted";
    await space.CommitChangesAsync();
    id = note.Id;
}

await using (var scope = host.Services.CreateAsyncScope())
{
    var space = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
    if ((await space.GetObjectByKeyAsync<HostedNote>(id))?.Text != "hosted")
    {
        Console.Error.WriteLine("Hosting package smoke test failed: the row was not read back in a new scope.");
        return 1;
    }
}

await host.StopAsync();
Console.WriteLine("Hosting package smoke test passed: AddSpo from configuration, host started, one row saved and read in two scopes.");
return 0;

[SpoEntity("01a1e5c0-3f7a-7d21-8c4b-2e9f6a0b1d38")]
public partial class HostedNote : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

public sealed class HostingSmokeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HostedNote.SpoMetadata];
}
