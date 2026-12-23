using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

/// <summary>
/// A commit refused because a data subject's processing is restricted or the subject is erased throws the same exception through a middle tier as
/// locally (D-94, SPO1482 and SPO1481), and the client's objects keep their unsaved state.
/// </summary>
public abstract class RemoteSubjectRefusalTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    // Each model caches a tenant's restricted and erased subjects for a short interval of its clock; advancing it makes a change seen at once.
    private sealed class FixedClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance() => now += TimeSpan.FromMinutes(1);
    }

    private readonly FixedClock clock = new();

    private sealed class FixedRoot(byte[] root) : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => root;
        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>(root);
    }

    private sealed class AllowAllAuditAccess : ISpoAuditAccess
    {
        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private SpoModelDefinition Define() =>
        new SpoModelBuilder()
            .UseTimeProvider(clock)
            .AddModule<SubjectEraseModule>()
            .UseTenantMode()
            .UseCompanyMode()
            .UseAudit(SpoAuditLevel.Values, a => a.NoSeals())
            .Define();

    private static void Configure(SpoDataLayerOptions options)
    {
        options.AllowSystemObjectSpace = true;
        options.UseTenantKeys(new FixedRoot([.. Enumerable.Range(1, 32).Select(static i => (byte)i)]));
        options.UseAuditAccess(new AllowAllAuditAccess());
    }

    // The remote factory (system ObjectSpaces local, as its setup) and a local one over the same database, which is the oracle.
    private (ISpoObjectSpaceFactory Remote, ISpoObjectSpaceFactory Local) Factories()
    {
        var definition = Define();
        var remote = Db.CreateFactory(definition, Configure);
        var provider = NewProvider();
        var local = SpoDataLayers.Create(d => d.Default(definition.WithRemoteRequestLog(), provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, Configure));
        return (remote, local);
    }

    private static SpoObjectSpaceOptions UserOptions(Guid tenant, Guid company) =>
        new() { Context = SpoExecutionContext.Create(c => { c.UserId = "clerk"; c.TenantId = tenant; c.CurrentCompanyId = company; }) };

    private static async Task<(Guid Person, Guid Order)> SeedAsync(ISpoObjectSpaceFactory factory, SpoObjectSpaceOptions options)
    {
        using var space = factory.CreateObjectSpace(options);
        var person = space.CreateObject<ErasePerson>();
        person.FullName = "Alice Example";
        person.Status = "active";
        var order = space.CreateObject<EraseOrder>();
        order.Person = person;
        order.Total = 10;
        await space.CommitChangesAsync();
        return (person.Id, order.Id);
    }

    private static async Task<(SpoSubjectRestrictedException Error, ISpoObjectSpace Space, EraseOrder Order)> RefuseAsync(
        ISpoObjectSpaceFactory factory, SpoObjectSpaceOptions options, Guid orderId, bool delete)
    {
        var space = factory.CreateObjectSpace(options);
        var order = (await space.GetObjectByKeyAsync<EraseOrder>(new SpoKeyValue(orderId)))!;
        if (delete)
            space.Delete(order);
        else
            order.Total = 999;
        return (await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.CommitChangesAsync()), space, order);
    }

    [ConformanceFact]
    public async Task ARemoteCommitOnARestrictedPersonsRowIsRefusedAsLocallyAndKeepsTheChange()
    {
        var (remote, local) = Factories();
        using var remoteFactory = remote;
        using var localFactory = local;
        var tenant = Guid.CreateVersion7();
        var options = UserOptions(tenant, Guid.CreateVersion7());
        var (personId, orderId) = await SeedAsync(remote, options);
        using (var system = remote.CreateSystemObjectSpace("restrict", SpoTenantScope.ForTenant(tenant)))
            Assert.True(await system.PersonalData.RestrictSubjectAsync<ErasePerson>(new SpoKeyValue(personId), "request"));
        clock.Advance();

        foreach (var delete in new[] { false, true })
        {
            var (expected, localSpace, _) = await RefuseAsync(local, options, orderId, delete);
            var (actual, remoteSpace, order) = await RefuseAsync(remote, options, orderId, delete);
            using (localSpace)
            using (remoteSpace)
            {
                Assert.True(Assert.IsType<SpoObjectSpace>(remoteSpace).IsRemote);
                Assert.Equal((expected.Code, expected.Entity, expected.Operation, expected.SubjectEntity),
                    (actual.Code, actual.Entity, actual.Operation, actual.SubjectEntity));
                Assert.Equal(delete ? SpoWriteOperation.Delete : SpoWriteOperation.Update, actual.Operation);
                Assert.True(remoteSpace.IsModified);
                Assert.Equal(delete ? 10 : 999, order.Total);
            }
        }

        // The change the refused commit kept is written once the restriction is lifted.
        var (_, kept, _) = await RefuseAsync(remote, options, orderId, delete: false);
        using (kept)
        {
            using (var system = remote.CreateSystemObjectSpace("lift", SpoTenantScope.ForTenant(tenant)))
                Assert.True(await system.PersonalData.LiftRestrictionAsync<ErasePerson>(new SpoKeyValue(personId), "request withdrawn"));
            clock.Advance();
            await kept.CommitChangesAsync();
            Assert.False(kept.IsModified);
        }
        using var fresh = local.CreateObjectSpace(options);
        Assert.Equal(999, (await fresh.GetObjectByKeyAsync<EraseOrder>(new SpoKeyValue(orderId)))!.Total);
    }

    [ConformanceFact]
    public async Task ARemoteCommitOfAnErasedPersonsFieldIsRefusedAsLocallyAndKeepsTheChange()
    {
        var (remote, local) = Factories();
        using var remoteFactory = remote;
        using var localFactory = local;
        var tenant = Guid.CreateVersion7();
        var options = UserOptions(tenant, Guid.CreateVersion7());
        var (personId, _) = await SeedAsync(remote, options);
        using (var system = remote.CreateSystemObjectSpace("erase", SpoTenantScope.ForTenant(tenant)))
            Assert.False((await system.PersonalData.EraseSubjectAsync<ErasePerson>(new SpoKeyValue(personId), "request")).AlreadyErased);
        clock.Advance();

        using var localSpace = local.CreateObjectSpace(options);
        (await localSpace.GetObjectByKeyAsync<ErasePerson>(new SpoKeyValue(personId)))!.FullName = "Alice Again";
        var expected = await Assert.ThrowsAsync<SpoSubjectErasedException>(() => localSpace.CommitChangesAsync());

        using var space = remote.CreateObjectSpace(options);
        var person = (await space.GetObjectByKeyAsync<ErasePerson>(new SpoKeyValue(personId)))!;
        person.FullName = "Alice Again";
        var actual = await Assert.ThrowsAsync<SpoSubjectErasedException>(() => space.CommitChangesAsync());

        Assert.Equal((expected.Code, expected.Entity, expected.Field, expected.SubjectEntity),
            (actual.Code, actual.Entity, actual.Field, actual.SubjectEntity));
        Assert.Equal(nameof(ErasePerson.FullName), actual.Field);
        Assert.True(space.IsModified);
        Assert.Equal("Alice Again", person.FullName);
    }
}
