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

/// <summary>A row of a report: never stored, listed through the application's source.</summary>
[SpoNonPersistent]
public partial class NsRow : SPOLiteObject<int>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Score { get => GetPropertyValue(nameof(Score), ref field); set => SetPropertyValue(nameof(Score), ref field, value); }
}

/// <summary>A non-persistent class without a source.</summary>
[SpoNonPersistent]
public partial class NsPlain : SPOLiteObject<int>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class NonPersistentSourceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [NcAudit.SpoMetadata, NsRow.SpoMetadata, NsPlain.SpoMetadata];
}

/// <summary>A source over a list in memory: it applies the filter, the sort and the page itself, and records what it was asked.</summary>
public class NsListSource : ISpoNonPersistentSource<NsRow, int>
{
    private readonly List<(int Id, string Name, int Score)> rows = [(1, "ann", 30), (2, "bob", 10), (3, "cy", 20), (4, "dee", 20)];

    public List<string> Asked { get; } = [];

    /// <summary>What the next load answers instead of its list, when set.</summary>
    public Func<SpoSourceRequest<NsRow>, IReadOnlyList<NsRow>>? Answer { get; set; }

    private static NsRow Fill(NsRow item, (int Id, string Name, int Score) row)
    {
        (item.Id, item.Name, item.Score) = row;
        return item;
    }

    private IEnumerable<NsRow> Matching(SpoSourceRequest<NsRow> request) =>
        rows.Select(row => Fill(request.CreateItem(), row)).Where(request.ToPredicate());

    public virtual IReadOnlyList<NsRow> Load(SpoSourceRequest<NsRow> request)
    {
        Asked.Add($"load {request.Filter is not null} {string.Join(",", request.Sort.Select(s => s.Property.ClrName + (s.Descending ? " desc" : "")))} {request.Skip} {request.Take}");
        if (Answer is { } answer)
            return answer(request);
        IOrderedEnumerable<NsRow>? ordered = null;
        var items = Matching(request);
        foreach (var (property, descending) in request.Sort)
        {
            Func<NsRow, IComparable> key = property.ClrName switch
            {
                "Name" => r => r.Name,
                "Score" => r => r.Score,
                "Id" => r => r.Id,
                _ => throw request.Unsupported(property.ClrName),
            };
            ordered = ordered is null
                ? descending ? items.OrderByDescending(key) : items.OrderBy(key)
                : descending ? ordered.ThenByDescending(key) : ordered.ThenBy(key);
        }
        var sorted = ordered ?? items;
        return [.. sorted.Skip(request.Skip ?? 0).Take(request.Take ?? int.MaxValue)];
    }

    public virtual long Count(SpoSourceRequest<NsRow> request)
    {
        Asked.Add($"count {request.Filter is not null}");
        return Matching(request).LongCount();
    }

    public virtual NsRow? Find(int key, ISpoExecutionContext context)
    {
        Asked.Add($"find {key}");
        return rows.Where(r => r.Id == key).Select(r => Fill((NsRow)NsRow.SpoMetadata.CreateInstance!(), r)).SingleOrDefault();
    }

    public ValueTask<IReadOnlyList<NsRow>> LoadAsync(SpoSourceRequest<NsRow> request, CancellationToken cancellationToken) => ValueTask.FromResult(Load(request));

    public ValueTask<long> CountAsync(SpoSourceRequest<NsRow> request, CancellationToken cancellationToken) => ValueTask.FromResult(Count(request));

    public ValueTask<NsRow?> FindAsync(int key, ISpoExecutionContext context, CancellationToken cancellationToken) => ValueTask.FromResult(Find(key, context));
}

/// <summary>A class derived by hand from the row class: the model does not know it.</summary>
public sealed class NsImpostor : NsRow;

/// <summary>A source that answers async calls only.</summary>
public sealed class NsAsyncSource : ISpoNonPersistentSource<NsRow, int>
{
    public ValueTask<IReadOnlyList<NsRow>> LoadAsync(SpoSourceRequest<NsRow> request, CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<NsRow>>([]);

    public ValueTask<long> CountAsync(SpoSourceRequest<NsRow> request, CancellationToken cancellationToken) => ValueTask.FromResult(0L);

    public ValueTask<NsRow?> FindAsync(int key, ISpoExecutionContext context, CancellationToken cancellationToken) => ValueTask.FromResult<NsRow?>(null);
}

/// <summary>A non-persistent class that declares a global filter, which a source's objects could not be held to.</summary>
[SpoNonPersistent]
public partial class NsFiltered : SPOLiteObject<int>
{
    [SpoField(1)] public int Score { get => GetPropertyValue(nameof(Score), ref field); set => SetPropertyValue(nameof(Score), ref field, value); }

