using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

[SpoValueType]
public readonly record struct PvAddress([property: SpoField(1)] string? City, [property: SpoField(2)] string? Street);

[SpoEntity("5e0c9a14-2b7d-4c35-9f1e-7a6b3d2c8e11")]
public sealed partial class PvEmployee : SPOBaseObject
{
    [SpoField(1)] public string? Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); }
    [SpoField(2)] public PvAddress Address { get => GetPropertyValue(nameof(Address), ref field); set => SetPropertyValue(nameof(Address), ref field, value); }
}

public sealed class PvModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [PvEmployee.SpoMetadata];
}

/// <summary>A protected property that holds a complex value needs a member grant like any other protected field.</summary>
public abstract class ProtectedValueTypeTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    [ConformanceFact]
    public async Task AProtectedComplexValueNeedsAMemberGrant()
    {
        var definition = new SpoModelBuilder().UseSecurity(o =>
        {
            o.ExternalIdentity();
            o.ProtectField<PvEmployee>(e => e.Address);
            o.Roles(r =>
            {
                r.Add("Pv.Clerk").Allow<PvEmployee>(SpoOperations.Read | SpoOperations.Write);
                r.Add("Pv.Manager").Allow<PvEmployee>(SpoOperations.Read | SpoOperations.Write)
                    .AllowField<PvEmployee>(e => e.Address, SpoOperations.Read | SpoOperations.Write);
            });
        }).AddModule<PvModule>().Define();
        var provider = NewProvider();
        var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        using var layers = (IDisposable)factory;
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);
        using (var system = factory.CreateSystemObjectSpace("test"))
        {
            var created = system.CreateObject<PvEmployee>();
            (created.Name, created.Address) = ("Ann", new PvAddress("hidden", "street"));
            await system.CommitChangesAsync();
        }
        SpoSecurityContext As(string role) => security.CreateContext(new SpoExternalIdentity { UserId = "u-" + role, Roles = [role] });
        ISpoObjectSpace Open(string role) => factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = As(role) });

        using (var space = Open("Pv.Clerk"))
        {
            var seen = space.Query<PvEmployee>().Single();
            Assert.Equal("Ann", seen.Name);
            Assert.Throws<SpoFieldNotGrantedException>(() => seen.Address);
            Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<PvEmployee>().Count(e => e.Address.City == "hidden"));
            seen.Address = new PvAddress("set", null);
            Assert.False(await security.CanAsync(As("Pv.Clerk"), SpoOperations.Write, seen));
            var denied = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
            Assert.Equal("spo.security.field-not-granted", denied.ReasonCode);
        }
        using (var space = Open("Pv.Manager"))
        {
            var seen = space.Query<PvEmployee>().Single();
            Assert.Equal(new PvAddress("hidden", "street"), seen.Address);
            seen.Address = new PvAddress("moved", "street");
            await space.CommitChangesAsync();
        }
        using var check = factory.CreateSystemObjectSpace("test");
        Assert.Equal("moved", check.Query<PvEmployee>().Single().Address.City);
    }
}
