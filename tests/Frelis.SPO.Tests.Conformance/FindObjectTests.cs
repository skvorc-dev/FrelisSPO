using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("e2003fe0-5191-4877-a3ed-0a0f7f457414")]
public partial class FoItem : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
    [SpoField(3)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
    [SpoField(4)] public bool Active { get => field; set => SetPropertyValue(nameof(Active), ref field, value); }
}

[SpoEntity("fb496702-e907-45b2-b723-52ba1d56de94")]
public partial class FoCode : SPOLiteObject<string>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

public sealed class FindModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FoItem.SpoMetadata, FoCode.SpoMetadata, PricedLine.SpoMetadata];
}

/// <summary><c>FindObject</c> and <c>FindObjectAsync</c> with a plan cached per expression shape (card P1.F5.1b, D-80).</summary>
public abstract class FindObjectTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly List<SpoQuery> _statements = [];

    // Keys in a known order: K(1) < K(2) < K(3).
    private static Guid K(int n) => Guid.Parse($"0198a7c2-5b1e-7c3d-9a4f-00000000000{n}");

    private SpoModel Model(bool logged = false) => new SpoModelBuilder().AddModule<FindModule>()
        .UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger })
        .Build(logged ? CommitFaultProvider.Wrap(NewProvider(), onQuery: _statements.Add) : NewProvider());

    private static FoItem Item(ISpoObjectSpace space, int key, string name, int rank, string? note = null, bool active = true)
    {
        var item = space.CreateObject<FoItem>(K(key));
        item.Name = name;
        item.Rank = rank;
        item.Note = note;
        item.Active = active;
        return item;
    }

    // Three items, created in the reverse of their key order: "c" (key 3), "b" (key 2), "a" (key 1). "a" and "b" share rank 5.
    private void Seed(SpoModel model)
    {
        using var space = Open(model);
        Item(space, 3, "c", 7, note: "n", active: false);
        Item(space, 2, "b", 5);
        Item(space, 1, "a", 5, note: "n");
        space.CreateObject<FoCode>("x").Label = "ex";
        space.CommitChanges();
    }

    // One lambda, called with different values: the same expression shape every time.
    private static FoItem? ByRank(ISpoObjectSpace space, int rank) => space.FindObject<FoItem>(i => i.Rank == rank);

    private static FoItem? ByNote(ISpoObjectSpace space, string? note) => space.FindObject<FoItem>(i => i.Note == note);

    private static FoItem? ByFlagOrRank(ISpoObjectSpace space, bool flag, int rank) => space.FindObject<FoItem>(i => flag || i.Rank == rank);

    // ---- what is found ----

    [ConformanceFact]
    public async Task RuntimeTypeCallsUseTheSameReadPathsAndLifetime()
    {
        var model = Model();
        Seed(model);
        await using var space = Open(model);
        var entityType = typeof(FoItem);
        var filter = SpoFilter.Parse<FoItem>("Name eq 'b'");
        var query = space.Query(entityType);
        Assert.Equal(entityType, query.ElementType);
        Assert.Equal(3, Assert.IsAssignableFrom<IQueryable<FoItem>>(query).Count());

        var entity = space.GetObjectByKey(entityType, K(2));
        Assert.IsType<FoItem>(entity);
        Assert.Same(entity, await space.GetObjectByKeyAsync(entityType, K(2), CancellationToken.None));
        Assert.Same(entity, space.FindObject(entityType, filter));
        Assert.Same(entity, await space.FindObjectAsync(entityType, filter, CancellationToken.None));
        Assert.Throws<SpoObjectSpaceException>(() => space.Query(typeof(object)));
        Assert.Throws<ArgumentException>(() => space.FindObject(typeof(FoCode), filter));
        Assert.False(space.IsDisposed);
        await space.DisposeAsync();
        Assert.True(space.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => space.Query(entityType));
    }

    [ConformanceFact]
    public async Task ATrackedObjectOfAnotherClassOfTheHierarchyIsNotFoundByKey()
    {
        var model = new SpoModelBuilder().AddModule<HierarchyAssociationModule>().Build(NewProvider());
        var id = Guid.CreateVersion7();
        using (var seed = Open(model))
        {
            seed.CreateObject<HaInvoice>(id).Number = "I-1";
            seed.CommitChanges();
        }
        await using var space = Open(model);
        var invoice = space.GetObjectByKey<HaInvoice>(id)!;
        var filter = SpoFilter.FromLambda<HaCreditNote>(c => c.Id == id);

        Assert.Null(space.FindObject<HaCreditNote>(c => c.Id == id));
        Assert.Null(await space.FindObjectAsync<HaCreditNote>(c => c.Id == id));
        Assert.Null(space.FindObject<HaCreditNote>(filter));
        Assert.Same(invoice, space.FindObject<HaDocument>(d => d.Id == id));
    }

    [ConformanceFact]
    public void TheFirstMatchInKeyOrderIsReturnedAndNullWhenNoRowMatches()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);

        // "a" and "b" both have rank 5; "a" has the smaller key although it was inserted last.
        Assert.Equal("a", space.FindObject<FoItem>(i => i.Rank == 5)!.Name);
        Assert.Equal("c", space.FindObject<FoItem>(i => i.Rank > 5)!.Name);
        Assert.Equal("b", space.FindObject<FoItem>(i => i.Rank == 5 && i.Note == null)!.Name);
        Assert.Equal("c", space.FindObject<FoItem>(i => !i.Active)!.Name);
        Assert.Equal("b", space.FindObject<FoItem>(i => i.Name.StartsWith("b"))!.Name);
        Assert.Null(space.FindObject<FoItem>(i => i.Rank == 99));
        Assert.Null(space.FindObject<FoItem>(i => i.Name.Contains("zz")));
    }

    [ConformanceFact]
    public async Task TheAsyncFormFindsTheSameObjects()
    {
        var model = Model();
        Seed(model);
        await using var space = Open(model);

        Assert.Equal("a", (await space.FindObjectAsync<FoItem>(i => i.Rank == 5))!.Name);
        Assert.Equal("c", (await space.FindObjectAsync<FoItem>(i => i.Rank > 5, CancellationToken.None))!.Name);
        Assert.Null(await space.FindObjectAsync<FoItem>(i => i.Rank == 99));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.FindObjectAsync<FoItem>(i => i.Rank == 5, cancelled.Token));
    }

    [ConformanceFact]
    public void TheResultIsTrackedLikeAQueryResult()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);

        var found = space.FindObject<FoItem>(i => i.Name == "b")!;

        Assert.Same(found, space.GetObjectByKey<FoItem>(K(2)));
        Assert.Same(found, space.Query<FoItem>().Single(i => i.Name == "b"));
        Assert.Same(found, space.FindObject<FoItem>(i => i.Name == "b"));
        found.Rank = 6;
        space.CommitChanges();
        using var read = Open(model);
        Assert.Equal(6, read.GetObjectByKey<FoItem>(K(2))!.Rank);
        // The tracked instance wins with its in-memory value: the database row matches, the object returned is the tracked one.
        found.Rank = 60;
        Assert.Equal(60, space.FindObject<FoItem>(i => i.Rank == 6)!.Rank);
    }

    [ConformanceFact]
    public void ASoftDeletedRowAndAnObjectPendingDeleteAreNotFound()
    {
        var model = Model();
        Seed(model);
        using (var delete = Open(model))
        {
            delete.Delete(delete.GetObjectByKey<FoItem>(K(1))!);
            delete.CommitChanges();
        }

        using var space = Open(model);
        // "a" is soft-deleted: the next match by key is "b".
        Assert.Equal("b", space.FindObject<FoItem>(i => i.Rank == 5)!.Name);
        Assert.Null(space.FindObject<FoItem>(i => i.Name == "a"));

        // "b" pending delete in this ObjectSpace: left out, and nothing else has rank 5.
        space.Delete(space.GetObjectByKey<FoItem>(K(2))!);
        Assert.Null(space.FindObject<FoItem>(i => i.Rank == 5));
        Assert.Equal("c", space.FindObject<FoItem>(i => i.Rank >= 5)!.Name);
    }

    [ConformanceFact]
    public void ObjectsOnlyPendingInMemoryAreNotSearched()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        Item(space, 4, "new", 42);

        Assert.Null(space.FindObject<FoItem>(i => i.Rank == 42));
        space.CommitChanges();
        Assert.Equal("new", space.FindObject<FoItem>(i => i.Rank == 42)!.Name);
    }

    [ConformanceFact]
    public void ATypeOutsideTheModelIsNotQueryable()
    {
        using var space = Open(Model());

        Assert.Equal("SPO1088", Assert.Throws<SpoObjectSpaceException>(() => space.FindObject<ApOutsider>(o => o.Id == 1)).Code);
        Assert.Throws<ArgumentNullException>(() => space.FindObject<FoItem>((System.Linq.Expressions.Expression<Func<FoItem, bool>>)null!));
        Assert.Throws<ArgumentNullException>(() => space.FindObject<FoItem>((Abstractions.Query.SpoFilter)null!));
    }

    // ---- the plan cache ----

    [ConformanceFact]
    public void ASecondCallWithTheSameShapeAndOtherValuesReusesThePlan()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var plans = new PlanCounters(model);

        Assert.Equal("a", ByRank(space, 5)!.Name);
        Assert.Equal((0L, 1L, 1), (plans.Hits, plans.Misses, plans.Count));

        Assert.Equal("c", ByRank(space, 7)!.Name);
        Assert.Null(ByRank(space, 8));
        Assert.Equal((2L, 1L, 1), (plans.Hits, plans.Misses, plans.Count));

        // Another ObjectSpace of the same model reuses it too; another shape does not.
        using var other = Open(model);
        Assert.Equal("a", ByRank(other, 5)!.Name);
        Assert.Equal(3L, plans.Hits);
        Assert.Equal("c", other.FindObject<FoItem>(i => i.Rank >= 7)!.Name);
        Assert.Equal((3L, 2L, 2), (plans.Hits, plans.Misses, plans.Count));
    }

    [ConformanceFact]
    public void ANullValueAndANonNullValueGetDifferentPlansAndBothFindTheRightRows()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var plans = new PlanCounters(model);

        Assert.Equal("b", ByNote(space, null)!.Name); // IS NULL
        Assert.Equal("a", ByNote(space, "n")!.Name); // = value
        Assert.Equal((0L, 2L, 2), (plans.Hits, plans.Misses, plans.Count));

        Assert.Equal("b", ByNote(space, null)!.Name);
        Assert.Equal("a", ByNote(space, "n")!.Name);
        Assert.Null(ByNote(space, "other"));
        Assert.Equal((3L, 2L, 2), (plans.Hits, plans.Misses, plans.Count));
    }

    [ConformanceFact]
    public void ACapturedBooleanThatIsFoldedIsPartOfTheShape()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var plans = new PlanCounters(model);

        Assert.Equal("a", ByFlagOrRank(space, true, 7)!.Name); // true || …: every row matches, the first by key
        Assert.Equal("c", ByFlagOrRank(space, false, 7)!.Name); // false || Rank == 7
        Assert.Equal((0L, 2L, 2), (plans.Hits, plans.Misses, plans.Count));

        Assert.Equal("a", ByFlagOrRank(space, true, 99)!.Name);
        Assert.Null(ByFlagOrRank(space, false, 99));
        Assert.Equal("a", ByFlagOrRank(space, false, 5)!.Name);
        Assert.Equal((3L, 2L, 2), (plans.Hits, plans.Misses, plans.Count));
    }

    [ConformanceFact]
    public void AValueThatFailsACheckColdFailsTheSameWayOnACachedPlan()
    {
        var model = Model();
        using var space = Open(model);
        var line = space.CreateObject<PricedLine>();
        line.Amount = 1.50m;
        space.CommitChanges();
        PricedLine? ByAmount(decimal amount) => space.FindObject<PricedLine>(l => l.Amount == amount);

        // Cold: the first execution of the shape. 1.234 has more decimals than the declared scale of 2.
        var cold = Assert.Throws<SpoQueryNotSupportedException>(() => ByAmount(1.234m));
        Assert.Equal("SPO1013", cold.Code);

        Assert.Same(line, ByAmount(1.50m));
        var hitsBefore = new PlanCounters(model).Hits;
        var cached = Assert.Throws<SpoQueryNotSupportedException>(() => ByAmount(1.234m));
        Assert.Equal(cold.Message, cached.Message);
        Assert.True(new PlanCounters(model).Hits > hitsBefore); // the plan was reused, and the check still ran
        Assert.DoesNotContain("1.234", cached.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AnUnsupportedOperatorIsRefusedAsAQueryRefusesItAndNamesTheOperatorOnly()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var secret = "secret-value";

        var find = Assert.Throws<SpoQueryNotSupportedException>(() => space.FindObject<FoItem>(i => i.Name.ToUpper(System.Globalization.CultureInfo.InvariantCulture) == secret));
        var query = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<FoItem>().FirstOrDefault(i => i.Name.ToUpper(System.Globalization.CultureInfo.InvariantCulture) == secret));

        Assert.Equal("SPO1013", find.Code);
        Assert.Equal(query.Message, find.Message);
        Assert.DoesNotContain(secret, find.Message, StringComparison.Ordinal);
        // Never evaluated on the client, also not the second time, and nothing was cached for it.
        Assert.Throws<SpoQueryNotSupportedException>(() => space.FindObject<FoItem>(i => i.Name.ToUpper(System.Globalization.CultureInfo.InvariantCulture) == secret));
        Assert.Throws<SpoQueryNotSupportedException>(() => space.FindObject<FoItem>(i => string.CompareOrdinal(i.Name, i.Note) < 0));
        Assert.Equal(0, new PlanCounters(model).Count);
    }

    [ConformanceFact]
    public void TheCacheIsBoundedAndARecentlyUsedPlanStays()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var plans = new PlanCounters(model);
        var capacity = model.StatementCache!.Capacity;

        // Twelve atoms (a column and an operator each); shape n is a non-empty subset of them joined by || (n up to 4095) or && (above): one distinct shape per n.
        static Expression<Func<FoItem, bool>> Shape(int n)
        {
            var x = Expression.Parameter(typeof(FoItem), "i");
            var rank = Expression.Property(x, nameof(FoItem.Rank));
            var name = Expression.Property(x, nameof(FoItem.Name));
            var note = Expression.Property(x, nameof(FoItem.Note));
            Expression[] atoms =
            [
                Expression.Equal(rank, Expression.Constant(5)), Expression.NotEqual(rank, Expression.Constant(5)), Expression.LessThan(rank, Expression.Constant(5)),
                Expression.GreaterThan(rank, Expression.Constant(5)), Expression.LessThanOrEqual(rank, Expression.Constant(5)), Expression.GreaterThanOrEqual(rank, Expression.Constant(5)),
                Expression.Equal(name, Expression.Constant("a")), Expression.NotEqual(name, Expression.Constant("a")),
                Expression.Equal(note, Expression.Constant("n")), Expression.NotEqual(note, Expression.Constant("n")),
                Expression.Property(x, nameof(FoItem.Active)), Expression.Not(Expression.Property(x, nameof(FoItem.Active))),
            ];
            var subset = (n - 1) % 4095 + 1;
            var and = n > 4095;
            Expression? body = null;
            for (var bit = 0; bit < atoms.Length; bit++)
                if ((subset & (1 << bit)) != 0)
                    body = body is null ? atoms[bit] : and ? Expression.AndAlso(body, atoms[bit]) : Expression.OrElse(body, atoms[bit]);
            return Expression.Lambda<Func<FoItem, bool>>(body!, x);
        }

        const int Shapes = 4095;
        Assert.True(capacity < Shapes);
        for (var n = 1; n <= Shapes; n++)
        {
            _ = space.FindObject(Shape(n)); // only the plan matters here
            if (n % 50 == 0)
                _ = space.FindObject(Shape(1)); // shape 1 stays in use
        }

        Assert.True(plans.Count <= capacity);
        var hits = plans.Hits;
        _ = space.FindObject(Shape(1)); // the one in use is still there
        Assert.Equal(hits + 1, plans.Hits);
        var missesBefore = plans.Misses;
        _ = space.FindObject(Shape(2)); // an old one went out: translated again
        Assert.Equal(missesBefore + 1, plans.Misses);
    }

    // ---- identity map first ----

    [ConformanceFact]
    public void AKeyOnlyPredicateOnATrackedObjectRunsNoStatement()
    {
        var model = Model(logged: true);
        Seed(model);
        using var space = Open(model);
        var tracked = space.GetObjectByKey<FoItem>(K(2))!;
        var code = space.GetObjectByKey<FoCode>("x")!;
        var (id, missing) = (K(2), K(3));
        _statements.Clear();

        Assert.Same(tracked, space.FindObject<FoItem>(i => i.Id == id));
        Assert.Same(tracked, space.FindObject<FoItem>(i => id == i.Id));
        Assert.Same(code, space.FindObject<FoCode>(c => c.Id == "x"));
        Assert.Empty(_statements);

        // Not tracked: one statement, and the object is tracked afterwards.
        var loaded = space.FindObject<FoItem>(i => i.Id == missing)!;
        Assert.Equal("c", loaded.Name);
        Assert.Single(_statements);
        Assert.Same(loaded, space.FindObject<FoItem>(i => i.Id == missing));
        Assert.Single(_statements);

        // A key comparison with more to it is a normal search.
        Assert.Null(space.FindObject<FoItem>(i => i.Id == id && i.Rank == 99));
        Assert.Equal(2, _statements.Count);

        // A tracked object pending delete is not found, still without a statement; a new object is found by its key.
        space.Delete(tracked);
        Assert.Null(space.FindObject<FoItem>(i => i.Id == id));
        var created = Item(space, 4, "new", 1);
        var createdId = created.Id;
        Assert.Same(created, space.FindObject<FoItem>(i => i.Id == createdId));
        Assert.Equal(2, _statements.Count);
    }

    [ConformanceFact]
    public async Task AKeyOnlyFilterSeesPendingInsertsAndHidesPendingDeletes()
    {
        var model = Model();
        Seed(model);
        await using var space = Open(model);
        var pendingDelete = space.Query<FoItem>().Single(i => i.Rank == 7);
        space.Delete(pendingDelete);
        var draft = Item(space, 4, "new", 42);
        var draftId = draft.Id;
        var deletedId = pendingDelete.Id;
        var byDraftId = SpoFilter.FromLambda<FoItem>(i => i.Id == draftId);
        var byDeletedId = SpoFilter.FromLambda<FoItem>(i => i.Id == deletedId);
        var byDraftRank = SpoFilter.FromLambda<FoItem>(i => i.Rank == 42);

        Assert.Same(draft, await space.FindObjectAsync<FoItem>(byDraftId));
        Assert.Null(await space.FindObjectAsync<FoItem>(byDeletedId));
        Assert.Null(await space.FindObjectAsync<FoItem>(byDraftRank));
        Assert.Null(await space.FindObjectAsync<FoItem>(i => i.Id == draftId && i.Rank == 42));
        Assert.Null(space.Query<FoItem>().SingleOrDefault(i => i.Id == draftId));
        Assert.Same(draft, space.GetObjectByKey<FoItem>(draftId));

        await space.CommitChangesAsync();
        Assert.Same(draft, await space.FindObjectAsync<FoItem>(byDraftRank));
        Assert.Same(draft, space.Query<FoItem>().Single(i => i.Id == draftId));
    }

    [ConformanceFact]
    public void TheStatementIsThePredicateOrderedByTheKeyAndLimitedToOneRow()
    {
        var model = Model(logged: true);
        Seed(model);
        using var space = Open(model);
        _statements.Clear();

        Assert.Equal("a", space.FindObject<FoItem>(i => i.Rank == 5)!.Name);

        var statement = Assert.Single(_statements);
        Assert.Equal(1, statement.Take);
        Assert.Null(statement.Skip);
        var order = Assert.Single(statement.OrderBy);
        Assert.Equal(("Id", false), (order.Column, order.Descending));
        // The predicate and the soft-delete filter, nothing else.
        var where = Assert.IsType<SpoAndPredicate>(statement.Where);
        Assert.Equal(new SpoComparisonPredicate("Rank", SpoComparisonOperator.Equal, 5), where.Left);
        Assert.Equal(new SpoComparisonPredicate("IsDeleted", SpoComparisonOperator.Equal, false) { IsFixed = true }, where.Right);
    }
}