    [SpoGlobalFilter("positive")]
    public static SpoFilter Positive { get; } = SpoFilter.FromLambda<NsFiltered>(r => r.Score > 0);
}

public sealed class NsFilteredModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [NsFiltered.SpoMetadata];
}

public sealed class NsFilteredSource : ISpoNonPersistentSource<NsFiltered, int>
{
    public ValueTask<IReadOnlyList<NsFiltered>> LoadAsync(SpoSourceRequest<NsFiltered> request, CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<NsFiltered>>([]);

    public ValueTask<long> CountAsync(SpoSourceRequest<NsFiltered> request, CancellationToken cancellationToken) => ValueTask.FromResult(0L);

    public ValueTask<NsFiltered?> FindAsync(int key, ISpoExecutionContext context, CancellationToken cancellationToken) => ValueTask.FromResult<NsFiltered?>(null);
}

/// <summary>
/// The application's source of a non-persistent class (card P1.F5b.11, D-184): queries and lookups ask it, what it returns is tracked and
/// never stored, and nothing of a filter, sort or page is evaluated by the library.
/// </summary>
public abstract class NonPersistentSourceTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly NsListSource _source = new();
    private readonly List<string> _statements = [];

    private SpoModel Model(ISpoNonPersistentSource<NsRow, int>? source = null) => new SpoModelBuilder().AddModule<NonPersistentSourceModule>()
        .AddNonPersistentSource(source ?? _source)
        .Build(CommitFaultProvider.Wrap(NewProvider(), onQuery: query => _statements.Add("query " + query.Table.Name), onWrite: write => _statements.Add("write " + write)));

    [ConformanceFact]
    public void AQueryAsksTheSourceWithFilterSortAndPageAndTracksTheAnswer()
    {
        using var space = Open(Model());
        var least = 15;

        var rows = space.Query<NsRow>().Where(r => r.Score > least).Where(r => r.Name != "x").OrderByDescending(r => r.Score).ThenBy(r => r.Name)
            .Skip(1).Take(2).ToList();

        Assert.Equal(["cy", "dee"], rows.Select(r => r.Name));
        Assert.Equal(["load True Score desc,Name 1 2"], _source.Asked);
        Assert.All(rows, row => Assert.Equal(SpoPendingIntent.None, space.GetPendingIntent(row)));
        Assert.False(space.IsModified);
        Assert.Empty(_statements);
    }

    [ConformanceFact]
    public async Task TheTerminalsAskForWhatTheyNeed()
    {
        using var space = Open(Model());

        Assert.Equal(4, space.Query<NsRow>().Count());
        Assert.Equal(2L, await space.Query<NsRow>().LongCountAsync(r => r.Score == 20));
        Assert.True(space.Query<NsRow>().Any(r => r.Name == "ann"));
        Assert.Equal("bob", space.Query<NsRow>().OrderBy(r => r.Score).First().Name);
        Assert.Equal("ann", (await space.Query<NsRow>().SingleAsync(r => r.Score == 30)).Name);
        Assert.Null(space.Query<NsRow>().FirstOrDefault(r => r.Name == "nobody"));
        Assert.Throws<InvalidOperationException>(() => space.Query<NsRow>().Single(r => r.Score == 20));
        Assert.Throws<InvalidOperationException>(() => space.Query<NsRow>().First(r => r.Score == 99));
        Assert.Contains("load False Score  1", _source.Asked); // First: one object, in the asked order
        Assert.Contains("load True   2", _source.Asked); // Single: two, to see that there is one
    }

    [ConformanceFact]
    public void ALookupByKeyAsksTheSourceOnce()
    {
        using var space = Open(Model());

        var ann = space.GetObjectByKey<NsRow>(1)!;

        Assert.Same(ann, space.GetObjectByKey<NsRow>(1));
        Assert.Same(ann, space.FindObject<NsRow>(r => r.Id == 1));
        var unsaved = space.CreateObject<NsRow>(100);
        Assert.Same(unsaved, space.FindObject<NsRow>(r => r.Id == 100));
        Assert.Same(unsaved, space.GetObjectByKey<NsRow>(100));
        Assert.Equal(["find 1"], _source.Asked);
        Assert.Null(space.GetObjectByKey<NsRow>(99));
        // FindObject is a load of one object; only a hit of the identity map for Id == value saves it.
        Assert.Equal("bob", space.FindObject<NsRow>(r => r.Id == 2)!.Name);
        Assert.Equal("load True   1", _source.Asked[^1]);
        Assert.Equal("cy", space.FindObject<NsRow>(r => r.Score == 20)!.Name);
        Assert.Equal("load True   1", _source.Asked[^1]);
    }

