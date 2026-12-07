using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Hosting;
using Frelis.SPO.Provider.SQLite;
using Xunit;

namespace Frelis.SPO.Tests.Hosting;

/// <summary>The scoped ObjectSpace of a layer resolved at run time resolves the request's tenant (card P1.F10.13).</summary>
public sealed class ResolvedLayerScopeTests
{
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-00000000a113");
    private static readonly Guid TenantB = new("0195f3a0-0000-7000-8000-00000000b113");

    /// <summary>The request's tenant, set by the request pipeline in a real host.</summary>
    private sealed class CurrentTenant
    {
        public Guid Id { get; set; }
    }

    private sealed class FileResolver(IReadOnlyDictionary<Guid, TempDatabase> databases) : ISpoDataLayerResolver
    {
        private int calls;

        public int Calls => Volatile.Read(ref calls);

        public SpoDataLayerTarget Resolve(SpoDataLayerRequest request)
        {
            Interlocked.Increment(ref calls);
            var tenant = request.TargetKey is { } key ? Guid.Parse(key) : request.Context.TenantId!.Value;
            return SpoDataLayerTarget.FromFactory(tenant.ToString(), new SqliteProviderFactory(),
                SpoProviderSettings.FromConnectionString(databases[tenant].ConnectionString));
        }
    }

    private static int Count(TempDatabase db)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM \"HsNote\"";
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task TwoRequestsOfTwoTenantsInParallelResolveTheirOwnDatabaseAndNeverShareALayer()
    {
        using var dbA = new TempDatabase("a");
        using var dbB = new TempDatabase("b");
        var resolver = new FileResolver(new Dictionary<Guid, TempDatabase> { [TenantA] = dbA, [TenantB] = dbB });
        var services = new ServiceCollection()
            .AddScoped<CurrentTenant>()
            .AddSpo(HostingModel.Definition(), o => o
                .UseResolver(_ => resolver)
                .UseScopeContext(sp => SpoExecutionContext.Create(b => b.TenantId = sp.GetRequiredService<CurrentTenant>().Id)));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var factory = provider.GetRequiredService<ISpoObjectSpaceFactory>();

        // The startup activation leaves the resolved layer out: no resolver call, no database touched.
        await factory.ActivateAsync();
        Assert.Equal(0, resolver.Calls);

        using var start = new ManualResetEventSlim();
        async Task<ISpoObjectSpace> Request(Guid tenant, int notes)
        {
            start.Wait();
            await using var scope = provider.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<CurrentTenant>().Id = tenant;
            var space = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
            for (var i = 0; i < notes; i++)
                space.CreateObject<HsNote>().Text = tenant + "/" + i;
            await space.CommitChangesAsync();
            Assert.Equal(notes, await space.Query<HsNote>().CountAsync());
            return space;
        }

        var a = Task.Run(() => Request(TenantA, 1));
        var b = Task.Run(() => Request(TenantB, 2));
        start.Set();
        await Task.WhenAll(a, b);

        Assert.Equal(1, Count(dbA));
        Assert.Equal(2, Count(dbB));
        var resolved = ((SpoObjectSpaceFactory)factory).Resolved(null);
        var layerA = resolved.Active(TenantA.ToString());
        var layerB = resolved.Active(TenantB.ToString());
        Assert.NotNull(layerA);
        Assert.NotNull(layerB);
        Assert.NotSame(layerA, layerB);
    }

    [Fact]
    public void AResolvedLayerThatAlsoNamesADatabaseIsRefusedWhenTheFactoryIsBuilt()
    {
        using var db = new TempDatabase();
        var services = new ServiceCollection().AddSpo(HostingModel.Definition(), o =>
        {
            (o.Database, o.ConnectionString) = ("sqlite", db.ConnectionString);
            o.UseResolver(_ => new FileResolver(new Dictionary<Guid, TempDatabase>()));
        });
        using var provider = services.BuildServiceProvider();

        var error = Assert.Throws<ArgumentException>(() => provider.GetRequiredService<ISpoObjectSpaceFactory>());
        Assert.DoesNotContain(db.Path, error.Message, StringComparison.Ordinal);
    }
}
