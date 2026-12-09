using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001a03")]
public partial class ChildAliasParent : SPOLiteObject<int>
{
    [SpoAssociation("ChildAlias-Items")] public partial SpoCollection<ChildAliasRow> Items { get; }

    [SpoAlias] public int VisibleCount => Items.Count;
    [SpoAlias] public int CountWithCall => Enumerable.Count(Items);
    [SpoAlias] public decimal? Total => Items.Sum(item => item.Amount);
    [SpoAlias] public decimal Adjusted => VisibleCount > 0 ? (Total ?? 0m) : 0m;
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001a04")]
public partial class ChildAliasRow : SPOObject<int>
{
    [SpoField(1), SpoPrecision(18, 2)] public decimal? Amount { get => GetPropertyValue(nameof(Amount), ref field); set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(2)] public bool Hidden { get => field; set => SetPropertyValue(nameof(Hidden), ref field, value); }
    [SpoField(3), SpoAssociation("ChildAlias-Items")] public partial ChildAliasParent? Parent { get; set; }

    [SpoGlobalFilter("shown")]
    public static SpoFilter Shown { get; } = SpoFilter.FromLambda<ChildAliasRow>(row => !row.Hidden);
}

public sealed class ChildAliasModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ChildAliasParent.SpoMetadata, ChildAliasRow.SpoMetadata];
}