    [ConformanceFact]
    public async Task ManyKeysAskTheSourceForEachOneNotHeld()
    {
        using var space = Open(Model());
        var ann = space.GetObjectByKey<NsRow>(1)!;
        _source.Asked.Clear();

        var rows = await space.GetObjectsByKeyAsync<NsRow>([1, 2, 99, 2]);

        Assert.Equal(["ann", "bob", "bob"], rows.Select(r => r.Name));
        Assert.Same(ann, rows[0]);
        Assert.Equal(["find 2", "find 99"], _source.Asked);
        Assert.Empty(_statements);
    }

    [ConformanceFact]
    public void TheIdentityMapComesFirstAndNothingIsEverStored()
    {
        using var space = Open(Model());
        var first = space.Query<NsRow>().OrderBy(r => r.Id).ToList();
        first[0].Name = "changed";
        space.Delete(first[1]);

        var again = space.Query<NsRow>().OrderBy(r => r.Id).ToList();

        Assert.Same(first[0], again[0]);
        Assert.Equal("changed", again[0].Name);
        Assert.Equal([1, 3, 4], again.Select(r => r.Id));
        Assert.Equal(SpoPendingIntent.Update, space.GetPendingIntent(first[0]));
        var result = space.CommitChanges();
        Assert.True(result.IsEmpty);
        Assert.Empty(_statements);
        Assert.False(space.IsModified);

        first[0].Name = "once more";
        space.Rollback();
        Assert.Equal("changed", first[0].Name);
    }

    [ConformanceFact]
    public void WhatASourceCannotBeAskedForIsATypedError()
    {
        using var space = Open(Model());
        var query = space.Query<NsRow>();

        static string Code(Action action) => Assert.Throws<SpoQueryNotSupportedException>(action).Code;
        Assert.Equal("SPO1013", Code(() => _ = query.Select(r => r.Name).ToList()));
        Assert.Equal("SPO1013", Code(() => _ = query.GroupBy(r => r.Score).Select(g => g.Key).ToList()));
        Assert.Equal("SPO1013", Code(() => _ = query.Sum(r => r.Score)));
        Assert.Equal("SPO1013", Code(() => _ = query.Take(1).Count()));
        Assert.Equal("SPO1013", Code(() => _ = query.Take(1).Where(r => r.Score > 0).ToList()));
        Assert.Equal("SPO1013", Code(() => _ = query.OrderBy(r => r.Name.Length).ToList()));
        Assert.Equal("SPO1013", Code(() => _ = query.Where(r => r.Name.ToUpper(System.Globalization.CultureInfo.InvariantCulture) == "A").ToList()));
        Assert.Equal("SPO1013", Code(() => _ = query.IncludeDeleted().ToList()));
        Assert.Empty(_source.Asked);
        // A cursor page and the SQL text are database features: nothing is sent, not to the database and not over the wire.
        Assert.Equal("SPO1318", Assert.Throws<SpoObjectSpaceException>(() => query.OrderBy(r => r.Id).ToPageAfter(null, 2)).Code);
        Assert.Empty(_source.Asked);
    }

    [ConformanceFact]
    public void ANumberedPageIsASkipATakeAndACount()
    {
        using var space = Open(Model());

        var page = space.Query<NsRow>().OrderBy(r => r.Id).ToPage(2, 3);

        Assert.Equal(["dee"], page.Items.Select(r => r.Name));
        Assert.Equal(4, page.TotalCount);
    }

