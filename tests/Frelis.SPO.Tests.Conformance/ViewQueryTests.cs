using System.ComponentModel;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("0199e3b0-19a3-7c00-8000-000000000001")]
public partial class VqCustomer : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("0199e3b0-19a3-7c00-8000-000000000002")]
public partial class VqInvoice : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
    [SpoField(2), SpoAssociation("VqInvoice-Customer")] public partial VqCustomer? Customer { get; set; }
    [SpoField(3)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(4), SpoMaxLength(60)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
}

[DefaultProperty(nameof(Number))]
[SpoView("0199e3b0-19a3-7c00-8000-000000000010")]
public partial class VqInvoiceView : SPOBaseView<int>, ISpoView<VqInvoiceView>
{
    public partial string Number { get; init; }
    public partial string? CustomerName { get; init; }
    public partial int Amount { get; init; }
    public partial string? Note { get; init; }

    public static IQueryable<VqInvoiceView> Define(ISpoViewSource s) =>
        s.Query<VqInvoice>().Select(i => new VqInvoiceView
        {
            Id = i.Id,
            Number = i.Number,
            CustomerName = i.Customer!.Name,
            Amount = i.Amount,
            Note = i.Note,
        });
}

public sealed class ViewQueryModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VqCustomer.SpoMetadata, VqInvoice.SpoMetadata];

    public IEnumerable<ViewMetadata> Views => [VqInvoiceView.SpoMetadata];
}

