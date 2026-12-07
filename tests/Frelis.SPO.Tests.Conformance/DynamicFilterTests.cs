using System.Linq.Expressions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Text filters, JSON filters and text sorts (card P1.F18.5) run on the database: each selects the rows its lambda selects in memory, and
/// a text sort returns the order of the LINQ sort.
/// </summary>
/// <remarks>The suite runs the rendered predicate as the restriction of a query root.</remarks>
public abstract class DynamicFilterTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid BranchA = new("0199e000-0000-7000-8000-0000000000a1");
    private static readonly Guid BranchB = new("0199e000-0000-7000-8000-0000000000b2");
    private static readonly Guid CustomerKey = new("0199e000-0000-7000-8000-0000000000f1");
    private static readonly DateTime Noon = new(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);

    private SpoModel Model() => new SpoModelBuilder().AddModule<SpoFilterModule>().Build(NewProvider());

    private static readonly (string Title, string? Note, int Rank, long? Size, DateTime? Due, Guid? Branch, SfState State, bool Active, bool HasCustomer)[] Rows =
    [
        ("alpha", null, 1, null, null, null, SfState.Draft, true, false),
        ("Alpha", "", 2, 20, Noon.AddDays(-1), BranchA, SfState.Open, false, true),
        ("beta", "50%_off", 3, 30, Noon, BranchB, SfState.Closed, true, true),
        ("čaj", "note", 4, null, Noon.AddDays(1), BranchA, SfState.Open, false, false),
        ("x' OR '1'='1", "50 off", 5, 50, null, BranchB, SfState.Draft, true, false),
    ];

    private List<SfTask> Seed(SpoModel model)
    {
        using var space = Open(model);
        var customer = space.CreateObject<SfCustomer>(CustomerKey);
        customer.Name = "c";
        var created = new List<SfTask>();
        foreach (var row in Rows)
        {
            var task = space.CreateObject<SfTask>();
            task.Title = row.Title;
            task.Note = row.Note;
            task.Rank = row.Rank;
            task.Size = row.Size;
            task.Due = row.Due;
            task.Code = Guid.CreateVersion7();
            task.Branch = row.Branch;
            task.State = row.State;
            task.Stage = row.State;
            task.Active = row.Active;
            task.Customer = row.HasCustomer ? customer : null;
            created.Add(task);
        }
        space.CommitChanges();
        return created;
    }

    private static List<string> Titles(ISpoObjectSpace space, SpoModel model, SpoFilter filter)
    {
        var info = model.FindEntity(typeof(SfTask))!; // Safe: the module registers SfTask.
        var predicate = FilterRenderer.Render(filter, info, null, null, model.Provider.Name);
        return [.. new SpoQueryable<SfTask>((SpoObjectSpace)space, typeof(SfTask), predicate).AsEnumerable().Select(t => t.Title).Order(StringComparer.Ordinal)];
    }

    private void TextEqualsMemory(params (string Text, string Json, Expression<Func<SfTask, bool>> Lambda)[] cases)
    {
        var model = Model();
        var rows = Seed(model);
        using var space = Open(model);
        foreach (var (text, json, lambda) in cases)
        {
            var expected = rows.Where(lambda.Compile()).Select(t => t.Title).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(expected, Titles(space, model, SpoFilter.Parse<SfTask>(text)));
            Assert.Equal(expected, Titles(space, model, SpoFilter.FromJson<SfTask>(json.Replace('\'', '"'))));
        }
    }

    [ConformanceFact]
    public void TextAndJsonFiltersSelectTheRowsTheLambdaSelectsInMemory() => TextEqualsMemory(
        ("Title eq 'alpha'", "{'field':'Title','op':'eq','value':'alpha'}", x => x.Title == "alpha"),
        ("Note ne 'note'", "{'field':'Note','op':'ne','value':'note'}", x => x.Note != "note"),
        ("Note eq null", "{'field':'Note','op':'eq','value':null}", x => x.Note == null),
        ("Rank gt 2 and Active eq true", "{'logic':'and','filters':[{'field':'Rank','op':'gt','value':2},{'field':'Active','op':'eq','value':true}]}", x => x.Rank > 2 && x.Active),
        ("Size ge 30 or Size eq null", "{'logic':'or','filters':[{'field':'Size','op':'ge','value':30},{'field':'Size','op':'eq','value':null}]}", x => x.Size >= 30 || x.Size == null),
        ("Due lt '2026-11-17T12:00:00Z'", "{'field':'Due','op':'lt','value':'2026-11-17T12:00:00Z'}", x => x.Due < Noon),
        ("State eq 'Open'", "{'field':'State','op':'eq','value':'Open'}", x => x.State == SfState.Open),
        ("Stage ne 'Open'", "{'field':'Stage','op':'ne','value':'Open'}", x => x.Stage != SfState.Open),
        ($"Branch eq '{BranchA}'", $"{{'field':'Branch','op':'eq','value':'{BranchA}'}}", x => x.Branch == BranchA),
        ($"Branch in ('{BranchB}', null)", $"{{'field':'Branch','op':'in','value':['{BranchB}',null]}}", x => x.Branch == BranchB || x.Branch == null),
        ("not (Branch in ('" + BranchB + "', null))", "{'logic':'not','filters':[{'field':'Branch','op':'in','value':['" + BranchB + "',null]}]}", x => !(x.Branch == BranchB || x.Branch == null)),
        ("Title startswith 'Al'", "{'field':'Title','op':'startswith','value':'Al'}", x => x.Title.StartsWith("Al", StringComparison.Ordinal)),
        ("Title endswith 'a'", "{'field':'Title','op':'endswith','value':'a'}", x => x.Title.EndsWith("a", StringComparison.Ordinal)),
        ("Title contains 'č'", "{'field':'Title','op':'contains','value':'č'}", x => x.Title.Contains("č")),
        // Null rule: a match on a null value is false, so its negation holds (C# would throw).
        ("not Note contains 'o'", "{'logic':'not','filters':[{'field':'Note','op':'contains','value':'o'}]}", x => x.Note == null || !x.Note.Contains("o")),
        ("Customer.Id eq '" + CustomerKey + "'", "{'field':'Customer.Id','op':'eq','value':'" + CustomerKey + "'}", x => x.Customer != null && x.Customer.Id == CustomerKey),
        ("Customer eq null", "{'field':'Customer','op':'eq','value':null}", x => x.Customer == null),
        ("Rank in (1, 3, 5)", "{'field':'Rank','op':'in','value':[1,3,5]}", x => x.Rank == 1 || x.Rank == 3 || x.Rank == 5));

    [ConformanceFact]
    public void LikeWildcardsInAMatchAreLiteral() => TextEqualsMemory(
        ("Note contains '%'", "{'field':'Note','op':'contains','value':'%'}", x => x.Note != null && x.Note.Contains('%')),
        ("Note contains '50_'", "{'field':'Note','op':'contains','value':'50_'}", x => x.Note != null && x.Note.Contains("50_")),
        ("Note startswith '50%'", "{'field':'Note','op':'startswith','value':'50%'}", x => x.Note != null && x.Note.StartsWith("50%", StringComparison.Ordinal)),
        ("Title contains ''''", "{'field':'Title','op':'contains','value':'\\u0027'}", x => x.Title.Contains('\'')));

    [ConformanceFact]
    public void ArgumentsSelectTheSameRowsAsLiterals()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        Assert.Equal(Titles(space, model, SpoFilter.Parse<SfTask>("Rank ge 3 and Title ne 'beta'")), Titles(space, model, SpoFilter.Parse<SfTask>("Rank ge ? and Title ne ?", [3, "beta"])));
        Assert.Equal(["x' OR '1'='1"], Titles(space, model, SpoFilter.Parse<SfTask>("Title eq ?", ["x' OR '1'='1"])));
        Assert.Empty(Titles(space, model, SpoFilter.Parse<SfTask>("Title eq ?", ["' OR 1=1 --"])));
    }

    [ConformanceFact]
    public void ATextSortReturnsTheOrderOfTheLinqSort()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        static List<string> Names(IQueryable<SfTask> query) => [.. query.ToList().Select(t => t.Title)];
        Assert.Equal(Names(space.Query<SfTask>().OrderByDescending(x => x.Rank)), Names(space.Query<SfTask>().OrderBy("Rank desc")));
        Assert.Equal(Names(space.Query<SfTask>().OrderBy(x => x.Active).ThenByDescending(x => x.Rank)), Names(space.Query<SfTask>().OrderBy("Active, Rank desc")));
        Assert.Equal(Names(space.Query<SfTask>().OrderBy(x => x.State).ThenBy(x => x.Rank)), Names(space.Query<SfTask>().OrderBy("State").ThenBy("Rank asc")));
        Assert.Equal(["čaj", "x' OR '1'='1"], Names(space.Query<SfTask>().Where(x => x.Rank > 3).OrderBy("Rank")));
    }
}
