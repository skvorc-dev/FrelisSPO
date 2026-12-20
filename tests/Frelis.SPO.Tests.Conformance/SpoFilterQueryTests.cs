using System.Linq.Expressions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// <see cref="SpoFilter"/> as the one criteria model on the database (card P1.F18.5b): <c>query.Where(filter)</c> and
/// <c>space.FindObject&lt;T&gt;(filter)</c> select the rows the equivalent lambda selects, in every input form, and a filter is rendered once
/// per shape key.
/// </summary>
public abstract class SpoFilterQueryTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid BranchA = new("0199e100-0000-7000-8000-0000000000a1");
    private static readonly Guid BranchB = new("0199e100-0000-7000-8000-0000000000b2");
    private static readonly Guid CustomerKey = new("0199e100-0000-7000-8000-0000000000f1");

    private SpoModel Model() => new SpoModelBuilder().AddModule<SpoFilterModule>().Build(NewProvider());

    private static readonly (string Title, string? Note, int Rank, Guid? Branch, SfState State, bool HasCustomer)[] Rows =
    [
        ("alpha", null, 1, null, SfState.Draft, false),
        ("beta", "", 2, BranchA, SfState.Open, true),
        ("gamma", "50%_off", 3, BranchB, SfState.Closed, true),
        ("delta", "note", 4, BranchA, SfState.Open, false),
        ("x' OR '1'='1", "50 off", 5, BranchB, SfState.Draft, false),
    ];

    private List<SfTask> Seed(SpoModel model, string user = "seeder")
    {
        using var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = user));
        var customer = space.CreateObject<SfCustomer>(CustomerKey);
        customer.Name = "c";
        var created = new List<SfTask>();
        foreach (var row in Rows)
        {
            var task = space.CreateObject<SfTask>();
            task.Title = row.Title;
            task.Note = row.Note;
            task.Rank = row.Rank;
            task.Code = Guid.CreateVersion7();
            task.Branch = row.Branch;
            task.State = row.State;
            task.Stage = row.State;
            task.Customer = row.HasCustomer ? customer : null;
            created.Add(task);
        }
        space.CommitChanges();
        return created;
    }

    private static List<string> Titles(IQueryable<SfTask> query) => [.. query.ToList().Select(t => t.Title).Order(StringComparer.Ordinal)];

    [ConformanceFact]
    public void WhereWithAFilterSelectsTheRowsOfTheLambdaInEveryForm()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        (Expression<Func<SfTask, bool>> Lambda, string Text)[] cases =
        [
            (x => x.Rank > 2, "Rank gt 2"),
            (x => x.Note != "note", "Note ne 'note'"),
            (x => x.Note == null || x.Note.Contains("%_"), "Note eq null or Note contains '%_'"),
            (x => x.Branch != BranchA, $"Branch ne '{BranchA}'"),
            // A lambda Where has no set membership; the text form's list selects the same rows.
            ((x => (x.Rank == 2 || x.Rank == 4 || x.Rank == 5) && x.State == SfState.Draft), "Rank in (2, 4, 5) and State eq 'Draft'"),
            (x => x.Stage != SfState.Open && x.Customer!.Id == CustomerKey, $"Stage ne 'Open' and Customer.Id eq '{CustomerKey}'"),
            (x => !(x.Title.StartsWith("a", StringComparison.Ordinal) || x.Customer == null), "not (Title startswith 'a' or Customer eq null)"),
            (x => x.Title == "x' OR '1'='1", "Title eq 'x'' OR ''1''=''1'"),
        ];
        foreach (var (lambda, text) in cases)
        {
            var expected = Titles(space.Query<SfTask>().Where(lambda));
            Assert.NotEmpty(expected);
            var filter = SpoFilter.FromLambda(lambda);
            Assert.Equal(expected, Titles(space.Query<SfTask>().Where(filter)));
            Assert.Equal(expected, Titles(space.Query<SfTask>().Where(SpoFilter.Parse<SfTask>(text))));
            Assert.Equal(expected, Titles(space.Query<SfTask>().Where(SpoFilter.FromJson<SfTask>(filter.ToJson()))));
        }
    }

    [ConformanceFact]
    public void AFilterCombinesWithLambdasSortsCountsAndPaging()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var filter = SpoFilter.Parse<SfTask>("Rank ge ?", [2]);

        var page = space.Query<SfTask>().Where(x => x.Note != null).Where(filter).OrderBy("Rank desc").Skip(1).Take(2).ToList();
        Assert.Equal(["delta", "gamma"], page.Select(t => t.Title));
        Assert.Equal(4, space.Query<SfTask>().Where(filter).Count());
        Assert.True(space.Query<SfTask>().Where(filter).Where(SpoFilter.Parse<SfTask>("Title eq 'beta'")).Any());
        Assert.Empty(space.Query<SfTask>().Where(filter).Where(SpoFilter.False).ToList());
        Assert.Equal(5, space.Query<SfTask>().Where(SpoFilter.True).Count());
    }

    [ConformanceFact]
    public void AFilterAfterPagingOrForAnotherClassIsRefused()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var filter = SpoFilter.Parse<SfTask>("Rank ge 2");

        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<SfTask>().Take(2).Where(filter).ToList()).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<SfTask>().Skip(1).Where(filter).Count()).Code);
        var other = SpoFilter.FromLambda<SfCustomer>(c => c.Name == "c");
        Assert.Throws<ArgumentException>(() => space.Query<SfTask>().Where(other));
        Assert.Throws<ArgumentException>(() => space.FindObject<SfTask>(other));
        Assert.Throws<ArgumentNullException>(() => space.Query<SfTask>().Where((SpoFilter)null!));
    }

    [ConformanceFact]
    public void FindObjectWithAFilterUsesOnePlanPerShapeAndFindsWhatTheLambdaFinds()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var plans = new PlanCounters(model);

        foreach (var rank in new[] { 1, 3, 5, 9 })
        {
            var expected = space.FindObject<SfTask>(x => x.Rank == rank);
            Assert.Same(expected, space.FindObject<SfTask>(SpoFilter.Parse<SfTask>("Rank eq ?", [rank])));
        }
        // One plan for the lambda and one for the filter; every later call reused its plan.
        Assert.Equal((6L, 2L, 2), (plans.Hits, plans.Misses, plans.Count));

        // Lists of the same size share a plan; a null value is another shape.
        Assert.Equal("beta", space.FindObject<SfTask>(SpoFilter.Parse<SfTask>("Title in ('beta', 'zeta')"))!.Title);
        Assert.Equal("delta", space.FindObject<SfTask>(SpoFilter.Parse<SfTask>("Title in ('delta', 'omega')"))!.Title);
        Assert.Equal("alpha", space.FindObject<SfTask>(SpoFilter.Parse<SfTask>("Note eq null"))!.Title);
        Assert.Equal("delta", space.FindObject<SfTask>(SpoFilter.Parse<SfTask>("Note eq 'note'"))!.Title);
        Assert.Equal((7L, 5L, 5), (plans.Hits, plans.Misses, plans.Count));

        // Where(SpoFilter) caches the whole query, apart from the terminal plan used by FindObject.
        Assert.Equal(["x' OR '1'='1"], Titles(space.Query<SfTask>().Where(SpoFilter.Parse<SfTask>("Rank eq ?", [5]))));
        Assert.Equal((7L, 6L, 6), (plans.Hits, plans.Misses, plans.Count));
        Assert.Equal(["beta"], Titles(space.Query<SfTask>().Where(SpoFilter.Parse<SfTask>("Rank eq ?", [2]))));
        Assert.Equal((8L, 6L, 6), (plans.Hits, plans.Misses, plans.Count));
    }

    [ConformanceFact]
    public async Task FindObjectAsyncWithAFilterAndTheIdentityMap()
    {
        var model = Model();
        var rows = Seed(model);
        using var space = Open(model);
        var gamma = await space.FindObjectAsync<SfTask>(SpoFilter.Parse<SfTask>("Title eq ?", ["gamma"]));
        Assert.NotNull(gamma);
        Assert.Same(gamma, await space.FindObjectAsync<SfTask>(SpoFilter.Parse<SfTask>("Id eq ?", [gamma.Id])));
        Assert.Same(gamma, space.FindObject<SfTask>(SpoFilter.FromLambda<SfTask>(x => x.Id == rows[2].Id)));
        Assert.Null(await space.FindObjectAsync<SfTask>(SpoFilter.Parse<SfTask>("Rank gt 100")));
        space.Delete(gamma);
        Assert.Null(space.FindObject<SfTask>(SpoFilter.FromLambda<SfTask>(x => x.Id == rows[2].Id)));
    }

    [ConformanceFact]
    public void AFilterWithAContextValueReadsTheContextOfEachCallAndIsNeverACachedPlan()
    {
        var model = Model();
        Seed(model, user: "u-1");
        var mine = SpoFilter.FromLambda<SfTask>(x => x.CreatedBy == SpoFilterContext.UserId && x.Rank == 3);
        var plans = new PlanCounters(model);

        using (var first = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "u-1")))
        {
            Assert.Equal("gamma", first.FindObject<SfTask>(mine)!.Title);
            Assert.Equal(["gamma"], Titles(first.Query<SfTask>().Where(mine)));
        }
        using (var second = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "u-2")))
        {
            Assert.Null(second.FindObject<SfTask>(mine));
            Assert.Empty(Titles(second.Query<SfTask>().Where(mine)));
        }
        Assert.Equal(0, plans.Count);
    }

    [ConformanceFact]
    public void HostileValuesInAFilterStayParameters()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        Assert.Equal(["x' OR '1'='1"], Titles(space.Query<SfTask>().Where(SpoFilter.Parse<SfTask>("Title eq ?", ["x' OR '1'='1"]))));
        Assert.Empty(Titles(space.Query<SfTask>().Where(SpoFilter.Parse<SfTask>("Title eq ?", ["' OR 1=1 --"]))));
        Assert.Empty(Titles(space.Query<SfTask>().Where(SpoFilter.Parse<SfTask>("Title eq ?", ["a'; DROP TABLE SfTask; --"]))));
        Assert.Equal(["gamma"], Titles(space.Query<SfTask>().Where(SpoFilter.Parse<SfTask>("Note contains ?", ["%_"]))));
        Assert.Empty(Titles(space.Query<SfTask>().Where(SpoFilter.Parse<SfTask>("Note startswith ?", ["%"]))));
        var stored = SpoFilter.FromJson<SfTask>(SpoFilter.FromLambda<SfTask>(x => x.Title == "x' OR '1'='1" || x.Note == "/* */;").ToJson());
        Assert.Equal(["x' OR '1'='1"], Titles(space.Query<SfTask>().Where(stored)));
        Assert.Equal(5, space.Query<SfTask>().Count());
    }

    [ConformanceFact]
    public void BulkUpdateAndDeleteTakeAFilter()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var high = SpoFilter.Parse<SfTask>("Rank ge ?", [4]);

        Assert.Equal(2, space.Query<SfTask>().Where(high).ExecuteUpdate(s => s.Set(x => x.Note, "bulk")));
        Assert.Equal(["delta", "x' OR '1'='1"], Titles(space.Query<SfTask>().Where(x => x.Note == "bulk")));
        Assert.Equal(1, space.Query<SfTask>().Where(SpoFilter.FromLambda<SfTask>(x => x.Title == "alpha")).ExecuteDelete());
        Assert.Equal(4, space.Query<SfTask>().Count());
        Assert.Equal(1, space.Query<SfTask>().OnlyDeleted().Where(SpoFilter.Parse<SfTask>("Rank eq 1")).Count());
        // A hostile value in a bulk filter stays a parameter: nothing matches, nothing changes.
        Assert.Equal(0, space.Query<SfTask>().Where(SpoFilter.Parse<SfTask>("Title eq ?", ["' OR 1=1 --"])).ExecuteDelete());
        Assert.Equal(4, space.Query<SfTask>().Count());
    }
}
