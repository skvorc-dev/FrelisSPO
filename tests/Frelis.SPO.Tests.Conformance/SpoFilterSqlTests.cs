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
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum SfState
{
    Draft,
    Open,
    Closed,
}

[SpoEntity("4e97a671-6430-4324-868d-7782d249fe4e")]
public partial class SfCustomer : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>The entity of the filter tests (card P1.F10.6a): a field of each kind a filter compares, a reference, and a property that is not stored.</summary>
[SpoEntity("a708a422-8d23-49f4-87a2-8878e4a68547")]
public partial class SfTask : SPOBaseObject
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
    [SpoField(3)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
    [SpoField(4)] public long? Size { get => field; set => SetPropertyValue(nameof(Size), ref field, value); }
    [SpoField(5), SpoPrecision(18, 2)] public decimal Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(6)] public DateTime? Due { get => field; set => SetPropertyValue(nameof(Due), ref field, value); }
    [SpoField(7)] public Guid Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }
    [SpoField(8)] public Guid? Branch { get => field; set => SetPropertyValue(nameof(Branch), ref field, value); }
    [SpoField(9)] public SfState State { get => field; set => SetPropertyValue(nameof(State), ref field, value); }
    [SpoField(10), SpoEnumFormat(SpoEnumFormat.TextPascalCase)] public SfState Stage { get => field; set => SetPropertyValue(nameof(Stage), ref field, value); }
    [SpoField(11)] public bool Active { get => field; set => SetPropertyValue(nameof(Active), ref field, value); }
    [SpoField(12)] public byte[]? Data { get => field; set => SetPropertyValue(nameof(Data), ref field, value); }
    [SpoField(13), SpoAssociation("SfTask-Customer")] public partial SfCustomer? Customer { get; set; }

    /// <summary>Not stored: a filter refuses it (SPO1013).</summary>
    public string Display => Title + "!";
}

public sealed class SpoFilterModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SfCustomer.SpoMetadata, SfTask.SpoMetadata];
}

