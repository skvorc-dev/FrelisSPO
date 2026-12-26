using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>An item with two named global filters: "active" (a query may ignore it) and "level" (a rule).</summary>
[SpoEntity("5c0f7d2e-91b4-4a3e-8d6f-2b7a4c9e1f11")]
public partial class GfItem : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public bool Active { get => field; set => SetPropertyValue(nameof(Active), ref field, value); }
    [SpoField(3)] public int Level { get => field; set => SetPropertyValue(nameof(Level), ref field, value); }

    [SpoAssociation("GfLine-Item")] public partial SpoCollection<GfLine> Lines { get; }

    [SpoGlobalFilter("active", CanIgnore = true)]
    public static SpoFilter OnlyActive { get; } = SpoFilter.FromLambda<GfItem>(x => x.Active);

    [SpoGlobalFilter("level")]
    public static SpoFilter BelowHundred { get; } = SpoFilter.FromLambda<GfItem>(x => x.Level < 100);
}

/// <summary>A line of an item; lines with no quantity are hidden by a rule that cannot be ignored.</summary>
[SpoEntity("5c0f7d2e-91b4-4a3e-8d6f-2b7a4c9e1f12")]
public partial class GfLine : SPOObject<int>
{
    [SpoField(1)] public int Qty { get => field; set => SetPropertyValue(nameof(Qty), ref field, value); }
    [SpoField(2), SpoAssociation("GfLine-Item")] public partial GfItem? Item { get; set; }

    [SpoGlobalFilter("positive")]
    public static SpoFilter Positive { get; } = SpoFilter.FromLambda<GfLine>(x => x.Qty > 0);
}

/// <summary>A company-owned item with the "active" filter, for the golden SQL of the whole pipeline.</summary>
[SpoCompanyOwned]
[SpoEntity("5c0f7d2e-91b4-4a3e-8d6f-2b7a4c9e1f13")]
public partial class GfOwned : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public bool Active { get => field; set => SetPropertyValue(nameof(Active), ref field, value); }

    [SpoGlobalFilter("active", CanIgnore = true)]
    public static SpoFilter OnlyActive { get; } = SpoFilter.FromLambda<GfOwned>(x => x.Active);
}

public sealed class GlobalFilterModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [GfItem.SpoMetadata, GfLine.SpoMetadata];
}

public sealed class GlobalFilterCompanyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [GfOwned.SpoMetadata];
}

