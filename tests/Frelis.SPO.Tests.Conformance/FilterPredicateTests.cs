using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The public check of one object against a filter (card P1.F18.30, D-183): <c>ToPredicate</c> answers as the SQL of the same filter does,
/// and refuses what one object in memory cannot answer. The full equivalence of the evaluator is <see cref="SpoFilterEquivalenceTests"/>.
/// </summary>
public abstract class FilterPredicateTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly DateTime Noon = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

    private SpoModel Model() => new SpoModelBuilder().AddModule<SpoFilterEquivalenceModule>()
        .UseStorageFormats(new Abstractions.Schema.SpoStorageFormats
        {
            Decimal = Abstractions.Schema.SpoDecimalFormat.ScaledInteger,
            DateTimeOffset = Abstractions.Schema.SpoDateTimeOffsetFormat.TextUtc,
        })
        .Build(NewProvider());

    private SpoModel Seeded()
    {
        var model = Model();
        using var space = Open(model);
        var customer = space.CreateObject<EqCustomer>();
        customer.Name = "Ada";
        string?[] notes = [null, "", "a", "A", "é", "É"];
        for (var i = 0; i < notes.Length; i++)
        {
            var row = space.CreateObject<EqRow>();
            row.Tag = i;
            row.Title = notes[i] ?? "none";
            row.Note = notes[i];
            row.Moment = i % 3 == 0 ? null : Noon.AddHours(i - 3);
            row.Customer = i % 2 == 0 ? customer : null;
        }
        space.CommitChanges();
        return model;
    }

    [ConformanceFact]
    public void ItSelectsWhatTheSqlOfTheSameFilterSelects()
    {
        var model = Seeded();
        using var space = Open(model);
        var rows = space.Query<EqRow>().Include(r => r.Customer).ToList();
        var local = Noon.ToLocalTime();
        SpoFilter[] filters =
        [
            SpoFilter.FromLambda<EqRow>(r => r.Note == null), SpoFilter.FromLambda<EqRow>(r => r.Note != "a"),
            SpoFilter.FromLambda<EqRow>(r => r.Note == "é"), SpoFilter.FromLambda<EqRow>(r => r.Title.StartsWith("A", StringComparison.Ordinal)),
            SpoFilter.FromLambda<EqRow>(r => r.Moment < Noon), SpoFilter.FromLambda<EqRow>(r => r.Moment == local),
            SpoFilter.FromLambda<EqRow>(r => r.Moment == null || r.Moment >= Noon),
            SpoFilter.Parse<EqRow>("Customer.Name eq ?", ["Ada"]), SpoFilter.Parse<EqRow>("Customer.Name ne ?", ["Ada"]),
            SpoFilter.True, SpoFilter.False,
        ];

        foreach (var filter in filters)
        {
            var sql = space.Query<EqRow>().Where(filter).ToList().Select(r => r.Tag).Order().ToList();
            var matches = filter.ToPredicate<EqRow>(model, space.Context);
            Assert.Equal(sql, rows.Where(matches).Select(r => r.Tag).Order().ToList());
        }
    }

    [ConformanceFact]
    public void ContextValuesComeFromTheContextGiven()
    {
        var model = Seeded();
        using var space = Open(model);
        var filter = SpoFilter.FromLambda<EqRow>(r => r.Note == SpoFilterContext.UserId);
        var row = space.Query<EqRow>().Single(r => r.Tag == 2);

        Assert.True(filter.ToPredicate<EqRow>(model, SpoExecutionContext.Create(b => b.UserId = "a"))(row));
        Assert.False(filter.ToPredicate<EqRow>(model, SpoExecutionContext.Create(b => b.UserId = "A"))(row));
    }

    [ConformanceFact]
    public void ItReadsTheCurrentValuesOfNewAndChangedObjects()
    {
        var model = Seeded();
        using var space = Open(model);
        var matches = SpoFilter.FromLambda<EqRow>(r => r.Title == "new").ToPredicate<EqRow>(model, space.Context);
        var row = space.CreateObject<EqRow>();
        Assert.False(matches(row));
        row.Title = "new";
        Assert.True(matches(row));
    }

    [ConformanceFact]
    public void APathFollowsLoadedReferencesOnly()
    {
        var model = Seeded();
        using var space = Open(model);
        var matches = SpoFilter.Parse<EqRow>("Customer.Name eq ?", ["Ada"]).ToPredicate<EqRow>(model, space.Context);
        var unloaded = space.Query<EqRow>().Single(r => r.Tag == 0);

        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => matches(unloaded)).Code);
        var snapshot = space.Query<EqRow>().ReadOnly().Include(r => r.Customer).Single(r => r.Tag == 0);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => matches(snapshot)).Code);
        space.Load(unloaded, r => r.Customer);
        Assert.True(matches(unloaded));
    }

    [ConformanceFact]
    public void AValueLoadedWithoutItsReadGrantIsRefused()
    {
        var plain = new SpoModelBuilder().AddModule<FieldAccessModule>().Build(NewProvider());
        using (var seed = Open(plain))
        {
            var employee = seed.CreateObject<FaEmployee>(1);
            (employee.Name, employee.Salary) = ("ann", 5000);
            seed.CommitChanges();
        }
        var model = new SpoModelBuilder().AddModule<FieldAccessModule>().UseFieldAccess(new NoSalary()).Build(NewProvider());
        using var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "alice"));
        var ann = space.GetObjectByKey<FaEmployee>(1)!;

        var salary = SpoFilter.FromLambda<FaEmployee>(e => e.Salary > 0).ToPredicate<FaEmployee>(model, space.Context);

        Assert.Equal(SpoFieldNotGrantedException.ErrorCode, Assert.Throws<SpoFieldNotGrantedException>(() => salary(ann)).Code);
        Assert.True(SpoFilter.FromLambda<FaEmployee>(e => e.Name == "ann").ToPredicate<FaEmployee>(model, space.Context)(ann));
    }

    [ConformanceFact]
    public void AConditionOverChildrenIsRefusedWhenTheCheckIsMade()
    {
        var model = new SpoModelBuilder().AddModule<AggregatedModule>().Build(NewProvider());
        var filter = SpoFilter.FromLambda<AgInvoice>(i => i.Lines.Any());

        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => filter.ToPredicate<AgInvoice>(model, SpoExecutionContext.Create(_ => { }))).Code);
    }

    [ConformanceFact]
    public void ANonPersistentObjectCanBeCheckedAndAnUnknownClassOrAForeignFilterIsRefused()
    {
        var model = new SpoModelBuilder().AddModule<NonPersistentModule>().Build(NewProvider());
        using var space = Open(model);
        var note = space.CreateObject<NpNote>();
        note.Text = "x";
        var filter = SpoFilter.FromLambda<NpNote>(n => n.Text == "x");

        Assert.True(filter.ToPredicate<NpNote>(model, space.Context)(note));
        Assert.Equal("SPO1008", Assert.Throws<SpoObjectSpaceException>(() => SpoFilter.True.ToPredicate<EqRow>(model, space.Context)).Code);
        Assert.Throws<ArgumentException>(() => filter.ToPredicate<NcInvoice>(model, space.Context));
    }

    private sealed class NoSalary : Abstractions.ObjectSpace.ISpoFieldAccess
    {
        public SpoFieldGrant Grant(Abstractions.Metadata.EntityMetadata type, Abstractions.Metadata.PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            field.ClrName == "Salary" && operation == SpoOperation.Read ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }
}