/// <summary>
/// <see cref="SpoFilter"/> rendered through the query model and run on the database (card P1.F10.6a): the rows a filter selects are the
/// rows the same lambda selects in memory, context values come from the context, and values stay parameters.
/// </summary>
/// <remarks>The suite runs the rendered predicate as the restriction of a query root.</remarks>
public abstract class SpoFilterSqlTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid BranchA = new("0199b000-0000-7000-8000-0000000000a1");
    private static readonly Guid BranchB = new("0199b000-0000-7000-8000-0000000000b2");
    private static readonly Guid BranchC = new("0199b000-0000-7000-8000-0000000000c3");
    private static readonly Guid CustomerKey = new("0199b000-0000-7000-8000-0000000000f1");
    private static readonly DateTime Noon = new(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);

    private SpoModel Model() => new SpoModelBuilder().AddModule<SpoFilterModule>().Build(NewProvider());

    // The rows: nulls, an empty string, case and non-ASCII differences, each enum value, with and without a customer.
    private static readonly (string Title, string? Note, int Rank, long? Size, DateTime? Due, Guid? Branch, SfState State, bool Active, bool HasCustomer)[] Rows =
    [
        ("alpha", null, 1, null, null, null, SfState.Draft, true, false),
        ("Alpha", "", 2, 20, Noon.AddDays(-1), BranchA, SfState.Open, false, true),
        ("beta", "it's -- ; x", 3, 30, Noon, BranchB, SfState.Closed, true, true),
        ("čaj", "note", 4, null, Noon.AddDays(1), BranchC, SfState.Open, false, false),
        ("x' OR '1'='1", "z", 5, 50, null, BranchA, SfState.Draft, true, false),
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

    private static List<string> Titles(ISpoObjectSpace space, SpoModel model, SpoFilter filter, ISpoExecutionContext? context = null)
    {
        var info = model.FindEntity(typeof(SfTask))!; // Safe: the module registers SfTask.
        var predicate = FilterRenderer.Render(filter, info, context, null, model.Provider.Name);
        var query = new SpoQueryable<SfTask>((SpoObjectSpace)space, typeof(SfTask), predicate);
        return [.. query.AsEnumerable().Select(t => t.Title).Order(StringComparer.Ordinal)];
    }

    // The same lambda in memory, over the rows as they were saved: the SQL result must equal it (P1.F10.6b proves this in depth).
    private void SqlEqualsMemory(params Expression<Func<SfTask, bool>>[] lambdas) => SqlEqualsMemory([], lambdas);

    private void SqlEqualsMemory(
        (Expression<Func<SfTask, bool>> Lambda, Func<SfTask, bool> Predicate)[] compiled,
        params Expression<Func<SfTask, bool>>[] lambdas)
    {
        var model = Model();
        var rows = Seed(model);
        using var space = Open(model);
        foreach (var (lambda, predicate) in compiled.Concat(lambdas.Select(lambda => (lambda, lambda.Compile()))))
        {
            var expected = rows.Where(predicate).Select(t => t.Title).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(expected, Titles(space, model, SpoFilter.FromLambda(lambda)));
        }
    }

    [ConformanceFact]
    public void EachComparisonSelectsTheRowsTheLambdaSelectsInMemory() => SqlEqualsMemory(
        x => x.Title == "alpha", x => x.Title != "alpha", x => x.Note == null, x => x.Note != null, x => x.Note == "",
        x => x.Rank < 3, x => x.Rank <= 3, x => x.Rank > 3, x => x.Rank >= 3,
        x => x.Size < 30, x => x.Size >= 30, x => x.Size == null, x => x.Size.HasValue, x => !x.Size.HasValue,
        x => x.Due < Noon, x => x.Due >= Noon, x => x.State == SfState.Open, x => x.State > SfState.Draft,
        x => x.Stage == SfState.Open, x => x.Stage != SfState.Open, x => x.Active, x => !x.Active);

    [ConformanceFact]
    public void StringMatchesAreOrdinalAndCaseSensitive() => SqlEqualsMemory(
        x => x.Title.StartsWith("Al", StringComparison.Ordinal), x => x.Title.EndsWith("a", StringComparison.Ordinal),
        x => x.Title.Contains("ph"), x => x.Title.Contains("č"), x => x.Title.Contains("'"), x => x.Note != null && x.Note.Contains("--"));

    [ConformanceFact]
    public void CombinatorsAndSetsSelectTheRowsTheLambdaSelectsInMemory()
    {
        Guid[] branches = [BranchA, BranchC];
        List<Guid?> withNull = [BranchB, null];
        string[] titles = ["alpha", "beta", "nope"];
        int[] none = [];
        // Array Contains can bind to a span overload. The SQL translator supports that shape,
        // and a C# delegate supplies its reference result when the expression interpreter is used.
        SqlEqualsMemory(
            [
                (x => x.Branch.HasValue && branches.Contains(x.Branch.Value), x => x.Branch.HasValue && branches.Contains(x.Branch.Value)),
                (x => !branches.Contains(x.Code), x => !branches.Contains(x.Code)),
                (x => titles.Contains(x.Title), x => titles.Contains(x.Title)),
                (x => none.Contains(x.Rank), x => none.Contains(x.Rank)),
                (x => !none.Contains(x.Rank), x => !none.Contains(x.Rank)),
            ],
            x => x.Rank > 1 && x.Active, x => x.Rank == 1 || x.Rank == 4, x => !(x.Rank > 1 && x.Active),
            x => withNull.Contains(x.Branch), x => !withNull.Contains(x.Branch),
            x => x.Customer == null, x => x.Customer != null && x.Customer.Id == CustomerKey, x => x.Customer != null && x.Rank > 2);
    }

    [ConformanceFact]
    public void TheCombinatorsOfTheModelMatchTheLambdaOperators()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var high = SpoFilter.FromLambda<SfTask>(x => x.Rank > 2);
        var active = SpoFilter.FromLambda<SfTask>(x => x.Active);
        Assert.Equal(["beta", "x' OR '1'='1"], Titles(space, model, high.And(active)));
        Assert.Equal(["alpha", "beta", "x' OR '1'='1", "čaj"], Titles(space, model, high.Or(active)));
        Assert.Equal(["Alpha", "alpha"], Titles(space, model, high.Not()));
        Assert.Empty(Titles(space, model, SpoFilter.False.Or(high.And(SpoFilter.False))));
        Assert.Equal(5, Titles(space, model, SpoFilter.True).Count);
    }

    [ConformanceFact]
    public void ContextValuesComeFromTheContextWhenTheFilterIsUsed()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var context = SpoExecutionContext.Create(b =>
        {
            b.UserId = "u1";
            b.CurrentCompanyId = BranchB;
            b.ActiveCompanyIds.Add(BranchA);
            b.ActiveCompanyIds.Add(BranchC);
            b.Roles.Add("Admin");
            b.Roles.Add("beta");
            b.SetItem("limit", 2);
            b.SetItem("prefix", "Al");
        });

        var current = SpoFilter.FromLambda<SfTask>(x => x.Branch == SpoFilterContext.CurrentCompanyId);
        var active = SpoFilter.FromLambda<SfTask>(x => SpoFilterContext.ActiveCompanyIds.Contains(x.Branch!.Value));
        var roles = SpoFilter.FromLambda<SfTask>(x => SpoFilterContext.Roles.Contains(x.Title));
        var admin = SpoFilter.FromLambda<SfTask>(x => SpoFilterContext.Roles.Contains("Admin") || x.Rank == 1);
        var limit = SpoFilter.FromLambda<SfTask>(x => x.Rank <= SpoFilterContext.Item<int>("limit"));
        var prefix = SpoFilter.FromLambda<SfTask>(x => x.Title.StartsWith(SpoFilterContext.Item<string>("prefix")!, StringComparison.Ordinal));
        var user = SpoFilter.FromLambda<SfTask>(x => x.Note == SpoFilterContext.UserId);

        Assert.Equal(["beta"], Titles(space, model, current, context));
        // The active companies include the current one (ISpoExecutionContext.ActiveCompanyIds).
        Assert.Equal(["Alpha", "beta", "x' OR '1'='1", "čaj"], Titles(space, model, active, context));
        Assert.Equal(["beta"], Titles(space, model, roles, context));
        Assert.Equal(5, Titles(space, model, admin, context).Count);
        Assert.Equal(["Alpha", "alpha"], Titles(space, model, limit, context));
        Assert.Equal(["Alpha"], Titles(space, model, prefix, context));
        Assert.Empty(Titles(space, model, user, context));

        // Without a context: a null value is a null check, an empty set matches nothing, a missing item compares as null.
        Assert.Equal(["alpha"], Titles(space, model, current, null));
        Assert.Empty(Titles(space, model, active, null));
        Assert.Equal(["alpha"], Titles(space, model, admin, null));
        Assert.Empty(Titles(space, model, limit, null));
        Assert.Empty(Titles(space, model, prefix, null));
        Assert.Equal(["alpha"], Titles(space, model, user, null));
        Assert.Equal(["Alpha", "beta", "x' OR '1'='1", "čaj"], Titles(space, model, user.Not(), null));
    }

    [ConformanceFact]
    public void HostileStringsAndItemKeysStayParameters()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        string[] hostile = ["x' OR '1'='1", "it's -- ; x", "'; DROP TABLE \"SfTask\"; --", "/* c */ 1=1", "%_[x"];
        foreach (var text in hostile)
        {
            var equal = SpoFilter.FromLambda<SfTask>(x => x.Title == text || x.Note == text);
            var match = SpoFilter.FromLambda<SfTask>(x => x.Title.Contains(text) || x.Note!.StartsWith(text, StringComparison.Ordinal));
            var expected = Rows.Where(r => r.Title == text || r.Note == text).Select(r => r.Title).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(expected, Titles(space, model, equal));
            Assert.Equal(expected, Titles(space, model, match));
            // A LIKE pattern carries the text escaped inside a parameter; an equality carries it as it is.
            Assert.DoesNotContain(text, Render(model, match, null).Text, StringComparison.Ordinal);
            var sql = Render(model, equal, null);
            Assert.DoesNotContain(text, sql.Text, StringComparison.Ordinal);
            Assert.Contains(text, sql.Parameters.OfType<string>());
        }

        // The key of an item is a name the context looks up; it never reaches the SQL text or the parameters.
        const string key = "k'; DROP TABLE \"SfTask\"; --";
        var context = SpoExecutionContext.Create(b => b.SetItem(key, "beta"));
        var byItem = SpoFilter.FromLambda<SfTask>(x => x.Title == SpoFilterContext.Item<string>(key));
        Assert.Equal(["beta"], Titles(space, model, byItem, context));
        var statement = Render(model, byItem, context);
        Assert.DoesNotContain(key, statement.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(key, statement.Parameters.OfType<string>());
        Assert.DoesNotContain(key, byItem.ToString(), StringComparison.Ordinal);
    }

    private SqlStatement Render(SpoModel model, SpoFilter filter, ISpoExecutionContext? context)
    {
        using var connection = OpenConnection();
        var dialect = ((ISqlDialectProvider)connection).Dialect;
        var info = model.FindEntity(typeof(SfTask))!; // Safe: the module registers SfTask.
        var predicate = FilterRenderer.Render(filter, info, context, dialect, model.Provider.Name);
        return new SqlRenderer(dialect, (_, value, _) => value ?? DBNull.Value)
            .Select(new SpoQuery(info.Table, predicate, [new SpoOrdering(info.Table.PrimaryKey[0], false)], null, null));
    }
}
