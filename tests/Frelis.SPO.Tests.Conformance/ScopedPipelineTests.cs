using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A role that users hold (many-to-many); marked, so a commit that changes it tells the security-change sinks.</summary>
[SpoSecurityRelevant]
[SpoEntity("3e8a1c5d-7b2f-4a96-b0d4-5c1e9f7a2b01")]
public partial class SpRole : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("SpRole-Members")] public partial SpoCollection<SpMember> Members { get; }
}

/// <summary>A member with an amount; the read filter of the tests hides members of 100 or more.</summary>
[SpoEntity("3e8a1c5d-7b2f-4a96-b0d4-5c1e9f7a2b02")]
public partial class SpMember : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }

    [SpoAssociation("SpRole-Members")] public partial SpoCollection<SpRole> Roles { get; }
}

public sealed class ScopedPipelineModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SpRole.SpoMetadata, SpMember.SpoMetadata];
}

/// <summary>
/// Card P1.F10.11b: a plan of <c>FindObject</c> made under one scope is not used under another, and a commit that changes only link rows
/// of a many-to-many association gets the write gate's reference rule and tells the security-change sinks.
/// </summary>
public abstract class ScopedPipelineTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-0000000004a1");
    private static readonly Guid TenantB = new("0195f3a0-0000-7000-8000-0000000004b2");

    private const string Admin = "admin";

    private sealed class HideBig : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == SpMember.SpoMetadata.ClrName && operation == SpoOperation.Read && context.UserId != Admin
                ? SpoFilter.FromLambda<SpMember>(x => x.Amount < 100) : null;
    }

    private sealed class Sink : ISpoSecurityChangeSink
    {
        public List<string[]> Calls { get; } = [];

        public void SecurityDataChanged(Guid? tenantId, IReadOnlyList<EntityMetadata> types) => Calls.Add([.. types.Select(t => t.ClrName)]);
    }

    private ISpoObjectSpaceFactory Factory(bool tenantMode, Action<SpoDataLayerOptions>? more = null)
    {
        var builder = new SpoModelBuilder().AddModule<ScopedPipelineModule>();
        var definition = (tenantMode ? builder.UseTenantMode() : builder).Define();
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        return SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o => more?.Invoke(o)));
    }

    private static ISpoObjectSpace Open(ISpoObjectSpaceFactory factory, Guid? tenant, string? user = null) =>
        factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => (b.TenantId, b.UserId) = (tenant, user)) });

    [ConformanceFact]
    public void AWarmFindObjectPlanOfOneTenantReturnsOnlyTheRowsOfTheNext()
    {
        using var factory = Factory(tenantMode: true);
        foreach (var (tenant, name) in new[] { (TenantA, "a"), (TenantB, "b") })
        {
            using var space = Open(factory, tenant);
            var member = space.CreateObject<SpMember>(1);
            (member.Name, member.Amount) = (name, 5);
            space.CommitChanges();
        }

        using var a = Open(factory, TenantA);
        Assert.Equal("a", a.FindObject<SpMember>(x => x.Amount == 5)!.Name);
        using var b = Open(factory, TenantB);
        Assert.Equal("b", b.FindObject<SpMember>(x => x.Amount == 5)!.Name);
        // The same shape, warm, with a value only the other tenant has.
        using var otherTenant = Open(factory, TenantA);
        using var stranger = Open(factory, Guid.CreateVersion7());
        Assert.Null(otherTenant.FindObject<SpMember>(x => x.Amount == 6));
        Assert.Null(stranger.FindObject<SpMember>(x => x.Amount == 5));
    }

    [ConformanceFact]
    public void AWarmFindObjectPlanOfAnUnfilteredContextIsNotUsedByAFilteredOne()
    {
        using var factory = Factory(tenantMode: false, o => o.UseQueryFilter(new HideBig()));
        using (var seed = Open(factory, null, Admin))
        {
            seed.CreateObject<SpMember>(1).Amount = 500;
            seed.CommitChanges();
        }
        for (var round = 0; round < 2; round++)
        {
            using (var admin = Open(factory, null, Admin))
                Assert.NotNull(admin.FindObject<SpMember>(x => x.Amount == 500));
            using (var user = Open(factory, null, "user"))
                Assert.Null(user.FindObject<SpMember>(x => x.Amount == 500));
        }
    }

    [ConformanceFact]
    public void ACommitThatOnlyChangesLinkRowsTellsTheSecurityChangeSink()
    {
        var sink = new Sink();
        using var factory = Factory(tenantMode: false, o => o.UseSecurityChangeSink(sink));
        using var space = Open(factory, null);
        var role = space.CreateObject<SpRole>(1);
        var member = space.CreateObject<SpMember>(1);
        space.CommitChanges();
        Assert.Single(sink.Calls);

        role.Members.Add(member);
        space.CommitChanges();
        Assert.Equal(2, sink.Calls.Count);
        Assert.Equal([SpRole.SpoMetadata.ClrName], sink.Calls[1]);

        role.Members.Remove(member);
        space.CommitChanges();
        Assert.Equal(3, sink.Calls.Count);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUncertainPlainCommitTellsTheSecurityChangeSink(bool async)
    {
        var sink = new Sink();
        var definition = new SpoModelBuilder().AddModule<ScopedPipelineModule>().Define();
        var provider = new CommitFaultProvider(NewProvider(), null, () => throw new IOException("commit acknowledgement lost"));
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, o => o.UseSecurityChangeSink(sink)));
        using var space = Open(factory, null);
        space.CreateObject<SpRole>(1).Name = "role";
        space.CreateObject<SpMember>(1).Name = "member";

        var error = async
            ? await Assert.ThrowsAsync<SpoCommitUncertainException>(() => space.CommitChangesAsync())
            : Assert.Throws<SpoCommitUncertainException>(space.CommitChanges);
        Assert.IsType<IOException>(error.InnerException);
        Assert.Equal([SpRole.SpoMetadata.ClrName], Assert.Single(sink.Calls));
    }

    [ConformanceFact]
    public void ALinkToARowTheContextCannotReadIsRefusedLikeAReference()
    {
        using var plain = Factory(tenantMode: false);
        using (var seed = Open(plain, null))
        {
            seed.CreateObject<SpRole>(1).Name = "r";
            seed.CreateObject<SpMember>(1).Amount = 500; // hidden by the filter below
            seed.CreateObject<SpMember>(2).Amount = 5;
            seed.CommitChanges();
        }
        using var filtered = Factory(tenantMode: false, o => o.UseQueryFilter(new HideBig()));
        using var space = Open(filtered, null);
        var role = space.GetObjectByKey<SpRole>(1)!;
        var visible = space.GetObjectByKey<SpMember>(2)!;
        role.Members.Add(visible);
        space.CommitChanges();

        // A hidden member can only be tracked here as a new object, which is checked in memory.
        var hidden = space.CreateObject<SpMember>(3);
        hidden.Amount = 900;
        space.CommitChanges();
        role.Members.Add(hidden);
        var denied = Assert.Throws<SpoAccessDeniedException>(space.CommitChanges);
        Assert.Equal(SpoAccessDeniedException.ReferenceNotReadable, denied.ReasonCode);
    }
}
