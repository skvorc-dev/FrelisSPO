using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Many objects by key in one call, <c>GetObjectsByKey</c> (card P1.F6.4).</summary>
public abstract class GetManyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-0000000000a1");
    private static readonly Guid TenantB = new("0195f3a0-0000-7000-8000-0000000000b2");

    private readonly bool _remote = fixture.IsRemote;
    private readonly List<SpoQuery> _statements = [];

    private sealed class OnlyBelowTen : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(Frelis.SPO.Abstractions.Metadata.EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == GcInt.SpoMetadata.ClrName ? SpoFilter.FromLambda<GcInt>(item => item.Id < 10) : null;
    }

    private SpoModel Model(bool tenant = false, bool filtered = false, int? maxParameters = null)
    {
        var builder = new SpoModelBuilder().AddModule<GetByKeyCacheModule>();
        if (tenant)
            builder.UseTenantMode();
        if (filtered)
            builder.UseQueryFilter(new OnlyBelowTen());
        return builder.Build(CommitFaultProvider.Wrap(NewProvider(), onQuery: _statements.Add, maxParameters: maxParameters));
    }

    private ISpoObjectSpace OpenAs(SpoModel model, Guid tenant) =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            b.UserId = "alice";
            b.TenantId = tenant;
        }));

    private SpoModel Seeded(int count, bool filtered = false, int? maxParameters = null)
    {
        var model = Model(filtered: filtered, maxParameters: maxParameters);
        using var seed = Open(model);
        for (var i = 1; i <= count; i++)
            seed.CreateObject<GcInt>(i).Name = "n" + i;
        seed.CommitChanges();
        _statements.Clear();
        return model;
    }

    private static SpoKeyValue[] Keys(params int[] ids) => [.. ids.Select(static id => new SpoKeyValue(id))];

    private static int[] Ids(IEnumerable<GcInt> items) => [.. items.Select(static item => item.Id)];

    [ConformanceFact]
    public void ResultsKeepTheOrderOfTheKeysAndLeaveOutMissingKeys()
    {
        var model = Seeded(5);
        using var space = Open(model);

        var found = space.GetObjectsByKey<GcInt>(Keys(4, 99, 1, 3, 4));

        Assert.Equal([4, 1, 3, 4], Ids(found));
        Assert.Same(found[0], found[3]);
        Assert.Same(found[1], space.GetObjectByKey<GcInt>(1));
    }

    [ConformanceFact]
    public async Task TrackedObjectsAreReusedAndTheMissesTakeOneStatement()
    {
        var model = Seeded(5);
        using var space = Open(model);
        var tracked = space.GetObjectByKey<GcInt>(2)!;
        tracked.Name = "changed";
        var gone = space.GetObjectByKey<GcInt>(3)!;
        space.Delete(gone);
        var added = space.CreateObject<GcInt>(50);
        _statements.Clear();

        var found = await space.GetObjectsByKeyAsync<GcInt>(Keys(1, 2, 3, 50, 5));

        Assert.Equal([1, 2, 50, 5], Ids(found));
        Assert.Same(tracked, found[1]);
        Assert.Equal("changed", found[1].Name);
        Assert.Same(added, found[2]);
        Assert.Single(_statements);

        _statements.Clear();
        var again = await space.GetObjectsByKeyAsync<GcInt>(Keys(5, 2));
        Assert.Equal([5, 2], Ids(again));
        Assert.Empty(_statements);
    }

    [ConformanceFact]
    public void NoKeysAndAKeyThatDoesNotFitReadNothing()
    {
        var model = Seeded(2);
        using var space = Open(model);

        Assert.Empty(space.GetObjectsByKey<GcInt>([]));
        Assert.Throws<ArgumentException>(() => space.GetObjectsByKey<GcInt>([new SpoKeyValue(1), new SpoKeyValue("two")]));
        Assert.Throws<ArgumentNullException>(() => space.GetObjectsByKey<GcInt>([new SpoKeyValue(1), null!]));
        Assert.Throws<ArgumentNullException>(() => space.GetObjectsByKey<GcInt>(null!));
        Assert.Empty(_statements);
    }

    [ConformanceFact]
    public void TheSequenceOfKeysMayReadThroughTheSameObjectSpace()
    {
        var model = Seeded(3);
        using var space = Open(model);

        var found = space.GetObjectsByKey<GcInt>(Enumerable.Range(1, 3).Select(i => space.GetObjectByKey<GcInt>(i) is { } item ? new SpoKeyValue(item.Id) : new SpoKeyValue(0)));

        Assert.Equal([1, 2, 3], Ids(found));
    }

    [ConformanceFact]
    public void TextKeysThatLookLikeSqlStayData()
    {
        var model = Model();
        const string hostile = "x'; DROP TABLE \"GcText\"; --";
        using (var seed = Open(model))
        {
            seed.CreateObject<GcText>(hostile).Name = "hostile";
            seed.CreateObject<GcText>("plain").Name = "plain";
            seed.CommitChanges();
        }
        using var space = Open(model);

        var found = space.GetObjectsByKey<GcText>([new SpoKeyValue("' OR 1=1 --"), new SpoKeyValue(hostile), new SpoKeyValue("%")]);

        Assert.Equal(["hostile"], found.Select(static item => item.Name));
        Assert.Equal(2, space.Query<GcText>().Count());
    }

    [ConformanceFact]
    public void MoreKeysThanOneStatementTakesAreReadInChunks()
    {
        var model = Seeded(40, maxParameters: 16);
        using var space = Open(model);
        var ids = Enumerable.Range(1, 40).Reverse().ToArray();

        var found = space.GetObjectsByKey<GcInt>(Keys(ids));

        Assert.Equal(ids, Ids(found));
        // A provider that sends a key list as one array needs one statement; any other needs several.
        Assert.True(NewProvider().Name == "PostgreSQL" ? _statements.Count >= 1 : _statements.Count > 1);
    }

    [ConformanceFact]
    public void TwoThousandFiveHundredKeysComeBackInOrder()
    {
        var model = Seeded(2_500);
        using var space = Open(model);
        var ids = Enumerable.Range(1, 2_500).Reverse().ToArray();

        Assert.Equal(ids, Ids(space.GetObjectsByKey<GcInt>(Keys(ids))));
    }

    [ConformanceFact]
    public void SoftDeletedRowsAreLeftOut()
    {
        var model = Model();
        var live = Guid.CreateVersion7();
        var deleted = Guid.CreateVersion7();
        using (var seed = Open(model))
        {
            seed.CreateObject<GcGuid>(live).Name = "live";
            seed.CreateObject<GcGuid>(deleted).Name = "deleted";
            seed.CommitChanges();
            seed.Delete(seed.GetObjectByKey<GcGuid>(deleted)!);
            seed.CommitChanges();
        }
        using var space = Open(model);

        Assert.Equal(["live"], space.GetObjectsByKey<GcGuid>([deleted, live]).Select(static item => item.Name));
    }

    [ConformanceFact]
    public void ATenantSeesOnlyItsOwnRows()
    {
        var model = Model(tenant: true);
        var ours = Guid.CreateVersion7();
        var theirs = Guid.CreateVersion7();
        using (var seed = OpenAs(model, TenantA))
        {
            seed.CreateObject<GcGuid>(ours).Name = "ours";
            seed.CommitChanges();
        }
        using (var seed = OpenAs(model, TenantB))
        {
            seed.CreateObject<GcGuid>(theirs).Name = "theirs";
            seed.CommitChanges();
        }
        using var space = OpenAs(model, TenantA);

        Assert.Equal(["ours"], space.GetObjectsByKey<GcGuid>([theirs, ours]).Select(static item => item.Name));
    }

    [ConformanceFact]
    public void AQueryFilterHidesRowsFromTheCall()
    {
        var model = Seeded(12, filtered: true);
        using var space = Open(model);

        Assert.Equal([9, 2], Ids(space.GetObjectsByKey<GcInt>(Keys(11, 9, 10, 2))));
    }

    [ConformanceFact]
    public void AViewAnswersTheKeysItHasInTheirOrder()
    {
        var model = new SpoModelBuilder().AddModule<ViewQueryModule>().Build(NewProvider());
        if (_remote)
            return; // a view is not read through a middle-tier client (card P1.F19.3)
        using (var seed = Db.OpenObjectSpace(model))
        {
            seed.CreateObject<VqInvoice>(1).Number = "INV-01";
            seed.CreateObject<VqInvoice>(2).Number = "INV-02";
            seed.CommitChanges();
        }
        using var space = Db.OpenObjectSpace(model);

        var found = space.GetObjectsByKey<VqInvoiceView>(Keys(2, 7, 1, 2));

        Assert.Equal(["INV-02", "INV-01", "INV-02"], found.Select(static view => view.Number));
    }

    [ConformanceFact]
    public void ANestedObjectSpaceCopiesWhatItsParentHolds()
    {
        var model = Seeded(3);
        using var parent = Open(model);
        parent.GetObjectByKey<GcInt>(1)!.Name = "in parent";
        parent.Delete(parent.GetObjectByKey<GcInt>(2)!);
        parent.CreateObject<GcInt>(50).Name = "new in parent";
        if (_remote)
            return; // nested ObjectSpaces of a client are covered by the nested suites
        using var child = parent.CreateNestedObjectSpace();

        var found = child.GetObjectsByKey<GcInt>(Keys(1, 2, 3, 50));

        Assert.Equal(["in parent", "n3", "new in parent"], found.Select(static item => item.Name));
    }
}
