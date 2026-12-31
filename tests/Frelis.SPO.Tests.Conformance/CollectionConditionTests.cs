using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("0199e3a0-5f11-7c2e-9d41-6b8a2f3c5a01")]
public partial class CqOrder : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("CqOrder-Parent")] public partial CqOrder? Parent { get; set; }
    [SpoAssociation("CqOrder-Parent")] public partial SpoCollection<CqOrder> Children { get; }
    [SpoAssociation("CqOrder-Lines")] public partial SpoCollection<CqLine> Lines { get; }
    [SpoAssociation("CqOrder-Tags")] public partial SpoCollection<CqTag> Tags { get; }
}

[SpoEntity("0199e3a0-5f11-7c2e-9d41-6b8a2f3c5a02")]
public partial class CqLine : SPOObject<int>
{
    [SpoField(1)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(2), SpoAssociation("CqOrder-Lines")] public partial CqOrder? Order { get; set; }
    [SpoField(3)] public int Secret { get => GetPropertyValue(nameof(Secret), ref field); set => SetPropertyValue(nameof(Secret), ref field, value); }
    [SpoField(4)] public int? OptionalAmount { get => field; set => SetPropertyValue(nameof(OptionalAmount), ref field, value); }
    [SpoAssociation("CqLine-Notes")] public partial SpoCollection<CqNote> Notes { get; }

    /// <summary>A line with a negative amount is hidden from every read of lines, whoever asks.</summary>
    [SpoGlobalFilter("nonNegative")]
    public static SpoFilter NonNegative { get; } = SpoFilter.FromLambda<CqLine>(x => x.Amount >= 0);
}

[SpoEntity("0199e3a0-5f11-7c2e-9d41-6b8a2f3c5a03")]
public partial class CqNote : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(2), SpoAssociation("CqLine-Notes")] public partial CqLine? Line { get; set; }
}

[SpoEntity("0199e3a0-5f11-7c2e-9d41-6b8a2f3c5a04")]
public partial class CqTag : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
    [SpoAssociation("CqOrder-Tags")] public partial SpoCollection<CqOrder> Orders { get; }
}

public sealed class CollectionConditionModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CqOrder.SpoMetadata, CqLine.SpoMetadata, CqNote.SpoMetadata, CqTag.SpoMetadata];
}

