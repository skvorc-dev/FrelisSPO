using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>An order with owned parts, tags (many-to-many) and a field that a data rule protects.</summary>
[SpoEntity("5c1d7e90-3a4b-4c25-8d6f-0e1a2b3c4e01")]
public sealed partial class MpOrder : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";

    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }

    [SpoField(3)] public int Margin { get => GetPropertyValue(nameof(Margin), ref field); set => SetPropertyValue(nameof(Margin), ref field, value); }

    [SpoAssociation("MpPart-Order"), SpoAggregated] public partial SpoCollection<MpPart> Parts { get; }

    [SpoAssociation("MpOrder-Tags")] public partial SpoCollection<MpTag> Tags { get; }
}

/// <summary>A part that belongs to its order.</summary>
[SpoEntity("5c1d7e90-3a4b-4c25-8d6f-0e1a2b3c4e02")]
public sealed partial class MpPart : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2), SpoAssociation("MpPart-Order")] public partial MpOrder? Order { get; set; }
}

/// <summary>A tag of orders.</summary>
[SpoEntity("5c1d7e90-3a4b-4c25-8d6f-0e1a2b3c4e03")]
public sealed partial class MpTag : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("MpOrder-Tags")] public partial SpoCollection<MpOrder> Orders { get; }
}

public sealed class MeetingPointModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [MpOrder.SpoMetadata, MpPart.SpoMetadata, MpTag.SpoMetadata];
}