/// <summary>
/// Querying read-only views with all list helpers, untracked materialization, GetObjectByKey, write refusals and injection safety (card P1.F19.3, D-100).
/// </summary>
public abstract class ViewQueryTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel BuildModel() => new SpoModelBuilder().AddModule<ViewQueryModule>().Build(NewProvider());

    private void Seed(SpoModel model)
    {
        using var space = Db.OpenObjectSpace(model);
        var ada = space.CreateObject<VqCustomer>(1);
        ada.Name = "Ada";
        var bob = space.CreateObject<VqCustomer>(2);
        bob.Name = "Bob";

        void Add(int id, string number, VqCustomer? customer, int amount, string? note)
        {
            var inv = space.CreateObject<VqInvoice>(id);
            inv.Number = number;
            inv.Customer = customer;
            inv.Amount = amount;
            inv.Note = note;
        }

        Add(1, "INV-01", ada, 100, "alpha");
        Add(2, "INV-02", ada, 200, null);
        Add(3, "INV-03", bob, 200, "beta");
        Add(4, "INV-04", null, 50, "gamma");
        Add(5, "INV-05", bob, 300, "delta");
        space.CommitChanges();
    }

    [ConformanceFact]
    public async Task AllListHelpersWorkOverAView()
    {
        var model = BuildModel();
        Seed(model);

        using var space = Db.OpenObjectSpace(model);

        // Where (with null rule) + OrderBy (with Id tie-break)
        var filtered = space.Query<VqInvoiceView>()
            .Where(v => v.Note != "beta")
            .OrderBy(v => v.Amount)
            .ToList();
        Assert.Equal([4, 1, 2, 5], filtered.Select(v => v.Id));
        Assert.Equal("Ada", filtered[1].CustomerName);
        Assert.Null(filtered[0].CustomerName);

        // ToPage with totals
        var page = await space.Query<VqInvoiceView>()
            .OrderBy(v => v.Amount)
            .ToPageAsync(1, 2, q => new { Sum = q.Sum(x => x.Amount), Max = q.Max(x => x.Amount) });
        Assert.Equal(5, page.TotalCount);
        Assert.True(page.HasNext);
        Assert.Equal([4, 1], page.Items.Select(v => v.Id));
        Assert.Equal(850, page.Totals.Sum);
        Assert.Equal(300, page.Totals.Max);

        // ToPageAfter to the end
        var collected = new List<int>();
        string? cursor = null;
        do
        {
            var slice = await space.Query<VqInvoiceView>().OrderBy(v => v.Amount).ToPageAfterAsync(cursor, 2);
            collected.AddRange(slice.Items.Select(v => v.Id));
            cursor = slice.NextCursor;
        }
        while (cursor is not null);
        Assert.Equal([4, 1, 2, 3, 5], collected);

        // Text filter (literals + args), JSON filter, lambda filter, and text sort
        var textFilter = SpoFilter.Parse<VqInvoiceView>("Amount ge ? and Note ne null", [100]);
        var byText = space.Query<VqInvoiceView>().Where(textFilter).OrderBy("Amount desc, Number asc").ToList();
        Assert.Equal([5, 3, 1], byText.Select(v => v.Id));

        var jsonFilter = SpoFilter.FromJson<VqInvoiceView>(textFilter.ToJson());
        var byJson = await space.Query<VqInvoiceView>().Where(jsonFilter).OrderBy("Amount desc").ToListAsync();
        Assert.Equal([5, 3, 1], byJson.Select(v => v.Id));

        var lambdaFilter = SpoFilter.FromLambda<VqInvoiceView>(v => v.Amount >= 200);
        Assert.Equal(3, await space.Query<VqInvoiceView>().Where(lambdaFilter).CountAsync());

        // Streaming (direct and chunked)
        var streamed = new List<int>();
        await foreach (var item in space.Query<VqInvoiceView>().OrderBy(v => v.Id).AsAsyncEnumerable())
            streamed.Add(item.Id);
        Assert.Equal([1, 2, 3, 4, 5], streamed);

        var chunked = new List<int>();
        await foreach (var item in space.Query<VqInvoiceView>().OrderBy(v => v.Id).AsAsyncEnumerable(chunkSize: 2))
            chunked.Add(item.Id);
        Assert.Equal([1, 2, 3, 4, 5], chunked);

        // Lookup list (using [DefaultProperty(nameof(Number))] on the view)
        var lookup = await space.Query<VqInvoiceView>().Where(v => v.Amount >= 200).ToLookupListAsync<VqInvoiceView, int>();
        Assert.Equal([(2, "INV-02"), (3, "INV-03"), (5, "INV-05")], lookup.Select(x => (x.Id, x.Text)));

        // ToSqlString
        var sql = space.Query<VqInvoiceView>().Where(v => v.Amount > 100).OrderBy(v => v.Id).ToSqlString();
        Assert.Contains("v_VqInvoiceView", sql.Text, StringComparison.OrdinalIgnoreCase);

        // Server-mode collection (via factory so the reader opens a second connection)
        var definition = new SpoModelBuilder().AddModule<ViewQueryModule>().Define();
        await using var factory = Db.CreateFactory(definition);
        using var owner = factory.CreateObjectSpace();
        using var server = owner.CreateServerCollection<VqInvoiceView>(q => q.OrderBy(v => v.Id), pageSize: 2);
        Assert.Equal(5, await server.GetCountAsync());
        Assert.Equal("INV-01", (await server.GetItemAsync(0)).Number);
        Assert.Equal("INV-05", (await server.GetItemAsync(4)).Number);
    }

    [ConformanceFact]
    public async Task ViewInstancesAreUntrackedAndWorkInNestedObjectSpaces()
    {
        var model = BuildModel();
        Seed(model);

        using var space = Db.OpenObjectSpace(model);
        var first = space.Query<VqInvoiceView>().OrderBy(v => v.Id).First();
        var second = space.Query<VqInvoiceView>().OrderBy(v => v.Id).First();

        Assert.NotSame(first, second);
        Assert.Equal(first.Id, second.Id);
        Assert.Empty(space.ModifiedObjects);
        Assert.False(space.IsModified);
        var commit = space.CommitChanges();
        Assert.Empty(commit.Inserted);
        Assert.Empty(commit.Updated);
        Assert.Empty(commit.Deleted);

        // Nested ObjectSpace reads views through the root
        using var child = space.CreateNestedObjectSpace();
        var fromChild = await child.Query<VqInvoiceView>().Where(v => v.Id == 1).SingleAsync();
        Assert.Equal("INV-01", fromChild.Number);
        var byKeyChild = await child.GetObjectByKeyAsync<VqInvoiceView>(1);
        Assert.NotNull(byKeyChild);
        Assert.NotSame(fromChild, byKeyChild);
    }

    [ConformanceFact]
    public async Task GetObjectByKeyWorksForViewsAndRefusesUnknownTypes()
    {
        var model = BuildModel();
        Seed(model);

        using var space = Db.OpenObjectSpace(model);
        var sync = space.GetObjectByKey<VqInvoiceView>(3);
        var asyncRow = await space.GetObjectByKeyAsync<VqInvoiceView>(3);

        Assert.NotNull(sync);
        Assert.NotNull(asyncRow);
        Assert.NotSame(sync, asyncRow);
        Assert.Equal("INV-03", sync.Number);
        Assert.Equal("Bob", sync.CustomerName);
        Assert.Equal(200, sync.Amount);
        Assert.Null(space.GetObjectByKey<VqInvoiceView>(999));
        Assert.Null(await space.GetObjectByKeyAsync<VqInvoiceView>(999));

        // Non-model type fails with typed error SPO1008; wrong key type throws ArgumentException
        var badType = Assert.Throws<SpoObjectSpaceException>(() => space.GetObjectByKey<string>("x"));
        Assert.Equal(SpoObjectSpaceException.EntityNotInModel, badType.Code);
        var badTypeAsync = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.GetObjectByKeyAsync<string>("x"));
        Assert.Equal(SpoObjectSpaceException.EntityNotInModel, badTypeAsync.Code);
        Assert.Throws<ArgumentException>(() => space.GetObjectByKey<VqInvoiceView>("not-an-int"));
    }

    [ConformanceFact]
    public async Task ReadOnlyViewsRefuseAllWritesWithViewReadOnly()
    {
        var model = BuildModel();
        Seed(model);

        using var space = Db.OpenObjectSpace(model);

        var create = Assert.Throws<SpoObjectSpaceException>(() => space.CreateObject(typeof(VqInvoiceView)));
        Assert.Equal(SpoObjectSpaceException.ViewReadOnly, create.Code);

        var update = Assert.Throws<SpoObjectSpaceException>(() =>
            space.Query<VqInvoiceView>().ExecuteUpdate(s => s.Set(v => v.Amount, 999)));
        Assert.Equal(SpoObjectSpaceException.ViewReadOnly, update.Code);

        var updateAsync = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
            space.Query<VqInvoiceView>().ExecuteUpdateAsync(s => s.Set(v => v.Amount, 999)));
        Assert.Equal(SpoObjectSpaceException.ViewReadOnly, updateAsync.Code);

        var delete = Assert.Throws<SpoObjectSpaceException>(() => space.Query<VqInvoiceView>().ExecuteDelete());
        Assert.Equal(SpoObjectSpaceException.ViewReadOnly, delete.Code);

        var deleteAsync = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.Query<VqInvoiceView>().ExecuteDeleteAsync());
        Assert.Equal(SpoObjectSpaceException.ViewReadOnly, deleteAsync.Code);

        var raw = Assert.Throws<SpoObjectSpaceException>(() =>
            space.ExecuteSql("UPDATE \"VqInvoice\" SET \"Amount\" = 0", new SpoSqlParameters(),
                new SpoSqlWriteOptions { Tables = [typeof(VqInvoiceView)] }));
        Assert.Equal(SpoObjectSpaceException.ViewReadOnly, raw.Code);
    }

    [ConformanceFact]
    public void DynamicFiltersAndSortsOnViewsRejectOrParameterizeInjectionPayloads()
    {
        var model = BuildModel();
        Seed(model);

        using var space = Db.OpenObjectSpace(model);

        // Hostile text values are parameterized and never execute SQL
        string[] hostileValues =
        [
            "' OR 1=1 --",
            "'; DROP TABLE \"VqInvoice\"; --",
            "\" OR \"\"=\"",
        ];
        foreach (var payload in hostileValues)
        {
            var filter = SpoFilter.Parse<VqInvoiceView>("Number eq ?", [payload]);
            Assert.Empty(space.Query<VqInvoiceView>().Where(filter).ToList());
        }

        // Hostile syntax in filter or sort is rejected with SPO1230
        string[] hostileFilters =
        [
            "Number eq 'x'; DROP TABLE VqInvoice --",
            "1 eq 1",
            "UnknownCol eq 'x'",
        ];
        foreach (var bad in hostileFilters)
            Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.Parse<VqInvoiceView>(bad));

        string[] hostileSorts =
        [
            "Id; DROP TABLE VqInvoice --",
            "Id desc, (SELECT 1)",
            "UnknownCol asc",
        ];
        foreach (var bad in hostileSorts)
            Assert.Throws<SpoFilterSyntaxException>(() => space.Query<VqInvoiceView>().OrderBy(bad));

        // Underlying data intact
        Assert.Equal(5, space.Query<VqInvoiceView>().Count());
    }

    [ConformanceFact]
    public void RestrictedSourceWithoutViewRuleFailsClosedAtActivation()
    {
        var filtered = Assert.Throws<SpoModelException>(() =>
            new SpoModelBuilder().AddModule<ViewQueryModule>().UseQueryFilter(new InvoiceOnlyFilter()).Build(NewProvider()));
        Assert.Equal(SpoModelException.ViewSourceRestricted, filtered.Code);
    }

    private sealed class InvoiceOnlyFilter : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == VqInvoice.SpoMetadata.ClrName ? SpoFilter.False : null;
    }
}