/// <summary>
/// Card P1.F18.11: <c>Any</c>, <c>All</c> and <c>Count()</c> over one-to-many and many-to-many collections in <c>Where</c>, rendered as a
/// correlated subquery that never multiplies rows.
/// </summary>
public abstract class CollectionConditionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<CollectionConditionModule>().Build(NewProvider());

    // Orders 1..4. 1: lines 10, 20; tags a, b. 2: line 5; tag a. 3: nothing. 4: only a soft-deleted line (50); tag b.
    private void Seed(SpoModel model)
    {
        using var space = Open(model);
        var orders = new CqOrder[5];
        for (var i = 1; i <= 4; i++)
        {
            orders[i] = space.CreateObject<CqOrder>(i);
            orders[i].Name = "o" + i;
        }
        var a = space.CreateObject<CqTag>(1);
        a.Label = "a";
        var b = space.CreateObject<CqTag>(2);
        b.Label = "b";
        (int Id, int Amount, int Order)[] lines = [(1, 10, 1), (2, 20, 1), (3, 5, 2), (4, 50, 4)];
        foreach (var (id, amount, order) in lines)
        {
            var line = space.CreateObject<CqLine>(id);
            (line.Amount, line.Order) = (amount, orders[order]);
        }
        orders[1].Tags.Add(a);
        orders[1].Tags.Add(b);
        orders[2].Tags.Add(a);
        orders[4].Tags.Add(b);
        space.CommitChanges();
        space.Delete(space.GetObjectByKey<CqLine>(4)!);
        space.CommitChanges();
    }

    private static List<int> Ids(IQueryable<CqOrder> query) => [.. query.OrderBy(o => o.Id).ToList().Select(o => o.Id)];

    [ConformanceFact]
    public void AnyAllAndCountOverALineCollectionAskTheVisibleChildrenOnly()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var orders = space.Query<CqOrder>();

        Assert.Equal([1, 2], Ids(orders.Where(o => o.Lines.Any())));
        Assert.Equal([1], Ids(orders.Where(o => o.Lines.Any(l => l.Amount > 15))));
        Assert.Equal([3, 4], Ids(orders.Where(o => !o.Lines.Any())));
        Assert.Equal([2, 3, 4], Ids(orders.Where(o => o.Lines.All(l => l.Amount < 15))));
        Assert.Equal([1], Ids(orders.Where(o => o.Lines.Count() > 1)));
        Assert.Equal([3, 4], Ids(orders.Where(o => o.Lines.Count() == 0)));
        Assert.Equal([2, 3, 4], Ids(orders.Where(o => 1 >= o.Lines.Count())));
        Assert.Equal([1, 2], Ids(orders.Where(o => o.Lines.Count(l => l.Amount >= 5) >= 1)));
    }

    [ConformanceFact]
    public void AnEmptyListOverChildrenMatchesNoChildAlsoAfterSaving()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var orders = space.Query<CqOrder>();
        int[] none = [];

        (SpoFilter Filter, int[] Ids)[] cases =
        [
            (SpoFilter.FromLambda<CqOrder>(o => o.Lines.Any(l => none.Contains(l.Amount))), []),
            (SpoFilter.FromLambda<CqOrder>(o => o.Lines.Any(l => !none.Contains(l.Amount))), [1, 2]),
            (SpoFilter.FromLambda<CqOrder>(o => o.Lines.All(l => none.Contains(l.Amount))), [3, 4]),
            (SpoFilter.FromLambda<CqOrder>(o => !o.Lines.Any(l => none.Contains(l.Amount))), [1, 2, 3, 4]),
        ];
        foreach (var (filter, ids) in cases)
        {
            Assert.Equal(ids, Ids(orders.Where(filter)));
            Assert.Equal(ids, Ids(orders.Where(SpoFilter.FromJson<CqOrder>(filter.ToJson()))));
        }
    }

    [ConformanceFact]
    public void ChildAggregateComparisonsUseVisibleRowsAndRoundTripThroughJson()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var orders = space.Query<CqOrder>();

        Assert.Equal([1], Ids(orders.Where(o => o.Lines.Sum(l => l.Amount) > 25)));
        Assert.Equal([3, 4], Ids(orders.Where(o => o.Lines.Sum(l => l.Amount) == 0)));
        Assert.Equal([1], Ids(orders.Where(o => 15 < o.Lines.Max(l => l.Amount))));
        Assert.Equal([1], Ids(orders.Where(o => o.Lines.Min(l => l.Amount) == 10)));
        Assert.Equal([3, 4], Ids(orders.Where(o => o.Lines.Max(l => (int?)l.Amount) == null)));
        Assert.Equal([1], Ids(orders.Where(o => o.Tags.Sum(t => t.Id) > 2)));

        var filter = SpoFilter.FromLambda<CqOrder>(o => o.Lines.Sum(l => l.Amount) > 25);
        var saved = SpoFilter.FromJson<CqOrder>(filter.ToJson());
        Assert.Equal(filter, saved);
        Assert.Contains("Lines.Amount", saved.Fields);
        Assert.Equal([1], Ids(orders.Where(saved)));
        Assert.Equal([2, 3, 4], Ids(orders.Where(saved.Not())));
        Assert.Throws<SpoQueryNotSupportedException>(() => saved.ToPredicate<CqOrder>(model, space.Context));
    }

    [ConformanceFact]
    public void ChildTotalsProjectAndSortOnlyVisibleRows()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var orders = space.Query<CqOrder>();

        var totals = orders.OrderByDescending(order => order.Lines.Sum(line => line.Amount)).ThenBy(order => order.Id)
            .Select(order => new
            {
                order.Id,
                Total = order.Lines.Sum(line => line.Amount),
                Count = order.Lines.Count(),
                Min = order.Lines.Min(line => (int?)line.Amount),
                Max = order.Lines.Max(line => (int?)line.Amount),
                TagTotal = order.Tags.Sum(tag => tag.Id),
            }).ToList();
        Assert.Equal([(1, 30, 2, (int?)10, (int?)20, 3), (2, 5, 1, (int?)5, (int?)5, 1), (3, 0, 0, null, null, 0), (4, 0, 0, null, null, 2)],
            totals.Select(row => (row.Id, row.Total, row.Count, row.Min, row.Max, row.TagTotal)).ToArray());
        var firstTwo = orders.OrderBy(order => order.Lines.Max(line => (int?)line.Amount)).ThenBy(order => order.Id)
            .Take(2).Select(order => order.Id).ToList();
        Assert.Equal([3, 4], firstTwo);
        var secondSort = orders.OrderBy(order => order.Lines.Sum(line => line.Amount))
            .ThenByDescending(order => order.Tags.Sum(tag => tag.Id)).ThenBy(order => order.Id).Select(order => order.Id).ToList();
        Assert.Equal([4, 3, 2, 1], secondSort);
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.OrderBy(order => order.Lines.Sum(line => line.Amount)).ToPageAfter(null, 2));
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Select(order => order.Lines.Min(line => line.Amount)).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.OrderBy(order => order.Lines.Count()).ToList());
    }

    [ConformanceFact]
    public void ChildAggregateJsonRejectsUntrustedIdentifiersAndNonNumericLiterals()
    {
        Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.FromJson<CqOrder>(
            """{"collection":"Lines","quantifier":"sum","field":"Amount); DROP TABLE CqLine; --","op":"gt","value":2}"""));
        Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.FromJson<CqOrder>(
            """{"collection":"Lines","quantifier":"sum","field":"Amount","op":"gt","value":"1 OR 1=1"}"""));
    }

    [ConformanceFact]
    public void ManyToManyCollectionsGoThroughTheLinkTable()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var orders = space.Query<CqOrder>();

        Assert.Equal([1, 2, 4], Ids(orders.Where(o => o.Tags.Any())));
        Assert.Equal([1, 2], Ids(orders.Where(o => o.Tags.Any(t => t.Label == "a"))));
        Assert.Equal([3, 4], Ids(orders.Where(o => !o.Tags.Any(t => t.Label == "a"))));
        Assert.Equal([2, 3], Ids(orders.Where(o => o.Tags.All(t => t.Label == "a"))));
        Assert.Equal([1], Ids(orders.Where(o => o.Tags.Count() == 2)));
        Assert.Equal([3], Ids(orders.Where(o => o.Tags.Count() == 0)));
    }

    [ConformanceFact]
    public void PagingAndTotalsReturnEachOwnerOnce()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var page = space.Query<CqOrder>().Where(o => o.Lines.Any() || o.Tags.Any()).OrderBy(o => o.Id).ToPage(1, 2);

        Assert.Equal([1, 2], page.Items.Select(o => o.Id));
        Assert.Equal(3, page.TotalCount);
    }

    [ConformanceFact]
    public void ConditionsNestOneLevelAndTheThirdIsRefused()
    {
        var model = Model();
        Seed(model);
        using (var space = Open(model))
        {
            var note = space.CreateObject<CqNote>(1);
            note.Text = "n";
            note.Line = space.GetObjectByKey<CqLine>(2);
            var child = space.CreateObject<CqOrder>(10);
            (child.Name, child.Parent) = ("child", space.GetObjectByKey<CqOrder>(1));
            space.CommitChanges();
        }
        using var reader = Open(model);
        var orders = reader.Query<CqOrder>();

        Assert.Equal([1], Ids(orders.Where(o => o.Lines.Any(l => l.Notes.Any(n => n.Text == "n")))));
        Assert.Equal([1], Ids(orders.Where(o => o.Children.Any(c => c.Name == "child"))));
        var refused = Assert.Throws<SpoQueryNotSupportedException>(() =>
            Ids(orders.Where(o => o.Children.Any(c => c.Children.Any(g => g.Children.Any())))));
        Assert.Equal("SPO1013", refused.Code);
    }

    [ConformanceFact]
    public void InjectionTextInTheInnerConditionStaysData()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        foreach (var text in new[] { "a' OR '1'='1", "a\"; DROP TABLE CqTag; --", "%", "a/*" })
            Assert.Empty(Ids(space.Query<CqOrder>().Where(o => o.Tags.Any(t => t.Label.StartsWith(text) || t.Label == text))));
        Assert.Equal(4, space.Query<CqOrder>().Count());
    }

    [ConformanceFact]
    public void LambdaJsonAndTextFiltersGiveTheSameRowsAndTheSameJson()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var cases = new (SpoFilter Lambda, string Json, string Text, int[] Expected)[]
        {
            (SpoFilter.FromLambda<CqOrder>(o => o.Lines.Any(l => l.Amount > 15)),
                """{"collection":"Lines","quantifier":"any","filter":{"field":"Amount","op":"gt","value":15}}""", "Lines.any(Amount gt 15)", [1]),
            (SpoFilter.FromLambda<CqOrder>(o => o.Lines.Any()), """{"collection":"Lines","quantifier":"any"}""", "Lines.any()", [1, 2]),
            (SpoFilter.FromLambda<CqOrder>(o => o.Lines.All(l => l.Amount < 15)),
                """{"collection":"Lines","quantifier":"all","filter":{"field":"Amount","op":"lt","value":15}}""", "Lines.all(Amount lt 15)", [2, 3, 4]),
            (SpoFilter.FromLambda<CqOrder>(o => !o.Tags.Any(t => t.Label == "a")),
                """{"logic":"not","filters":[{"collection":"Tags","quantifier":"any","filter":{"field":"Label","op":"eq","value":"a"}}]}""",
                "not Tags.any(Label eq 'a')", [3, 4]),
            (SpoFilter.FromLambda<CqOrder>(o => o.Lines.Count() > 1),
                """{"collection":"Lines","quantifier":"count","op":"gt","value":1}""", "", [1]),
        };
        foreach (var (lambda, json, text, expected) in cases)
        {
            var fromJson = SpoFilter.FromJson<CqOrder>(json);
            Assert.Equal(lambda, fromJson);
            Assert.Equal(expected, Ids(space.Query<CqOrder>().Where(lambda)));
            Assert.Equal(expected, Ids(space.Query<CqOrder>().Where(fromJson)));
            Assert.Equal(lambda, SpoFilter.FromJson<CqOrder>(lambda.ToJson()));
            if (text.Length > 0)
            {
                Assert.Equal(lambda, SpoFilter.Parse<CqOrder>(text));
                Assert.Equal(Ids(space.Query<CqOrder>().Where(lambda)), Ids(space.Query<CqOrder>().Where(SpoFilter.Parse<CqOrder>(text))));
            }
        }
    }

    [ConformanceFact]
    public void InMemoryEvaluationOfALoadedCollectionEqualsSqlAndAnUnloadedOneIsTheTypedError()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var info = model.FindEntity(typeof(CqOrder))!;
        var filters = new[]
        {
            SpoFilter.FromLambda<CqOrder>(o => o.Lines.Any(l => l.Amount > 15)),
            SpoFilter.FromLambda<CqOrder>(o => o.Lines.All(l => l.Amount < 15)),
            SpoFilter.FromLambda<CqOrder>(o => o.Lines.Count() == 0),
            SpoFilter.FromLambda<CqOrder>(o => o.Tags.Any(t => t.Label == "b")),
        };
        var loaded = space.Query<CqOrder>().OrderBy(o => o.Id).ToList();
        foreach (var order in loaded)
            Assert.Throws<SpoQueryNotSupportedException>(() => FilterEvaluator.Create(filters[0], info, model.FindEntity).Matches(order, null));
        space.Load(loaded, o => o.Lines);
        space.Load(loaded, o => o.Tags);
        foreach (var filter in filters)
        {
            var evaluator = FilterEvaluator.Create(filter, info, model.FindEntity);
            Assert.Equal(Ids(space.Query<CqOrder>().Where(filter)), loaded.Where(o => evaluator.Matches(o, null)).Select(o => o.Id).Order().ToList());
        }
    }

    // ---- Isolation matrix rows (D-88): a child the context may not see is no child ----

    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-0000000000a1");
    private static readonly Guid TenantB = new("0195f3a0-0000-7000-8000-0000000000b2");

    private sealed class OwnLinesOnly : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == CqLine.SpoMetadata.ClrName && operation == SpoOperation.Read
                ? SpoFilter.FromLambda<CqLine>(x => x.CreatedBy == SpoFilterContext.UserId)
                : null;
    }

    private sealed class DenySecret : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName == nameof(CqLine.Secret) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private SpoModel Tenants(ISpoQueryFilter? seam = null, ISpoFieldAccess? access = null)
    {
        var builder = new SpoModelBuilder().AddModule<CollectionConditionModule>().UseTenantMode();
        if (seam is not null)
            builder.UseQueryFilter(seam);
        if (access is not null)
            builder.UseFieldAccess(access);
        return builder.Build(NewProvider());
    }

    private ISpoObjectSpace OpenAs(SpoModel model, Guid tenant, string user = "alice") =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => (b.UserId, b.TenantId) = (user, tenant)));

    // The same order ids in both tenants. A: order 1 has lines 10 (alice) and 30 (bob) and -5 (hidden by the global filter); order 2 only
    // the hidden -5; order 3 none. B: order 1 has one line of 99.
    private void SeedTenants(SpoModel model)
    {
        foreach (var (tenant, user) in new[] { (TenantA, "alice"), (TenantB, "alice") })
            using (var space = OpenAs(model, tenant, user))
            {
                for (var i = 1; i <= 3; i++)
                    space.CreateObject<CqOrder>(i).Name = "o" + i;
                space.CommitChanges();
            }
        (Guid Tenant, string User, int Id, int Amount, int Order)[] lines =
            [(TenantA, "alice", 1, 10, 1), (TenantA, "bob", 2, 30, 1), (TenantA, "alice", 3, -5, 1), (TenantA, "alice", 4, -5, 2), (TenantB, "alice", 1, 99, 1)];
        foreach (var (tenant, user, id, amount, order) in lines)
            using (var space = OpenAs(model, tenant, user))
            {
                var line = space.CreateObject<CqLine>(id);
                (line.Amount, line.Order) = (amount, space.GetObjectByKey<CqOrder>(order));
                space.CommitChanges();
            }
    }

    [ConformanceFact]
    public void AChildOfAnotherTenantNeverMakesAnOwnerMatchOrChangesACount()
    {
        var model = Tenants();
        SeedTenants(model);
        using var a = OpenAs(model, TenantA);
        using var b = OpenAs(model, TenantB);

        Assert.Empty(Ids(a.Query<CqOrder>().Where(o => o.Lines.Any(l => l.Amount > 50))));
        Assert.Empty(Ids(a.Query<CqOrder>().Where(o => o.Lines.Sum(l => l.Amount) > 50)));
        Assert.Equal([1], Ids(b.Query<CqOrder>().Where(o => o.Lines.Sum(l => l.Amount) > 50)));
        Assert.Equal([1], Ids(b.Query<CqOrder>().Where(o => o.Lines.Any(l => l.Amount > 50))));
        Assert.Equal([1], Ids(a.Query<CqOrder>().Where(o => o.Lines.Count() == 2)));
        Assert.Equal([2, 3], Ids(b.Query<CqOrder>().Where(o => o.Lines.Count() == 0)));
        Assert.Equal([1, 2, 3], Ids(b.Query<CqOrder>().Where(o => o.Lines.All(l => l.Amount > 98))));
        Assert.Equal([2, 3], Ids(b.Query<CqOrder>().Where(o => o.Lines.All(l => l.Amount > 100))));
    }

    [ConformanceFact]
    public void AChildTheGlobalFilterHidesLooksLikeNoChildForEveryQuantifier()
    {
        var model = Tenants();
        SeedTenants(model);
        using var a = OpenAs(model, TenantA);

        // Order 2 holds only a hidden line: exactly like the childless order 3.
        Assert.Equal([1], Ids(a.Query<CqOrder>().Where(o => o.Lines.Any())));
        Assert.Empty(Ids(a.Query<CqOrder>().Where(o => o.Lines.Any(l => l.Amount < 0))));
        Assert.Equal([2, 3], Ids(a.Query<CqOrder>().Where(o => o.Lines.All(l => l.Amount > 100))));
        Assert.Equal([2, 3], Ids(a.Query<CqOrder>().Where(o => o.Lines.Count() == 0)));
        Assert.Equal([2, 3], Ids(a.Query<CqOrder>().Where(o => !o.Lines.Any())));
    }

    [ConformanceFact]
    public void ARowFilterOnTheChildTypeHidesTheOthersLinesFromEveryQuantifier()
    {
        var model = Tenants(new OwnLinesOnly());
        SeedTenants(model);
        using var alice = OpenAs(model, TenantA);
        using var bob = OpenAs(model, TenantA, "bob");

        // Alice sees line 1 (10) of order 1; bob's line of 30 is no child for her. Bob sees only his own.
        Assert.Empty(Ids(alice.Query<CqOrder>().Where(o => o.Lines.Max(l => l.Amount) > 20)));
        Assert.Equal([1], Ids(bob.Query<CqOrder>().Where(o => o.Lines.Max(l => l.Amount) > 20)));
        Assert.Empty(Ids(alice.Query<CqOrder>().Where(o => o.Lines.Any(l => l.Amount > 20))));
        Assert.Equal([1], Ids(bob.Query<CqOrder>().Where(o => o.Lines.Any(l => l.Amount > 20))));
        Assert.Equal([1], Ids(alice.Query<CqOrder>().Where(o => o.Lines.Count() == 1)));
        Assert.Equal([1, 2, 3], Ids(alice.Query<CqOrder>().Where(o => o.Lines.All(l => l.Amount < 20))));
        Assert.Equal([2, 3], Ids(bob.Query<CqOrder>().Where(o => o.Lines.Count() == 0)));
    }

    [ConformanceFact]
    public void NullableChildPredicatesUseLinqTruthValuesAfterRowFiltering()
    {
        var model = Tenants(new OwnLinesOnly());
        SeedTenants(model);
        using (var write = OpenAs(model, TenantA, "bob"))
        {
            write.GetObjectByKey<CqLine>(2)!.OptionalAmount = 30;
            write.CommitChanges();
        }

        using var alice = OpenAs(model, TenantA);
        using var bob = OpenAs(model, TenantA, "bob");
        var aliceOrders = alice.Query<CqOrder>();
        var bobOrders = bob.Query<CqOrder>();

        // Alice sees a null on order 1; Bob sees a positive value. Orders 2 and 3 have no visible children.
        Assert.Equal([1], Ids(aliceOrders.Where(o => o.Lines.Any(l => l.OptionalAmount == null))));
        Assert.Empty(Ids(bobOrders.Where(o => o.Lines.Any(l => l.OptionalAmount == null))));
        Assert.Equal([2, 3], Ids(aliceOrders.Where(o => o.Lines.All(l => l.OptionalAmount > 0))));
        Assert.Equal([1, 2, 3], Ids(bobOrders.Where(o => o.Lines.All(l => l.OptionalAmount > 0))));
        Assert.Equal([1], Ids(aliceOrders.Where(o => o.Lines.Count(l => l.OptionalAmount == null) == 1)));
        Assert.Empty(Ids(bobOrders.Where(o => o.Lines.Count(l => l.OptionalAmount == null) == 1)));
    }

    [ConformanceFact]
    public void ADeniedChildFieldInTheConditionIsTheFieldAccessErrorAndOtherFieldsStillWork()
    {
        var model = Tenants(access: new DenySecret());
        SeedTenants(model);
        using var a = OpenAs(model, TenantA);

        var refused = Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoFieldNotGrantedException>(() => Ids(a.Query<CqOrder>().Where(o => o.Lines.Any(l => l.Secret > 0))));
        Assert.Contains(nameof(CqLine.Secret), refused.Message, StringComparison.Ordinal);
        var aggregate = Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoFieldNotGrantedException>(() =>
            Ids(a.Query<CqOrder>().Where(o => o.Lines.Sum(l => l.Secret) > 0)));
        Assert.Contains(nameof(CqLine.Secret), aggregate.Message, StringComparison.Ordinal);
        Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoFieldNotGrantedException>(() =>
            a.Query<CqOrder>().Select(o => o.Lines.Sum(l => l.Secret)).ToList());
        Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoFieldNotGrantedException>(() =>
            a.Query<CqOrder>().OrderBy(o => o.Lines.Max(l => (int?)l.Secret)).ToList());
        Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoFieldNotGrantedException>(() =>
            Ids(a.Query<CqOrder>().Where(o => o.Children.Any(c => c.Lines.Any(l => l.Secret == 1)))));
        Assert.Equal([1], Ids(a.Query<CqOrder>().Where(o => o.Lines.Any(l => l.Amount > 5))));
    }

    [ConformanceFact]
    public void ManyToManyLinksOfAnotherTenantNeverMatch()
    {
        var model = Tenants();
        foreach (var tenant in new[] { TenantA, TenantB })
            using (var space = OpenAs(model, tenant))
            {
                var order = space.CreateObject<CqOrder>(1);
                var tag = space.CreateObject<CqTag>(1);
                tag.Label = tenant == TenantA ? "a" : "b";
                order.Tags.Add(tag);
                space.CommitChanges();
            }
        using var a = OpenAs(model, TenantA);

        Assert.Equal([1], Ids(a.Query<CqOrder>().Where(o => o.Tags.Any(t => t.Label == "a"))));
        Assert.Empty(Ids(a.Query<CqOrder>().Where(o => o.Tags.Any(t => t.Label == "b"))));
        Assert.Equal([1], Ids(a.Query<CqOrder>().Where(o => o.Tags.Count() == 1)));
    }

    private sealed class UpdateNeedsLines : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == CqOrder.SpoMetadata.ClrName && operation == SpoOperation.Update ? SpoFilter.FromLambda<CqOrder>(o => o.Lines.Any()) : null;
    }

    [ConformanceFact]
    public void AWriteFilterWithAConditionOverChildrenIsRefusedNeverPassed()
    {
        var model = new SpoModelBuilder().AddModule<CollectionConditionModule>().UseQueryFilter(new UpdateNeedsLines()).Build(NewProvider());
        using var seed = Open(new SpoModelBuilder().AddModule<CollectionConditionModule>().Build(NewProvider()));
        seed.CreateObject<CqOrder>(1).Name = "o";
        seed.CommitChanges();
        using var space = Open(model);
        space.GetObjectByKey<CqOrder>(1)!.Name = "changed";

        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(space.CommitChanges).Code);
    }
}