/// <summary>
/// Named global query filters (card P1.F10.7b, D-128): a filter applies to every read of its class through the one pipeline, a query leaves
/// out one that allows it, and nothing leaves out a rule, the tenant or a registered query filter.
/// </summary>
public abstract class GlobalFilterTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-0000000000a1");
    private static readonly Guid TenantB = new("0195f3a0-0000-7000-8000-0000000000b2");

    private sealed class OnlyAlice : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == GfItem.SpoMetadata.ClrName ? SpoFilter.FromLambda<GfItem>(x => x.CreatedBy == "alice") : null;
    }

    private SpoModel Model(bool tenant = false, bool seam = false)
    {
        var builder = new SpoModelBuilder().AddModule<GlobalFilterModule>();
        if (tenant)
            builder.UseTenantMode();
        if (seam)
            builder.UseQueryFilter(new OnlyAlice());
        return builder.Build(NewProvider());
    }

    [ConformanceFact]
    public void AHandleOfATrackedRowUsesTheReadFilter()
    {
        using var space = Open(Model());
        var visible = space.CreateObject<GfItem>(8);
        visible.Name = "visible";
        visible.Active = true;
        var hidden = space.CreateObject<GfItem>(9);
        hidden.Name = "hidden";
        hidden.Active = false;
        space.CommitChanges();

        Assert.Same(visible, space.GetObjectByHandle(space.GetObjectHandle(visible)));
        Assert.Null(space.GetObjectByHandle(space.GetObjectHandle(hidden)));
    }

    private ISpoObjectSpace Open(SpoModel model, Guid? tenant = null, string user = "alice") =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            b.UserId = user;
            if (tenant is { } t)
                b.TenantId = t;
        }));

    // Items: 1 active, 2 inactive, 3 active, 4 inactive, 5 active but level 500 (the rule hides it). Lines: 1 (qty 5) and 2 (qty 0, hidden
    // by the rule) of item 1; 3 (qty 7) of the inactive item 2.
    private void Seed(SpoModel model, Guid? tenant = null, string user = "alice")
    {
        using var space = Open(model, tenant, user);
        var items = new Dictionary<int, GfItem>();
        foreach (var (id, active, level) in new[] { (1, true, 1), (2, false, 1), (3, true, 1), (4, false, 1), (5, true, 500) })
        {
            var item = items[id] = space.CreateObject<GfItem>(id);
            item.Name = "i" + id;
            item.Active = active;
            item.Level = level;
        }
        foreach (var (id, qty, item) in new[] { (1, 5, 1), (2, 0, 1), (3, 7, 2) })
        {
            var line = space.CreateObject<GfLine>(id);
            line.Qty = qty;
            line.Item = items[item];
        }
        space.CommitChanges();
    }

    private SpoModel Seeded()
    {
        var model = Model();
        Seed(model);
        return model;
    }

    [ConformanceFact]
    public void QueriesHideRowsTheFiltersExcludeAndIgnoreFilterShowsTheOnesItMayInOneQuery()
    {
        using var space = Open(Seeded());

        Assert.Equal([1, 3], space.Query<GfItem>().OrderBy(x => x.Id).Select(x => x.Id).ToList());
        Assert.Equal([1, 2, 3, 4], space.Query<GfItem>().IgnoreFilter("active").OrderBy(x => x.Id).Select(x => x.Id).ToList());
        Assert.Equal([1, 3], space.Query<GfItem>().OrderBy(x => x.Id).Select(x => x.Id).ToList()); // the next query has the filter again
    }

    [ConformanceFact]
    public void CountsAnyAggregatesAndFindObjectFollowTheFilters()
    {
        using var space = Open(Seeded());

        Assert.Equal(2, space.Query<GfItem>().Count());
        Assert.Equal(4, space.Query<GfItem>().IgnoreFilter("active").Count());
        Assert.False(space.Query<GfItem>().Any(x => x.Name == "i2"));
        Assert.True(space.Query<GfItem>().IgnoreFilter("active").Any(x => x.Name == "i2"));
        Assert.Equal(4, space.Query<GfItem>().IgnoreFilter("active").Max(x => x.Id));
        Assert.Equal(3, space.Query<GfItem>().Max(x => x.Id));
        Assert.Null(space.FindObject<GfItem>(x => x.Name == "i2"));
        Assert.Equal([1, 3], space.Query<GfItem>().IgnoreFilter("active").Where(x => x.Active).OrderBy(x => x.Id).Select(x => x.Id).ToList());
    }

    [ConformanceFact]
    public void GetObjectByKeyReturnsNullForAHiddenRowAndIgnoreFilterDoesNotChangeThat()
    {
        using var space = Open(Seeded());

        Assert.Equal("i1", space.GetObjectByKey<GfItem>(1)!.Name);
        Assert.Null(space.GetObjectByKey<GfItem>(2));
        Assert.Null(space.GetObjectByKey<GfItem>(5));
    }

    [ConformanceFact]
    public void AHiddenReferenceTargetLoadsAsNullAndAHiddenChildIsNotInTheCollection()
    {
        using var space = Open(Seeded());

        Assert.Null(space.GetObjectByKey<GfLine>(3)!.Item); // lazy: item 2 is inactive
        Assert.Equal(1, space.GetObjectByKey<GfLine>(1)!.Item!.Id);
        Assert.Equal([1], space.GetObjectByKey<GfItem>(1)!.Lines.Select(l => l.Id).ToList()); // line 2 has no quantity
    }

    [ConformanceFact]
    public void IncludeAndTheLoadsOfAnIgnoringQueryKeepEveryFilter()
    {
        var model = Seeded();
        using var space = Open(model);

        var lines = space.Query<GfLine>().Include(x => x.Item).OrderBy(x => x.Id).ToList();
        Assert.Equal([1, 3], lines.Select(l => l.Id));
        Assert.Equal([1, null], lines.Select(l => l.Item?.Id));
        // The query's own rows lose "active" on the item, but not what it loads on the side.
        using var other = Open(model);
        var items = other.Query<GfItem>().IgnoreFilter("active").Include(x => x.Lines).OrderBy(x => x.Id).ToList();
        Assert.Equal([1, 2, 3, 4], items.Select(i => i.Id));
        Assert.Equal([1], items[0].Lines.Select(l => l.Id));
        Assert.Equal([3], items[1].Lines.Select(l => l.Id));
    }

    // A reference that reads nothing because a filter hides its target is not the delete mark's doing: clearing the mark leaves it.
    [ConformanceTheory]
    [InlineData("filter", "Rollback", false)]
    [InlineData("filter", "Rollback", true)]
    [InlineData("filter", "Discard", false)]
    [InlineData("filter", "Discard", true)]
    [InlineData("rule", "Rollback", false)]
    [InlineData("rule", "Rollback", true)]
    [InlineData("rule", "Discard", false)]
    [InlineData("rule", "Discard", true)]
    public void AReferenceAFilterHidesStaysNothingWhenTheMarkOfItsTargetIsCleared(string hiddenBy, string how, bool readWhileMarked)
    {
        using var space = Open(Seeded());
        var line = space.GetObjectByKey<GfLine>(1)!;
        var item = space.GetObjectByKey<GfItem>(1)!;
        if (hiddenBy == "filter")
            item.Active = false;
        else
            item.Level = 500;
        space.CommitChanges(); // tracked here, hidden from reads from now on
        if (!readWhileMarked)
            Assert.Null(line.Item);
        space.Delete(item);
        Assert.Null(line.Item);

        ClearMark(space, item, how);

        Assert.Null(line.Item);
    }

    [ConformanceTheory]
    [InlineData("Rollback")]
    [InlineData("Discard")]
    public void AReferenceToATargetAnIgnoringQueryReadStaysNothingWhenItsMarkIsCleared(string how)
    {
        using var space = Open(Seeded());
        var line = space.GetObjectByKey<GfLine>(3)!;
        Assert.Null(line.Item);
        var hidden = space.Query<GfItem>().IgnoreFilter("active").Single(x => x.Id == 2);
        space.Delete(hidden);

        ClearMark(space, hidden, how);

        Assert.Null(line.Item);
    }

    private static void ClearMark(ISpoObjectSpace space, GfItem item, string how)
    {
        if (how == "Rollback")
            space.Rollback();
        else
            space.Discard(item);
    }

    [ConformanceFact]
    public void ARuleThatCannotBeIgnoredIsATypedErrorAndSoIsAnUnknownName()
    {
        using var space = Open(Seeded());

        var rule = Assert.Throws<SpoObjectSpaceException>(() => space.Query<GfItem>().IgnoreFilter("level").ToList());
        Assert.Equal(SpoObjectSpaceException.GlobalFilterNotIgnorable, rule.Code);
        Assert.Contains("level", rule.Message, StringComparison.Ordinal);
        var unknown = Assert.Throws<SpoObjectSpaceException>(() => space.Query<GfItem>().IgnoreFilter("nope").Count());
        Assert.Equal(SpoObjectSpaceException.GlobalFilterUnknown, unknown.Code);
        // The name of another class's filter is unknown here, and a failed query leaves the ObjectSpace usable and filtered.
        Assert.Equal(SpoObjectSpaceException.GlobalFilterUnknown,
            Assert.Throws<SpoObjectSpaceException>(() => space.Query<GfLine>().IgnoreFilter("active").ToList()).Code);
        Assert.Equal([1, 3], space.Query<GfItem>().OrderBy(x => x.Id).Select(x => x.Id).ToList());
    }

    [ConformanceTheory]
    [InlineData("active' OR '1'='1")]
    [InlineData("active\"; DROP TABLE \"GfItem\"; --")]
    [InlineData("active/*")]
    [InlineData("%")]
    [InlineData("active\n")]
    public void AFilterNameIsNeverSqlSoAMaliciousNameIsJustUnknown(string name)
    {
        using var space = Open(Seeded());

        var error = Assert.Throws<SpoObjectSpaceException>(() => space.Query<GfItem>().IgnoreFilter(name).ToList());
        Assert.Equal(SpoObjectSpaceException.GlobalFilterUnknown, error.Code);
        Assert.Equal([1, 3], space.Query<GfItem>().OrderBy(x => x.Id).Select(x => x.Id).ToList()); // the table is there and the filter still applies
    }

    [ConformanceFact]
    public void IgnoreFilterOnAJoinIsRefusedNotLeftOutOfASide()
    {
        using var space = Open(Seeded());

        var outer = space.Query<GfLine>().Join(space.Query<GfItem>(), l => l.Id, i => i.Id, (l, i) => new { l.Id, ItemId = i.Id });
        // Both sides keep their filters: line 2 has no quantity and item 2 is inactive.
        Assert.Equal([1, 3], outer.ToList().Select(x => x.Id).Order());
        var refusedOuter = space.Query<GfItem>().IgnoreFilter("active").Join(space.Query<GfLine>(), i => i.Id, l => l.Id, (i, l) => new { i.Id, l.Qty });
        Assert.Throws<Frelis.SPO.Core.Query.SpoQueryNotSupportedException>(() => refusedOuter.ToList());
        var refusedInner = space.Query<GfLine>().Join(space.Query<GfItem>().IgnoreFilter("active"), l => l.Id, i => i.Id, (l, i) => new { l.Id, i.Name });
        Assert.Throws<Frelis.SPO.Core.Query.SpoQueryNotSupportedException>(() => refusedInner.ToList());
    }

    [ConformanceFact]
    public async Task TheAsyncPathsIgnoreAndFilterTheSame()
    {
        using var space = Open(Seeded());

        Assert.Equal(2, (await space.Query<GfItem>().ToListAsync()).Count);
        Assert.Equal(4, (await space.Query<GfItem>().IgnoreFilter("active").ToListAsync()).Count);
        Assert.Equal(4, await space.Query<GfItem>().IgnoreFilter("active").CountAsync());
        Assert.Equal(2, await space.Query<GfItem>().CountAsync());
    }

    [ConformanceFact]
    public void AGlobalFilterDoesNotRestrictTheWritesOfAnObjectTheObjectSpaceHolds()
    {
        var model = Seeded();
        using (var space = Open(model))
        {
            var item = space.GetObjectByKey<GfItem>(1)!;
            item.Active = false; // now hidden from reads, still held and writable
            item.Name = "renamed";
            space.CommitChanges();
            space.Delete(space.GetObjectByKey<GfItem>(3)!);
            space.CommitChanges();
        }

        using var again = Open(model);
        Assert.Empty(again.Query<GfItem>().ToList());
        Assert.Equal([(1, "renamed")], again.Query<GfItem>().IgnoreFilter("active").Where(x => x.Id == 1).Select(x => new { x.Id, x.Name }).AsEnumerable().Select(x => (x.Id, x.Name)).ToList());
    }

    [ConformanceFact]
    public void IgnoreFilterNeverLeavesOutTheTenant()
    {
        var model = Model(tenant: true);
        Seed(model, TenantA);
        Seed(model, TenantB);
        using var a = Open(model, TenantA);

        Assert.Equal([1, 2, 3, 4], a.Query<GfItem>().IgnoreFilter("active").OrderBy(x => x.Id).Select(x => x.Id).ToList());
        Assert.Equal(4, a.Query<GfItem>().IgnoreFilter("active").Count());
        using var b = Open(model, TenantB);
        Assert.Equal(4, b.Query<GfItem>().IgnoreFilter("active").Count());
    }

    [ConformanceFact]
    public void IgnoreFilterNeverLeavesOutARegisteredQueryFilter()
    {
        var model = Model(seam: true);
        Seed(model, user: "alice");
        using (var bobSeed = Open(Model(), user: "bob"))
        {
            var item = bobSeed.CreateObject<GfItem>(10);
            item.Name = "bob's";
            item.Active = false;
            bobSeed.CommitChanges();
        }
        using var alice = Open(model, user: "alice");

        Assert.Equal([1, 2, 3, 4], alice.Query<GfItem>().IgnoreFilter("active").OrderBy(x => x.Id).Select(x => x.Id).ToList()); // not 10
        Assert.Equal([1, 3], alice.Query<GfItem>().OrderBy(x => x.Id).Select(x => x.Id).ToList());
    }

    private static EntityMetadata WithFilter(Func<SpoFilter?> create, string name = "broken", bool twice = false)
    {
        var source = GfItem.SpoMetadata;
        var declared = new GlobalFilterMetadata(name, true, create);
        return new EntityMetadata(source.Id, source.ClrName, source.Properties, source.CreateInstance, source.TableName, source.BaseObject)
        {
            GlobalFilters = twice ? [declared, new GlobalFilterMetadata(name, false, create)] : [declared],
        };
    }

    // Hand-written metadata reaches the builder through a module with a parameterless constructor; the field is per thread, so tests do not meet.
    public sealed class HandwrittenModule : ISpoModule
    {
        [ThreadStatic]
        public static EntityMetadata? Entity;

        public IEnumerable<EntityMetadata> Entities => [Entity!]; // Safe: every test sets it before it builds
    }

    private SpoModel BuildHandwritten(EntityMetadata entity)
    {
        HandwrittenModule.Entity = entity;
        return new SpoModelBuilder().AddModule<HandwrittenModule>().Build(NewProvider());
    }

    [ConformanceFact]
    public void AFilterThatCannotBeBuiltIsAnActivationError()
    {
        SpoModelException Build(EntityMetadata entity) =>
            Assert.Throws<SpoModelException>(() => BuildHandwritten(entity));

        Assert.Equal(SpoModelException.GlobalFilterInvalid, Build(WithFilter(() => null)).Code);
        var thrown = Build(WithFilter(() => throw new InvalidOperationException("boom")));
        Assert.Equal(SpoModelException.GlobalFilterInvalid, thrown.Code);
        Assert.IsType<InvalidOperationException>(thrown.InnerException);
        Assert.Equal(SpoModelException.GlobalFilterInvalid, Build(WithFilter(() => SpoFilter.FromLambda<GfLine>(x => x.Qty > 0))).Code); // another class
        Assert.Equal(SpoModelException.GlobalFilterInvalid, Build(WithFilter(() => SpoFilter.True, twice: true)).Code);
        Assert.DoesNotContain("boom", thrown.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void TheFilterIsBuiltOncePerModelNotPerObjectSpaceOrQuery()
    {
        var built = 0;
        var model = BuildHandwritten(WithFilter(() =>
        {
            Interlocked.Increment(ref built);
            return SpoFilter.True;
        }));
        Assert.Equal(1, built);
        for (var i = 0; i < 3; i++)
        {
            using var space = Open(model);
            _ = space.Query<GfItem>().ToList();
            _ = space.Query<GfItem>().IgnoreFilter("broken").ToList();
        }
        Assert.Equal(1, built);
    }
}