/// <summary>
/// The security package where features meet: owned parts, many-to-many links, soft delete, bulk statements, nested ObjectSpaces and a data-protected
/// field (cards P1.F14 and DOCS.PROOF3, site/security.md). Both modes.
/// </summary>
public abstract class SecurityMeetingPointTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class Env(SpoModelDefinition definition, ISpoObjectSpaceFactory factory, ISpoSecurity security) : IDisposable
    {
        internal SpoModelDefinition Definition { get; } = definition;

        internal ISpoObjectSpaceFactory Factory { get; } = factory;

        internal ISpoSecurity Security { get; } = security;

        public void Dispose() => ((IDisposable)Factory).Dispose();
    }

    private async Task<Env> MakeAsync(SecurityCase shape)
    {
        var definition = new SpoModelBuilder().UseSecurity(o =>
        {
            if (shape == SecurityCase.External)
                o.ExternalIdentity();
            o.Roles(r =>
            {
                r.Add("Mp.Full").Allow<MpOrder>(SpoOperations.All).Allow<MpPart>(SpoOperations.All).Allow<MpTag>(SpoOperations.All);
                r.Add("Mp.OwnerOnly").Allow<MpOrder>(SpoOperations.All).Allow<MpPart>(SpoOperations.Read | SpoOperations.Create | SpoOperations.Write);
                r.Add("Mp.SomeParts").Allow<MpOrder>(SpoOperations.All).Allow<MpPart>(SpoOperations.Read | SpoOperations.Write)
                    .Allow<MpPart>(SpoOperations.Delete, p => p.Name != "locked");
                r.Add("Mp.OrderWriter").Allow<MpOrder>(SpoOperations.Read | SpoOperations.Write).Allow<MpTag>(SpoOperations.Read);
                r.Add("Mp.TagWriter").Allow<MpOrder>(SpoOperations.Read).Allow<MpTag>(SpoOperations.Read | SpoOperations.Write);
                r.Add("Mp.Small").Allow<MpOrder>(SpoOperations.Read)
                    .Allow<MpOrder>(SpoOperations.Write | SpoOperations.Delete | SpoOperations.Purge, o2 => o2.Amount < 100);
                r.Add("Mp.SmallReader").Allow<MpOrder>(SpoOperations.Read | SpoOperations.Write, o2 => o2.Amount < 100);
            });
        }).AddModule<MeetingPointModule>().Define();
        var provider = NewProvider();
        var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);
        using (var space = factory.CreateSystemObjectSpace("test"))
        {
            var protect = space.CreateObject<SpoProtectedField>();
            protect.EntityId = MpOrder.SpoMetadata.Id.Value;
            protect.FieldNumber = 3;
            foreach (var (title, amount) in new[] { ("small", 10), ("big", 500) })
            {
                var order = space.CreateObject<MpOrder>();
                (order.Title, order.Amount, order.Margin) = (title, amount, 7);
                foreach (var name in new[] { "free", "locked" })
                {
                    var part = space.CreateObject<MpPart>();
                    (part.Name, part.Order) = (name, order);
                }
            }
            space.CreateObject<MpTag>().Name = "red";
            await space.CommitChangesAsync();
        }
        return new Env(definition, factory, security);
    }

    private async Task<(SpoSecurityContext Context, Guid? User)> ActorAsync(Env env, SecurityCase shape, params string[] roles)
    {
        if (shape == SecurityCase.External)
            return (env.Security.CreateContext(new SpoExternalIdentity { UserId = "u-" + string.Join('+', roles), Roles = roles }), null);
        using var space = env.Factory.CreateSystemObjectSpace("test");
        var user = space.CreateObject<SpoUser>();
        user.UserName = "user-" + Guid.CreateVersion7().ToString("N");
        user.IsActive = true;
        foreach (var role in roles)
        {
            var assignment = space.CreateObject<SpoUserRole>();
            assignment.User = user;
            assignment.Role = space.Query<SpoRole>().Single(r => r.Name == role);
            assignment.Company = Guid.Empty;
        }
        await space.CommitChangesAsync();
        return (await env.Security.CreateContextAsync(null, user.Id, user.SecurityStamp), user.Id);
    }

    private static ISpoObjectSpace Open(Env env, SpoSecurityContext context) =>
        env.Factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });

    private static (int Orders, int Parts) Live(Env env)
    {
        using var space = env.Factory.CreateSystemObjectSpace("test");
        return (space.Query<MpOrder>().Count(), space.Query<MpPart>().Count());
    }

    private static (string Title, int Amount)[] Stored(Env env)
    {
        using var space = env.Factory.CreateSystemObjectSpace("test");
        return [.. space.Query<MpOrder>().IncludeDeleted().OrderBy(o => o.Amount).ToList().Select(o => (o.Title, o.Amount))];
    }

    private static Guid OrderId(Env env, string title)
    {
        using var space = env.Factory.CreateSystemObjectSpace("test");
        return space.Query<MpOrder>().IncludeDeleted().Single(o => o.Title == title).Id;
    }

    // ---- owned parts ----

    [ConformanceTheory]
    [InlineData(SecurityCase.BuiltIn)]
    [InlineData(SecurityCase.External)]
    public async Task DeletingAnOwnerNeedsTheDeleteGrantOnItsParts(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        var (denied, _) = await ActorAsync(env, shape, "Mp.OwnerOnly");
        using (var space = Open(env, denied))
        {
            space.Delete(space.Query<MpOrder>().Single(o => o.Title == "small"));

            var error = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());

            Assert.Equal(SpoWriteOperation.Delete, error.Operation);
        }
        Assert.Equal((2, 4), Live(env));

        var (full, _) = await ActorAsync(env, shape, "Mp.Full");
        using (var space = Open(env, full))
        {
            space.Delete(space.Query<MpOrder>().Single(o => o.Title == "small"));
            await space.CommitChangesAsync();
        }
        Assert.Equal((1, 2), Live(env));
    }

    [ConformanceFact]
    public async Task OnePartOutsideTheDeleteRuleStopsTheWholeCascade()
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn);
        var (context, _) = await ActorAsync(env, SecurityCase.BuiltIn, "Mp.SomeParts");
        using (var space = Open(env, context))
        {
            space.Delete(space.Query<MpOrder>().Single(o => o.Title == "small"));

            await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
        }
        Assert.Equal((2, 4), Live(env));
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.BuiltIn)]
    [InlineData(SecurityCase.External)]
    public async Task APartTakenFromItsOwnerIsADeleteThatNeedsItsGrant(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        var (context, _) = await ActorAsync(env, shape, "Mp.OwnerOnly");
        using (var space = Open(env, context))
        {
            var order = space.Query<MpOrder>().Single(o => o.Title == "small");
            order.Parts.Remove(order.Parts.Single(p => p.Name == "free"));

            var error = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());

            Assert.Equal(SpoWriteOperation.Delete, error.Operation);
        }
        Assert.Equal((2, 4), Live(env));
    }

    // ---- many-to-many links ----

    [ConformanceTheory]
    [InlineData("Mp.OrderWriter", true)]
    [InlineData("Mp.OrderWriter", false)]
    [InlineData("Mp.TagWriter", true)]
    [InlineData("Mp.TagWriter", false)]
    public async Task ALinkIsRefusedFromEitherSideWithoutWriteOnBothEnds(string role, bool fromOrder)
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn);
        using (var system = env.Factory.CreateSystemObjectSpace("test"))
        {
            system.Query<MpOrder>().Single(o => o.Title == "big").Tags.Add(system.Query<MpTag>().Single());
            await system.CommitChangesAsync();
        }
        var (context, _) = await ActorAsync(env, SecurityCase.BuiltIn, role);

        foreach (var (title, add) in new[] { ("small", true), ("big", false) })
        {
            using var space = Open(env, context);
            var order = space.Query<MpOrder>().Single(o => o.Title == title);
            var tag = space.Query<MpTag>().Single();
            if (fromOrder && add)
                order.Tags.Add(tag);
            else if (fromOrder)
                order.Tags.Remove(tag);
            else if (add)
                tag.Orders.Add(order);
            else
                tag.Orders.Remove(order);

            await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
        }

        using var check = env.Factory.CreateSystemObjectSpace("test");
        Assert.Equal(["big"], check.Query<MpTag>().Single().Orders.Select(o => o.Title));
    }

    // ---- bulk statements ----

    [ConformanceFact]
    public async Task ABulkDeleteRemovesOnlyTheRowsTheDeleteRuleCovers()
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn);
        var (context, _) = await ActorAsync(env, SecurityCase.BuiltIn, "Mp.SomeParts");
        using (var space = Open(env, context))
            Assert.Equal(2, await space.Query<MpPart>().WithoutHooks().ExecuteDeleteAsync());

        using var check = env.Factory.CreateSystemObjectSpace("test");
        Assert.Equal(["locked", "locked"], check.Query<MpPart>().ToList().Select(p => p.Name));
    }

    [ConformanceFact]
    public async Task ABulkUpdateChangesOnlyTheRowsTheWriteRuleCovers()
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn);
        var (context, _) = await ActorAsync(env, SecurityCase.BuiltIn, "Mp.Small");
        using (var space = Open(env, context))
        {
            Assert.Equal(2, space.Query<MpOrder>().Count()); // Both are readable.
            Assert.Equal(1, await space.Query<MpOrder>().WithoutHooks().ExecuteUpdateAsync(s => s.Set(o => o.Title, "changed")));
        }

        Assert.Equal([("changed", 10), ("big", 500)], Stored(env));
    }

    [ConformanceFact]
    public async Task ABulkStatementNeitherCopiesNorFiltersOnAFieldADataRuleProtects()
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn);
        var (context, _) = await ActorAsync(env, SecurityCase.BuiltIn, "Mp.Full");
        using (var space = Open(env, context))
        {
            await Assert.ThrowsAsync<SpoFieldNotGrantedException>(() =>
                space.Query<MpOrder>().WithoutHooks().ExecuteUpdateAsync(s => s.Set(o => o.Amount, o => o.Margin)));
            await Assert.ThrowsAsync<SpoFieldNotGrantedException>(() =>
                space.Query<MpOrder>().Where(o => o.Margin == 7).WithoutHooks().ExecuteUpdateAsync(s => s.Set(o => o.Title, "found")));
        }

        Assert.Equal([("small", 10), ("big", 500)], Stored(env));
    }

    // ---- nested ObjectSpaces and soft-deleted rows ----

    [ConformanceTheory]
    [InlineData(SecurityCase.BuiltIn)]
    [InlineData(SecurityCase.External)]
    public async Task ANestedObjectSpaceKeepsTheRowRuleTheProtectedFieldAndTheCommitCheck(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        var big = OrderId(env, "big");
        var (context, _) = await ActorAsync(env, shape, "Mp.SmallReader");
        using (var space = Open(env, context))
        {
            using var child = space.CreateNestedObjectSpace();

            Assert.Equal(1, child.Query<MpOrder>().Count());
            Assert.Null(child.GetObjectByKey<MpOrder>(big));
            var small = child.Query<MpOrder>().Single();
            Assert.Throws<SpoFieldNotGrantedException>(() => small.Margin);

            small.Amount = 900; // leaves the write rule
            child.CommitChanges();
            await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
        }

        Assert.Equal([("small", 10), ("big", 500)], Stored(env));
    }

    [ConformanceFact]
    public async Task SoftDeletedRowsStayBehindTheReadRule()
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn);
        var big = OrderId(env, "big");
        using (var system = env.Factory.CreateSystemObjectSpace("test"))
        {
            foreach (var order in system.Query<MpOrder>().ToList())
                system.Delete(order);
            await system.CommitChangesAsync();
        }
        var (context, _) = await ActorAsync(env, SecurityCase.BuiltIn, "Mp.SmallReader");
        using var space = Open(env, context);

        Assert.Equal(1, space.Query<MpOrder>().OnlyDeleted().Count());
        Assert.Equal(10, space.Query<MpOrder>().IncludeDeleted().Sum(o => o.Amount));
        Assert.Null(space.Query<MpOrder>().IncludeDeleted().FirstOrDefault(o => o.Id == big));
        Assert.Null(space.GetObjectByKey<MpOrder>(big));
    }
}