public abstract class ChildAliasTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("019ab5e2-7c00-7d1e-9f00-000000001a11");
    private static readonly Guid TenantB = new("019ab5e2-7c00-7d1e-9f00-000000001a12");

    private SpoModel BuildModel(ISpoFieldAccess? fieldAccess = null, bool tenantMode = false)
    {
        var builder = new SpoModelBuilder().AddModule<ChildAliasModule>()
            .UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger });
        if (fieldAccess is not null)
            builder.UseFieldAccess(fieldAccess);
        if (tenantMode)
            builder.UseTenantMode();
        return builder.Build(NewProvider());
    }

    private static void Seed(ISpoObjectSpace space, decimal amount)
    {
        var first = space.CreateObject<ChildAliasParent>(1);
        var empty = space.CreateObject<ChildAliasParent>(2);
        var allNull = space.CreateObject<ChildAliasParent>(3);

        void Add(int id, ChildAliasParent parent, decimal? value, bool hidden = false)
        {
            var row = space.CreateObject<ChildAliasRow>(id);
            (row.Parent, row.Amount, row.Hidden) = (parent, value, hidden);
        }

        Add(1, first, amount);
        Add(2, first, -0.02m);
        Add(3, allNull, null);
        Add(4, empty, 100m, hidden: true);
        Add(5, empty, 999m);
        space.CommitChanges();
        space.Delete(space.GetObjectByKey<ChildAliasRow>(5)!);
        space.CommitChanges();
    }

    [ConformanceFact]
    public void ChildAliasesMatchCollectionGettersInSavedFiltersProjectionsAndServerSorting()
    {
        var model = BuildModel();
        const decimal amount = 9999999999999999.99m;
        using (var seed = Open(model))
            Seed(seed, amount);
        using var space = Open(model);
        var query = space.Query<ChildAliasParent>();
        var loaded = query.OrderBy(row => row.Id).ToList();
        space.Load(loaded, row => row.Items);
        var expected = loaded.Select(row => new { row.Id, row.VisibleCount, row.CountWithCall, row.Total, row.Adjusted }).ToArray();

        Assert.Equal([2, 0, 1], expected.Select(row => row.VisibleCount));
        Assert.Equal(expected.Select(row => row.VisibleCount), expected.Select(row => row.CountWithCall));
        Assert.Equal([amount - 0.02m, 0m, 0m], expected.Select(row => row.Total));
        Assert.Equal(expected, query.OrderBy(row => row.Id)
            .Select(row => new { row.Id, row.VisibleCount, row.CountWithCall, row.Total, row.Adjusted }).ToArray());
        var filter = SpoFilter.Parse<ChildAliasParent>("VisibleCount gt 0 and Adjusted gt 0");
        var expectedIds = expected.Where(row => row.VisibleCount > 0 && row.Adjusted > 0).Select(row => row.Id);
        Assert.Equal(expectedIds, query.Where(row => row.VisibleCount > 0 && row.Adjusted > 0).Select(row => row.Id));
        Assert.Equal(expectedIds, query.Where(filter).Select(row => row.Id));
        Assert.Equal(expectedIds, query.Where(SpoFilter.FromJson<ChildAliasParent>(filter.ToJson())).Select(row => row.Id));
        Assert.Equal(1, space.FindObject<ChildAliasParent>(filter)?.Id);

        var sorted = expected.OrderBy(row => row.Adjusted).ThenBy(row => row.Id).Select(row => row.Id).ToArray();
        Assert.Equal(sorted.Skip(1), query.OrderBy(row => row.Adjusted).ThenBy(row => row.Id).Skip(1).Take(2).Select(row => row.Id));
        using var server = space.CreateServerCollection<ChildAliasParent>(q => q.OrderBy(row => row.Adjusted).ThenBy(row => row.Id), pageSize: 1);
        Assert.Equal(sorted, server.Select(row => row.Id));
        server.Sort("VisibleCount desc");
        Assert.Equal([1, 3, 2], server.Select(row => row.Id));
        var storedSort = query.Where(row => row.VisibleCount > 0).OrderBy(row => row.Id);
        var page = storedSort.ToPageAfter(null, 1);
        Assert.Equal([1], page.Items.Select(row => row.Id));
        Assert.NotNull(page.NextCursor);
        Assert.Equal([3], storedSort.ToPageAfter(page.NextCursor, 1).Items.Select(row => row.Id));
        var cursor = Assert.Throws<SpoQueryNotSupportedException>(() => query.OrderBy(row => row.VisibleCount).ToPageAfter(null, 2));
        Assert.Equal("SPO1013", cursor.Code);
    }

    [ConformanceFact]
    public void ChildAliasesUseTheExecutionContextsTenantForFiltersSortsAndValues()
    {
        var model = BuildModel(tenantMode: true);
        ISpoObjectSpace AsTenant(Guid tenant) => Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.TenantId = tenant));

        using (var seed = AsTenant(TenantA))
            Seed(seed, 10m);
        using (var seed = AsTenant(TenantB))
            Seed(seed, 200m);

        using var a = AsTenant(TenantA);
        using var b = AsTenant(TenantB);
        Assert.Empty(a.Query<ChildAliasParent>().Where(row => row.Adjusted > 50m).ToList());
        Assert.Equal([1], b.Query<ChildAliasParent>().Where(row => row.Adjusted > 50m).Select(row => row.Id));
        Assert.Equal([9.98m, 0m, 0m], a.Query<ChildAliasParent>().OrderBy(row => row.Id).Select(row => row.Adjusted));
        Assert.Equal([199.98m, 0m, 0m], b.Query<ChildAliasParent>().OrderBy(row => row.Id).Select(row => row.Adjusted));
        Assert.Equal([2, 3, 1], a.Query<ChildAliasParent>().OrderBy(row => row.Adjusted).ThenBy(row => row.Id).Select(row => row.Id));
    }

    [ConformanceFact]
    public void AWithheldSumInputIsRefusedInEveryQueryPosition()
    {
        var model = BuildModel(new DenyChildAmount());
        using (var seed = Open(model))
            Seed(seed, 10m);
        using var space = Open(model);
        var query = space.Query<ChildAliasParent>();

        var refused = Assert.Throws<SpoFieldNotGrantedException>(() => query.Where(row => row.Adjusted > 0m).ToList());
        Assert.Contains(nameof(ChildAliasRow.Amount), refused.Message, StringComparison.Ordinal);
        Assert.Throws<SpoFieldNotGrantedException>(() => query.Where(SpoFilter.Parse<ChildAliasParent>("Adjusted gt 0")).ToList());
        Assert.Throws<SpoFieldNotGrantedException>(() => space.FindObject<ChildAliasParent>(SpoFilter.Parse<ChildAliasParent>("Adjusted gt 0")));
        Assert.Throws<SpoFieldNotGrantedException>(() => query.OrderBy(row => row.Adjusted).ToList());
        Assert.Throws<SpoFieldNotGrantedException>(() => query.Select(row => row.Adjusted).ToList());
        Assert.Equal([2, 0, 1], query.OrderBy(row => row.Id).Select(row => row.VisibleCount));
    }

    [ConformanceFact]
    public void RootAggregatesAndGroupKeysRefuseChildAliasExpressions()
    {
        using var space = Open(BuildModel());
        var query = space.Query<ChildAliasParent>();

        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => query.Sum(row => row.Adjusted)).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() =>
            query.GroupBy(row => row.VisibleCount).Select(group => group.Key).ToList()).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() =>
            query.GroupBy(row => row.Id).Select(group => group.Sum(row => row.Adjusted)).ToList()).Code);
    }

    private sealed class DenyChildAmount : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == ChildAliasRow.SpoMetadata.ClrName && field.ClrName == nameof(ChildAliasRow.Amount) && operation == SpoOperation.Read
                ? SpoFieldGrant.Denied
                : SpoFieldGrant.Granted;
    }
}
