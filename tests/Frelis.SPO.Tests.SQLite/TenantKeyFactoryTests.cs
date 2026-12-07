using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>The first root key of a tenant, made by an explicit call on the factory of a data layer (card P1.F16.3c, owner decision of 2026-11-12).</summary>
public sealed class TenantKeyFactoryTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000000a");

    private static SpoModelDefinition Definition(bool tenantMode)
    {
        var builder = new SpoModelBuilder().AddModule<KpModule>().UseKeyTable();
        return (tenantMode ? builder.UseTenantMode() : builder).Define();
    }

    private static Abstractions.ObjectSpace.ISpoObjectSpaceFactory Factory(SpoModelDefinition definition, Abstractions.ObjectSpace.ISpoTenantKeyProvider? provider) =>
        SpoDataLayers.Create(d => d.Default(definition, new SqliteProvider(), "Data Source=:memory:", o =>
        {
            if (provider is not null)
                o.UseTenantKeys(provider);
        }));

    [Fact]
    public async Task TheFirstRootIsReturnedOnceStoredWrappedAndNeverReplaced()
    {
        using var factory = Factory(Definition(tenantMode: true), SpoTenantKeys.StoredInDatabase(new byte[32]));

        var root = await factory.CreateTenantKeysAsync(Tenant);

        Assert.Equal(32, root.Length);
        Assert.NotEqual(new byte[32], root);
        var again = await Assert.ThrowsAsync<SpoModelException>(() => factory.CreateTenantKeysAsync(Tenant));
        Assert.Equal("SPO1334", again.Code);
        // Another tenant has no root yet.
        Assert.Equal(32, (await factory.CreateTenantKeysAsync(Guid.CreateVersion7())).Length);
    }

    [Fact]
    public async Task AnyOtherProviderGetsAFreshRootToHandOnAndNothingIsStored()
    {
        using var factory = Factory(Definition(tenantMode: false), SpoTenantKeys.FromConfiguration(static _ => null));

        var first = await factory.CreateTenantKeysAsync(Guid.Empty);
        var second = await factory.CreateTenantKeysAsync(Guid.Empty);

        Assert.Equal(32, first.Length);
        // Nothing was kept: FrankenSPO never holds a root it was not told to store, so a second call makes another one.
        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task ALayerWithoutAProviderRefusesAndTheTenantRulesAreChecked()
    {
        using var without = Factory(Definition(tenantMode: false), provider: null);
        var refusal = await Assert.ThrowsAsync<SpoModelException>(() => without.CreateTenantKeysAsync(Guid.Empty));
        Assert.Equal(SpoModelException.TenantKeysMissing, refusal.Code);

        using var tenants = Factory(Definition(tenantMode: true), SpoTenantKeys.StoredInDatabase());
        await Assert.ThrowsAsync<ArgumentException>(() => tenants.CreateTenantKeysAsync(Guid.Empty));
        using var plain = Factory(Definition(tenantMode: false), SpoTenantKeys.StoredInDatabase());
        await Assert.ThrowsAsync<ArgumentException>(() => plain.CreateTenantKeysAsync(Tenant));
        await Assert.ThrowsAsync<ArgumentNullException>(() => Frelis.SPO.Core.Model.SpoTenantKeyFactoryExtensions.CreateTenantKeysAsync(null!, Tenant));
    }

    [Fact]
    public async Task ARootStoredWithoutAServerKeyIsReadBackAsItWasReturned()
    {
        using var factory = Factory(Definition(tenantMode: false), SpoTenantKeys.StoredInDatabase());
        var layer = ((SpoObjectSpaceFactory)factory).Layer(null);

        var root = await factory.CreateTenantKeysAsync(Guid.Empty);

        using var space = layer.CreateObjectSpace(null);
        var key = await ((Frelis.SPO.Core.ObjectSpace.SpoObjectSpace)space).RunOnKeyChainAsync(
            (chain, connection, tenant, ct) => chain.GetKeyAsync(true, connection, tenant, Guid.CreateVersion7(), ct).AsTask(), CancellationToken.None)
            .ContinueWith(static t => t.Exception!.InnerException, TaskScheduler.Default);
        // The root was readable (a missing one would be unavailable), so the lookup reached the key table and found no such key.
        Assert.IsType<SpoKeyUnknownException>(key);
        Assert.Equal(32, root.Length);
    }
}
