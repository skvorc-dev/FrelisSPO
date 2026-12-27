using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Card P1.F18.8 (D-105 (3)): <c>ToSqlString()</c> shows the statement a query runs, with the tenant scope, the global filters, the query-filter
/// seam and soft delete in it, and its parameters as names and types. It runs nothing, and no value is ever in the result.
/// </summary>
public abstract class ToSqlStringTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-0000000000a1");
    private static readonly Guid TenantB = new("0195f3a0-0000-7000-8000-0000000000b2");

    // A hostile text that no statement, parameter name or exception may ever contain.
    private const string Marker = "zz-marker'; DROP TABLE GfItem; --";

    private readonly bool _remote = fixture.IsRemote;
    private readonly RecordingTrace trace = new();

    private sealed class OnlyAlice : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == GfItem.SpoMetadata.ClrName ? SpoFilter.FromLambda<GfItem>(x => x.CreatedBy == "alice") : null;
    }

    private SpoModel Model() => new SpoModelBuilder().AddModule<GlobalFilterModule>().UseTenantMode().UseQueryFilter(new OnlyAlice()).UseTrace(trace)
        .Build(NewProvider());

    private ISpoObjectSpace Open(SpoModel model, Guid tenant) =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            b.UserId = "alice";
            b.TenantId = tenant;
        }));

    private void Seed(SpoModel model, Guid tenant)
    {
        using var space = Open(model, tenant);
        foreach (var (id, active) in new[] { (1, true), (2, false), (3, true), (4, true) })
        {
            var item = space.CreateObject<GfItem>(id);
            item.Name = id == 3 ? Marker : "i" + id;
            item.Active = active;
            item.Level = id;
        }
        space.CommitChanges();
        var gone = space.GetObjectByKey<GfItem>(4)!;
        space.Delete(gone);
        var line = space.CreateObject<GfLine>(1);
        line.Qty = 3;
        line.Item = space.GetObjectByKey<GfItem>(1);
        space.CommitChanges();
    }

    private (SpoModel Model, ISpoObjectSpace Space) Seeded()
    {
        var model = Model();
        Seed(model, TenantA);
        Seed(model, TenantB);
        return (model, Open(model, TenantA));
    }

    private static readonly (string Name, Func<ISpoObjectSpace, IQueryable<GfItem>> Query)[] Shapes =
    [
        ("plain", s => s.Query<GfItem>()),
        ("where", s => s.Query<GfItem>().Where(x => x.Level > 1)),
        ("hostile text", s => s.Query<GfItem>().Where(x => x.Name == Marker)),
        ("or and not", s => s.Query<GfItem>().Where(x => (x.Level == 1 || x.Name != Marker) && !(x.Active && x.Level > 3))),
        ("order", s => s.Query<GfItem>().OrderBy(x => x.Name).ThenByDescending(x => x.Level)),
        ("skip take", s => s.Query<GfItem>().OrderBy(x => x.Id).Skip(1).Take(2)),
        ("contains", s => s.Query<GfItem>().Where(x => x.Name.Contains(Marker) || x.Name.StartsWith(Marker) || x.Name.EndsWith(Marker))),
        ("include deleted", s => s.Query<GfItem>().IncludeDeleted()),
        ("only deleted", s => s.Query<GfItem>().IncludeDeleted().OnlyDeleted()),
        ("ignore filter", s => s.Query<GfItem>().IgnoreFilter("active").Where(x => x.Name == Marker)),
        ("range", s => s.Query<GfItem>().Where(x => x.Level >= 2 && x.Level <= 3 && x.Name != null)),
    ];

    public static TheoryData<string> ShapeNames() => [.. Shapes.Select(s => s.Name)];

    [ConformanceTheory]
    [MemberData(nameof(ShapeNames))]
    public void TheTextAndTheParametersAreThoseOfTheStatementThatRuns(string name)
    {
        var (_, space) = Seeded();
        using var _1 = space;
        var query = Shapes.Single(s => s.Name == name).Query(space);

        trace.Clear();
        var shown = query.ToSqlString();
        Assert.DoesNotContain(trace.Entries, e => e.Id == SpoTraceEvent.CommandStart); // nothing was executed
        _ = query.ToList();
        var sent = Assert.Single(trace.Entries, e => e.Id == SpoTraceEvent.CommandStart && e.Command!.Operation == SpoTraceOperation.Query).Command!;

        Assert.Equal(sent.Sql, shown.Text);
        Assert.Equal(sent.Sql, shown.ToString());
        Assert.Equal(sent.Parameters.Select(p => (p.Name, p.Type)), shown.Parameters.Select(p => (p.Name, p.Type)));
    }

    [ConformanceFact]
    public void ASelectAndAnAggregateFreeProjectionShowTheStatementOfTheProjection()
    {
        var (_, space) = Seeded();
        using var _1 = space;
        var query = space.Query<GfItem>().Where(x => x.Level > 1).OrderBy(x => x.Id).Select(x => new { x.Id, x.Name });

        trace.Clear();
        var shown = query.ToSqlString();
        _ = query.ToList();
        var sent = Assert.Single(trace.Entries, e => e.Id == SpoTraceEvent.CommandStart && e.Command!.Operation == SpoTraceOperation.Query).Command!;

        Assert.Equal(sent.Sql, shown.Text);
        Assert.Equal(sent.Parameters.Count, shown.Parameters.Count);
    }

    [ConformanceFact]
    public void AReferencePathShowsItsJoin()
    {
        var model = new SpoModelBuilder().AddModule<CursorPagingModule>().UseTrace(trace).Build(NewProvider());
        using var space = Open(model);
        var query = space.Query<KsRow>().Where(x => x.Region!.Name == Marker).OrderBy(x => x.Id);

        trace.Clear();
        var shown = query.ToSqlString();
        _ = query.ToList();
        var sent = Assert.Single(trace.Entries, e => e.Id == SpoTraceEvent.CommandStart && e.Command!.Operation == SpoTraceOperation.Query).Command!;

        Assert.Equal(sent.Sql, shown.Text);
        Assert.Contains("JOIN", shown.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Marker, shown.Text, StringComparison.Ordinal);
    }

    // The selected columns name every column of the class; the conditions are what follows WHERE.
    private static string WhereOf(SpoSqlText shown) => shown.Text[shown.Text.IndexOf("WHERE", StringComparison.OrdinalIgnoreCase)..];

    [ConformanceFact]
    public void ScopeFiltersAndSoftDeleteAreInTheText()
    {
        var (_, space) = Seeded();
        using var _1 = space;

        var plain = space.Query<GfItem>().ToSqlString();
        var withDeleted = space.Query<GfItem>().IncludeDeleted().ToSqlString();
        var ignoring = space.Query<GfItem>().IgnoreFilter("active").ToSqlString();

        Assert.Contains("Tenant", plain.Text, StringComparison.OrdinalIgnoreCase); // the tenant scope
        Assert.Contains("Active", WhereOf(plain), StringComparison.Ordinal); // the global filter "active"
        Assert.Contains("Level", plain.Text, StringComparison.Ordinal); // the rule "level"
        Assert.Contains("CreatedBy", plain.Text, StringComparison.Ordinal); // the query-filter seam
        Assert.Contains("IsDeleted", WhereOf(plain), StringComparison.Ordinal); // soft delete
        Assert.DoesNotContain("IsDeleted", WhereOf(withDeleted), StringComparison.Ordinal);
        Assert.DoesNotContain("Active", WhereOf(ignoring), StringComparison.Ordinal); // the one filter a query may leave out
        Assert.Contains("Level", ignoring.Text, StringComparison.Ordinal);
        Assert.Contains("Tenant", ignoring.Text, StringComparison.OrdinalIgnoreCase);
    }

    [ConformanceFact]
    public void NoValueIsEverInTheResult()
    {
        var (_, space) = Seeded();
        using var _1 = space;
        var shown = space.Query<GfItem>().Where(x => x.Name == Marker && x.Level == 4242 && x.Name.Contains("needle-77")).ToSqlString();

        foreach (var forbidden in new[] { Marker, "zz-marker", "DROP TABLE", "4242", "needle-77", TenantA.ToString(), TenantB.ToString(), "alice" })
        {
            Assert.DoesNotContain(forbidden, shown.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(forbidden, shown.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.All(shown.Parameters, p => Assert.DoesNotContain(forbidden, p.Name + p.Type, StringComparison.OrdinalIgnoreCase));
        }
        Assert.NotEmpty(shown.Parameters);
        Assert.All(shown.Parameters, p => Assert.Contains("p", p.Name, StringComparison.Ordinal));
        Assert.Contains(shown.Parameters, p => p.Type == typeof(string) || p.Type == typeof(Guid) || p.Type == typeof(byte[]));
    }

    [ConformanceFact]
    public void TheTenantsOfTwoObjectSpacesGiveTheSameTextAndNeitherTenantIsInIt()
    {
        var model = Model();
        Seed(model, TenantA);
        using var a = Open(model, TenantA);
        using var b = Open(model, TenantB);

        var one = a.Query<GfItem>().Where(x => x.Level > 1).ToSqlString();
        var other = b.Query<GfItem>().Where(x => x.Level > 1).ToSqlString();

        Assert.Equal(one.Text, other.Text);
        Assert.Equal(one.Parameters, other.Parameters);
    }

    [ConformanceFact]
    public void ACallThatTheQueryDoesNotSupportIsTheTypedErrorWithoutSql()
    {
        var (_, space) = Seeded();
        using var _1 = space;
        var failure = Assert.Throws<SpoQueryNotSupportedException>(() =>
            space.Query<GfItem>().Where(x => x.Name.ToUpper().Contains(Marker)).ToSqlString());

        Assert.DoesNotContain(Marker, failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SELECT", failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    [ConformanceFact]
    public void AQueryThatIsNotOneOfAnObjectSpaceIsRefused() =>
        Assert.Throws<SpoQueryNotSupportedException>(() => new[] { "not a query of an ObjectSpace" }.AsQueryable().ToSqlString());

    private sealed class NoReadOfItems : ISpoSpaceQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) => null;

        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context, ISpoObjectSpace space) => null;

        public bool GrantsRead(EntityMetadata type, ISpoExecutionContext context, ISpoObjectSpace space) => type.ClrName != GfItem.SpoMetadata.ClrName;
    }

    [ConformanceFact]
    public void AClassWithoutAReadGrantHasNoStatementText()
    {
        if (_remote)
            return; // ToSqlString is refused on a remote ObjectSpace
        var model = new SpoModelBuilder().AddModule<GlobalFilterModule>().UseQueryFilter(new NoReadOfItems()).Build(NewProvider());
        using var space = Db.OpenObjectSpace(model);
        var direct = space.Query<GfItem>().Where(x => x.Level > 1);
        var joined = space.Query<GfLine>().Join(space.Query<GfItem>(), l => l.Item!.Id, i => i.Id, (l, i) => new { l.Qty, i.Name });

        foreach (var show in new Func<SpoSqlText>[] { () => direct.ToSqlString(), () => joined.ToSqlString() })
        {
            var denied = Assert.Throws<SpoAccessDeniedException>(show);
            Assert.Equal(SpoAccessDeniedException.TypeNotGranted, denied.ReasonCode);
        }
        Assert.NotEmpty(space.Query<GfLine>().ToSqlString().Text);
    }

    [ConformanceFact]
    public void ToSqlStringChangesNothingInTheObjectSpace()
    {
        var (_, space) = Seeded();
        using var _1 = space;
        var query = space.Query<GfItem>().OrderBy(x => x.Id);

        _ = query.ToSqlString();

        Assert.False(space.IsModified);
        Assert.Empty(space.ModifiedObjects);
        Assert.Equal([1, 3], query.Select(x => x.Id).ToList());
    }
}