    [ConformanceFact]
    public void ASourceThatCannotApplyASortRefuses()
    {
        _source.Answer = request => throw request.Unsupported("Name");
        using var space = Open(Model());

        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<NsRow>().OrderBy(r => r.Name).ToList()).Code);
    }

    [ConformanceFact]
    public void WhatASourceReturnsMustBeFreeToJoin()
    {
        using var space = Open(Model());
        using var other = Open(Model(new NsListSource()));
        var foreign = other.GetObjectByKey<NsRow>(1)!;

        static string Code(Action action) => Assert.Throws<SpoObjectSpaceException>(action).Code;
        _source.Answer = _ => [foreign];
        Assert.Equal("SPO1323", Code(() => space.Query<NsRow>().ToList()));
        _source.Answer = _ => [null!];
        Assert.Equal("SPO1323", Code(() => space.Query<NsRow>().ToList()));
        // More objects than asked for are never trimmed.
        _source.Answer = request => [request.CreateItem(), request.CreateItem()];
        Assert.Equal("SPO1323", Code(() => space.Query<NsRow>().Take(1).ToList()));
        Assert.Equal("SPO1323", Code(() => space.FindObject<NsRow>(r => r.Score > 0)));
        // A key twice in one answer is not merged, and neither is the same instance twice.
        _source.Answer = request =>
        {
            var item = request.CreateItem();
            item.Id = 7;
            return [item, item];
        };
        Assert.Equal("SPO1323", Code(() => space.Query<NsRow>().ToList()));
        // An object of another class, also of one derived by hand, is not a row of the class.
        _source.Answer = _ => [(NsRow)Activator.CreateInstance(typeof(NsImpostor))!];
        Assert.Equal("SPO1323", Code(() => space.Query<NsRow>().ToList()));
        _source.Answer = null;
        Assert.Equal(4, space.Query<NsRow>().ToList().Count);
    }

    [ConformanceFact]
    public async Task ASyncCallOnAnAsyncOnlySourceIsATypedError()
    {
        using var space = Open(Model(new NsAsyncSource()));

        Assert.Equal("SPO1324", Assert.Throws<SpoObjectSpaceException>(() => space.Query<NsRow>().ToList()).Code);
        Assert.Equal("SPO1324", Assert.Throws<SpoObjectSpaceException>(() => space.GetObjectByKey<NsRow>(1)).Code);
        Assert.Empty(await space.Query<NsRow>().ToListAsync());
        Assert.Null(await space.GetObjectByKeyAsync<NsRow>(1));
    }

    [ConformanceFact]
    public void ANestedAndANonPersistentObjectSpaceAskTheSourceToo()
    {
        var model = Model();
        using var space = Open(model);
        var ann = space.GetObjectByKey<NsRow>(1)!;
        ann.Name = "parent";
        using (var child = space.CreateNestedObjectSpace())
        {
            var rows = child.Query<NsRow>().OrderBy(r => r.Id).ToList();
            Assert.Equal(["parent", "bob", "cy", "dee"], rows.Select(r => r.Name));
            Assert.NotSame(ann, rows[0]);
            rows[0].Name = "child";
            child.CommitChanges();
        }
        Assert.Equal("child", ann.Name);

        using var preview = space.CreateNonPersistentObjectSpace();
        Assert.Equal("child", preview.GetObjectByKey<NsRow>(1)!.Name);
        Assert.Equal("bob", preview.GetObjectByKey<NsRow>(2)!.Name);
        using var alone = model.CreateNonPersistentObjectSpace();
        Assert.Equal("ann", alone.Query<NsRow>().Single(r => r.Id == 1).Name);
        Assert.Empty(_statements);
    }

    [ConformanceFact]
    public void WithoutASourceTheQueryStaysTheTypedError()
    {
        using var space = Open(Model());

        Assert.Equal("SPO1318", Assert.Throws<SpoObjectSpaceException>(() => space.Query<NsPlain>()).Code);
        Assert.Null(space.GetObjectByKey<NsPlain>(1));
    }

    [ConformanceFact]
    public void AClassThatDeclaresARestrictionTakesNoSource()
    {
        var builder = new SpoModelBuilder().AddModule<NsFilteredModule>().AddNonPersistentSource(new NsFilteredSource());

        Assert.Equal("SPO1325", Assert.Throws<SpoModelException>(() => builder.Build(NewProvider())).Code);
    }

    [ConformanceFact]
    public void AFieldAccessThatAppliesToTheClassRefusesBeforeTheSourceIsAsked()
    {
        var model = new SpoModelBuilder().AddModule<NonPersistentSourceModule>().AddNonPersistentSource(_source).UseFieldAccess(new NoScore()).Build(NewProvider());
        using var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "alice"));

        Assert.Equal("SPO1326", Assert.Throws<SpoObjectSpaceException>(() => space.Query<NsRow>().ToList()).Code);
        Assert.Equal("SPO1326", Assert.Throws<SpoObjectSpaceException>(() => space.GetObjectByKey<NsRow>(1)).Code);
        Assert.Empty(_source.Asked);
    }

    private sealed class NoScore : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            field.ClrName == "Score" && operation == SpoOperation.Read ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    [ConformanceFact]
    public void ASourceIsRegisteredOnceAndOnlyForANonPersistentClass()
    {
        var builder = new SpoModelBuilder().AddModule<NonPersistentSourceModule>().AddNonPersistentSource(_source);
        Assert.Throws<ArgumentException>(() => builder.AddNonPersistentSource(_source));
        var wrong = new SpoModelBuilder().AddModule<NestedCommitModule>().AddNonPersistentSource(_source);
        Assert.Equal("SPO1322", Assert.Throws<SpoModelException>(() => wrong.Build(NewProvider())).Code);
    }
}
