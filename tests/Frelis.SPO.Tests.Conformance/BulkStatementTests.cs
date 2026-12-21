using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>An item with soft delete, a version and the audit stamps; tags link to it many-to-many.</summary>
[SpoEntity("2b7e5a10-4c3d-4e8f-9a61-7d0c1f2e3b01")]
public partial class BkItem : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(3), SpoMaxLength(40)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }

    [SpoAssociation("BkItem-Tags")] public partial SpoCollection<BkTag> Tags { get; }
}

/// <summary>A plain row without system fields: a delete is a real DELETE, after its link rows.</summary>
[SpoEntity("2b7e5a10-4c3d-4e8f-9a61-7d0c1f2e3b02")]
public partial class BkRaw : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }

    [SpoAssociation("BkRaw-Tags")] public partial SpoCollection<BkTag> Tags { get; }
}

/// <summary>A tag with a text key, linked to items and to plain rows.</summary>
[SpoEntity("2b7e5a10-4c3d-4e8f-9a61-7d0c1f2e3b03")]
[SpoMaxLength(40)]
public partial class BkTag : SPOLiteObject<string>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("BkItem-Tags")] public partial SpoCollection<BkItem> Items { get; }
    [SpoAssociation("BkRaw-Tags")] public partial SpoCollection<BkRaw> Raws { get; }
}

/// <summary>An owner of parts: an aggregated collection, so its rows cannot be deleted by one statement (the parts would stay).</summary>
[SpoEntity("2b7e5a10-4c3d-4e8f-9a61-7d0c1f2e3b04")]
public partial class BkOwner : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("BkPart-Owner"), SpoAggregated] public partial SpoCollection<BkPart> Parts { get; }
}

/// <summary>A part owned by its owner.</summary>
[SpoEntity("2b7e5a10-4c3d-4e8f-9a61-7d0c1f2e3b05")]
public partial class BkPart : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("BkPart-Owner")] public partial BkOwner? Owner { get; set; }
}

/// <summary>A marked class: a change of its rows tells the security-change sinks.</summary>
[SpoSecurityRelevant]
[SpoEntity("2b7e5a10-4c3d-4e8f-9a61-7d0c1f2e3b06")]
public partial class BkRole : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class BulkStatementModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [BkItem.SpoMetadata, BkRaw.SpoMetadata, BkTag.SpoMetadata, BkOwner.SpoMetadata, BkPart.SpoMetadata, BkRole.SpoMetadata];
}

/// <summary>
/// <c>ExecuteUpdate</c> and <c>ExecuteDelete</c> (card P1.F22.1, D-137): one set-based statement through the row-scope pipeline, with version and
/// modified stamps, the soft-delete form, link rows deleted first, and the typed refusals. Tenant and company scope: see the isolation matrix.
/// </summary>
public abstract class BulkStatementTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<BulkStatementModule>().Build(NewProvider());

    // Items 1..4 ("a", "b", "c", "d" with amounts 10, 20, 30, 40, the first without a note) and raws 1..3 with tags.
    private SpoModel Seeded()
    {
        var model = Model();
        using var space = Open(model);
        var tag = space.CreateObject<BkTag>(new SpoKeyValue("t1"));
        tag.Name = "tag";
        for (var i = 1; i <= 4; i++)
        {
            var item = space.CreateObject<BkItem>(i);
            (item.Name, item.Amount) = (((char)('a' + i - 1)).ToString(), i * 10);
            item.Note = i == 1 ? null : "n" + i;
            item.Tags.Add(tag);
        }
        for (var i = 1; i <= 3; i++)
        {
            var raw = space.CreateObject<BkRaw>(i);
            (raw.Name, raw.Amount) = ("r" + i, i);
            raw.Tags.Add(tag);
        }
        space.CommitChanges();
        return model;
    }

    [ConformanceFact]
    public void PromotedNumericBulkUpdateTouchesExactlyTheSelectedRows()
    {
        var model = Seeded();
        using var space = Open(model);
        var amounts = new[] { 10, 20, 30, 40 };
        double threshold = 19.5;
        var selected = amounts.Where(amount => amount > threshold).ToArray();
        Assert.Equal(selected.Length, space.Query<BkItem>().Where(item => item.Amount > threshold).ExecuteUpdate(setters => setters.Set(item => item.Note, "selected")));
        Assert.Equal(selected, space.Query<BkItem>().Where(item => item.Note == "selected").OrderBy(item => item.Amount).Select(item => item.Amount).ToList());
    }

    [ConformanceFact]
    public void PromotedNumericBulkDeleteTouchesExactlyTheSelectedRows()
    {
        var model = Seeded();
        using var space = Open(model);
        var amounts = new[] { 10, 20, 30, 40 };
        double threshold = 20.5;
        var deleted = amounts.Where(amount => amount < threshold).ToArray();
        Assert.Equal(deleted.Length, space.Query<BkItem>().Where(item => item.Amount < threshold).ExecuteDelete());
        Assert.Equal(amounts.Except(deleted), space.Query<BkItem>().OrderBy(item => item.Amount).Select(item => item.Amount).ToList());
    }

    [ConformanceFact]
    public void UpdateChangesTheRowsOfAnEqualityRangeStringAndNullFilter()
    {
        var model = Seeded();
        using var space = Open(model);

        Assert.Equal(1, space.Query<BkItem>().Where(x => x.Name == "a").ExecuteUpdate(s => s.Set(x => x.Amount, 11)));
        Assert.Equal(2, space.Query<BkItem>().Where(x => x.Amount >= 30).ExecuteUpdate(s => s.Set(x => x.Note, "range")));
        Assert.Equal(1, space.Query<BkItem>().Where(x => x.Note == null).ExecuteUpdate(s => s.Set(x => x.Note, "was null")));
        Assert.Equal(2, space.Query<BkItem>().Where(x => x.Name.StartsWith("c") || x.Name.Contains("d")).ExecuteUpdate(s => s.Set(x => x.Name, "cd")));
        Assert.Equal(0, space.Query<BkItem>().Where(x => x.Amount > 1000).ExecuteUpdate(s => s.Set(x => x.Amount, 0)));

        using var read = Open(model);
        Assert.Equal([(1, "a", 11, "was null"), (2, "b", 20, "n2"), (3, "cd", 30, "range"), (4, "cd", 40, "range")],
            read.Query<BkItem>().OrderBy(x => x.Id).AsEnumerable().Select(x => (x.Id, x.Name, x.Amount, x.Note)).ToList());
    }

    [ConformanceFact]
    public async Task UpdateTakesAnExpressionOverTheSameRowAndAsyncDoesTheSame()
    {
        var model = Seeded();
        using var space = Open(model);

        Assert.Equal(4, await space.Query<BkItem>().ExecuteUpdateAsync(s => s.Set(x => x.Amount, x => x.Amount * 2 + 1)));
        Assert.Equal(1, await space.Query<BkItem>().Where(x => x.Id == 1).ExecuteUpdateAsync(s => s.Set(x => x.Note, x => x.Note ?? "none").Set(x => x.Amount, x => x.Amount - 1)));

        using var read = Open(model);
        Assert.Equal([(1, 20, "none"), (2, 41, "n2"), (3, 61, "n3"), (4, 81, "n4")],
            read.Query<BkItem>().OrderBy(x => x.Id).AsEnumerable().Select(x => (x.Id, x.Amount, x.Note)).ToList());
    }

    [ConformanceFact]
    public void UpdateMovesTheVersionAndTheModifiedStampOfEveryChangedRow()
    {
        var model = Seeded();
        long before;
        DateTime modifiedBefore;
        using (var read = Open(model))
        {
            var first = read.GetObjectByKey<BkItem>(1)!;
            (before, modifiedBefore) = (first.Version, first.ModifiedAt);
        }

        using var space = Open(model);
        Assert.Equal(2, space.Query<BkItem>().Where(x => x.Id <= 2).ExecuteUpdate(s => s.Set(x => x.Amount, 5)));

        using var after = Open(model);
        var items = after.Query<BkItem>().OrderBy(x => x.Id).ToList();
        Assert.Equal([before + 1, before + 1, before, before], items.Select(x => x.Version).ToArray());
        Assert.True(items[0].ModifiedAt >= modifiedBefore && items[0].ModifiedAt >= items[2].ModifiedAt);
    }

    [ConformanceFact]
    public void DeleteOfASoftDeleteClassMarksTheRowsAndOnlyDeletedFindsThem()
    {
        var model = Seeded();
        using var space = Open(model);

        Assert.Equal(2, space.Query<BkItem>().Where(x => x.Amount <= 20).ExecuteDelete());
        Assert.Equal(0, space.Query<BkItem>().Where(x => x.Amount <= 20).ExecuteDelete()); // already marked: not selected again

        using var read = Open(model);
        Assert.Equal([3, 4], read.Query<BkItem>().OrderBy(x => x.Id).Select(x => x.Id).ToList());
        var deleted = read.Query<BkItem>().OnlyDeleted().OrderBy(x => x.Id).ToList();
        Assert.Equal([1, 2], deleted.Select(x => x.Id).ToArray());
        Assert.All(deleted, x => Assert.NotNull(x.DeletedAt));
        Assert.Equal(2, read.Query<BkItem>().IncludeDeleted().Where(x => x.Amount <= 20).Count());

        // OnlyDeleted and IncludeDeleted are query shapes of a bulk call too.
        using var again = Open(model);
        Assert.Equal(2, again.Query<BkItem>().OnlyDeleted().ExecuteUpdate(s => s.Set(x => x.Note, "gone")));
        Assert.Equal(4, again.Query<BkItem>().IncludeDeleted().ExecuteUpdate(s => s.Set(x => x.Amount, 7)));
    }

    [ConformanceFact]
    public void DeleteOfAPlainClassDeletesItsLinkRowsFirstAndLeavesNone()
    {
        var model = Seeded();
        using (var space = Open(model))
        {
            // A link row left behind would break the foreign key of the delete.
            Assert.Equal(2, space.Query<BkRaw>().Where(x => x.Amount <= 2).ExecuteDelete());
        }
        using var read = Open(model);
        Assert.Equal([3], read.Query<BkRaw>().Select(x => x.Id).ToList());
        var tag = read.Query<BkTag>().Include(x => x.Raws).Include(x => x.Items).Single();
        Assert.Equal([3], tag.Raws.Select(x => x.Id).ToArray());
        Assert.Equal(4, tag.Items.Count);
    }

    [ConformanceFact]
    public void ATrackedObjectChangedByABulkCallFailsItsNextCommitWithTheConcurrencyError()
    {
        var model = Seeded();
        using var space = Open(model);
        var tracked = space.GetObjectByKey<BkItem>(1)!;
        Assert.Equal(1, space.Query<BkItem>().Where(x => x.Id == 1).ExecuteUpdate(s => s.Set(x => x.Amount, 99)));

        tracked.Name = "late";
        Assert.Throws<SpoConcurrencyException>(space.CommitChanges);
        Assert.Equal(10, tracked.Amount); // not refreshed
    }

    [ConformanceFact]
    public void ShapesAndSetExpressionsOutsideTheSubsetAreRefusedNamingTheOperator()
    {
        var model = Seeded();
        using var space = Open(model);

        Assert.Equal("OrderBy", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<BkItem>().OrderBy(x => x.Id).ExecuteDelete()).Operator);
        Assert.Equal("Take", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<BkItem>().Take(1).ExecuteDelete()).Operator);
        Assert.Equal("Skip", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<BkItem>().Skip(1).ExecuteUpdate(s => s.Set(x => x.Amount, 1))).Operator);
        Assert.Equal("Include", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<BkItem>().Include(x => x.Tags).ExecuteDelete()).Operator);
        Assert.Equal("Select", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<BkItem>().Select(x => new { x.Id }).ExecuteDelete()).Operator);
        Assert.Equal("GroupBy", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<BkItem>().GroupBy(x => x.Amount).ExecuteDelete()).Operator);
        // Set expressions: a method call, a field of another type of arithmetic, a key and a system field.
        Assert.NotNull(Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<BkItem>().ExecuteUpdate(s => s.Set(x => x.Name, x => x.Name.ToUpper()))).Operator);
        Assert.NotNull(Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<BkItem>().ExecuteUpdate(s => s.Set(x => x.Id, 5))).Operator);
        Assert.NotNull(Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<BkItem>().ExecuteUpdate(s => s.Set(x => x.Version, 5L))).Operator);
        Assert.NotNull(Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<BkItem>().ExecuteUpdate(s => s.Set(x => x.Amount, x => x.Amount).Set(x => x.Amount, 3))).Operator);
        Assert.Throws<ArgumentException>(() => space.Query<BkItem>().ExecuteUpdate(s => s));

        using var read = Open(model);
        Assert.Equal(4, read.Query<BkItem>().Count()); // nothing ran
    }

    [ConformanceFact]
    public void ATooLongValueFailsBeforeAnySqlAndHostileValuesStayData()
    {
        var model = Seeded();
        using var space = Open(model);
        var long41 = new string('x', 41);

        var error = Assert.Throws<SpoValueException>(() => space.Query<BkItem>().ExecuteUpdate(s => s.Set(x => x.Name, long41)));
        Assert.Equal("SPO1077", error.Code);

        const string hostile = "x'; DROP TABLE \"BkItem\"; --";
        Assert.Equal(4, space.Query<BkItem>().ExecuteUpdate(s => s.Set(x => x.Name, hostile)));
        Assert.Equal(0, space.Query<BkItem>().Where(x => x.Name == "' OR '1'='1").ExecuteUpdate(s => s.Set(x => x.Amount, 0)));
        Assert.Equal(4, space.Query<BkItem>().Where(x => x.Name == hostile).ExecuteDelete());
        Assert.Equal(0, space.Query<BkItem>().Count());
    }

    [ConformanceFact]
    public void ABulkCallInsideABlockIsCommittedWithItAndRolledBackWithIt()
    {
        var model = Seeded();
        using (var space = Open(model))
        {
            space.ExecuteInTransaction(_ => Assert.Equal(4, space.Query<BkItem>().ExecuteUpdate(s => s.Set(x => x.Amount, 1))));
            Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
            {
                space.Query<BkItem>().ExecuteUpdate(s => s.Set(x => x.Amount, 2));
                throw new InvalidOperationException("rolled back");
            }));
        }
        using (var read = Open(model))
            Assert.All(read.Query<BkItem>().ToList(), x => Assert.Equal(1, x.Amount));

        // A failing bulk call leaves the block usable, and the call before it stays.
        using var failing = Open(model);
        failing.ExecuteInTransaction(_ =>
        {
            failing.Query<BkItem>().ExecuteUpdate(s => s.Set(x => x.Amount, 3));
            Assert.Throws<SpoQueryNotSupportedException>(() => failing.Query<BkItem>().Take(1).ExecuteDelete());
            Assert.Equal(4, failing.Query<BkItem>().Where(x => x.Amount == 3).Count());
        });
        using var after = Open(model);
        Assert.All(after.Query<BkItem>().ToList(), x => Assert.Equal(3, x.Amount));
    }

    private sealed class AllowAll : ISpoWriteGate
    {
        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context) => SpoGateResult.Allow;
    }

    private sealed class Sink : ISpoSecurityChangeSink
    {
        public int Calls { get; private set; }

        public void Reset() => Calls = 0;

        public void SecurityDataChanged(Guid? tenantId, IReadOnlyList<EntityMetadata> types) => Calls++;
    }

    [ConformanceFact]
    public void AWriteGateRefusesTheCallBeforeAnySqlUntilItCanAnswerForASet()
    {
        var seeded = Seeded();
        var model = new SpoModelBuilder().AddModule<BulkStatementModule>().UseWriteGate(new AllowAll()).Build(NewProvider());
        using var space = Open(model);

        var refused = Assert.Throws<SpoObjectSpaceException>(() => space.Query<BkItem>().ExecuteUpdate(s => s.Set(x => x.Amount, 1)));
        Assert.Equal("SPO1177", refused.Code);
        Assert.Contains("BkItem", refused.Message, StringComparison.Ordinal);
        Assert.Equal("SPO1177", Assert.Throws<SpoObjectSpaceException>(() => space.Query<BkItem>().ExecuteDelete()).Code);
        using var read = Open(seeded);
        Assert.Equal(4, read.Query<BkItem>().Where(x => x.Amount >= 10).Count());
    }

    [ConformanceFact]
    public void ADeleteOfAClassWithOwnedChildrenIsRefusedAndItsUpdateIsNot()
    {
        var model = Seeded();
        using var space = Open(model);
        var owner = space.CreateObject<BkOwner>(1);
        owner.Name = "o";
        space.CreateObject<BkPart>(1).Owner = owner;
        space.CommitChanges();

        Assert.Equal("SPO1177", Assert.Throws<SpoObjectSpaceException>(() => space.Query<BkOwner>().ExecuteDelete()).Code);
        Assert.Equal(1, space.Query<BkOwner>().ExecuteUpdate(s => s.Set(x => x.Name, "renamed")));
        Assert.Equal(1, space.Query<BkOwner>().Count());
    }

    [ConformanceFact]
    public void ABulkChangeOfAMarkedClassTellsTheSecurityChangeSinkOnce()
    {
        var sink = new Sink();
        var definition = new SpoModelBuilder().AddModule<BulkStatementModule>().Define();
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o => o.UseSecurityChangeSink(sink)));
        using var space = factory.CreateObjectSpace();
        space.CreateObject<BkRole>(1).Name = "admin";
        space.CommitChanges();
        Assert.Equal(1, sink.Calls);

        Assert.Equal(1, space.Query<BkRole>().ExecuteUpdate(s => s.Set(x => x.Name, "root")));
        Assert.Equal(2, sink.Calls);
        Assert.Equal(0, space.Query<BkRole>().Where(x => x.Name == "none").ExecuteDelete()); // nothing changed: nobody is told
        Assert.Equal(2, sink.Calls);
        Assert.Equal(1, space.Query<BkRole>().ExecuteDelete());
        Assert.Equal(3, sink.Calls);
    }

    private (ISpoObjectSpaceFactory Factory, Sink Sink) SinkFactory()
    {
        var sink = new Sink();
        var definition = new SpoModelBuilder().AddModule<BulkStatementModule>().Define();
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        var factory = SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o => o.UseSecurityChangeSink(sink)));
        using var space = factory.CreateObjectSpace();
        space.CreateObject<BkRole>(1).Name = "admin";
        space.CommitChanges();
        sink.Reset();
        return (factory, sink);
    }

    [ConformanceFact]
    public void AThrowingBulkExecutedHandlerDoesNotKeepTheSinksFromHearingOfTheStandingChange()
    {
        var (factory, sink) = SinkFactory();
        using var owned = factory;
        using var space = factory.CreateObjectSpace();
        space.BulkExecuted += (_, _) => throw new InvalidOperationException("observer");

        Assert.Throws<SpoAfterCommitException>(() => space.Query<BkRole>().ExecuteUpdate(s => s.Set(x => x.Name, "root")));
        Assert.Equal(1, sink.Calls);
        using var read = factory.CreateObjectSpace();
        Assert.Equal("root", read.Query<BkRole>().Single().Name);
    }

    [ConformanceFact]
    public void ABulkChangeInsideABlockTellsTheSinksWhenTheOuterBlockCommitsNotBefore()
    {
        var (factory, sink) = SinkFactory();
        using var owned = factory;
        using var space = factory.CreateObjectSpace();

        space.ExecuteInTransaction(_ =>
        {
            space.ExecuteInTransaction(_ => space.Query<BkRole>().ExecuteUpdate(s => s.Set(x => x.Name, "root"))); // a savepoint released
            Assert.Equal(0, sink.Calls);
            space.Query<BkRole>().ExecuteUpdate(s => s.Set(x => x.Name, "again"));
            Assert.Equal(0, sink.Calls);
        });
        Assert.Equal(1, sink.Calls); // once for the block
    }

    // Card P1.CR.18: the block committed, then an acceptance callback (a CollectionChanged handler) threw: the change stands and the sinks must still hear of it.
    [ConformanceFact]
    public void AThrowingCollectionHandlerBehindTheBlockCommitDoesNotKeepTheSinksFromHearing()
    {
        var (factory, sink) = SinkFactory();
        using var owned = factory;
        using (var seed = factory.CreateObjectSpace())
        {
            var owner = seed.CreateObject<BkOwner>(1);
            owner.Name = "o";
            seed.CreateObject<BkPart>(1).Owner = owner;
            seed.CommitChanges();
        }
        using var space = factory.CreateObjectSpace();
        var loaded = space.GetObjectByKey<BkOwner>(1)!;
        var part = loaded.Parts.Single();
        loaded.Parts.CollectionChanged += (_, _) => throw new InvalidOperationException("observer");

        var thrown = Record.Exception(() => space.ExecuteInTransaction(_ =>
        {
            space.Query<BkRole>().ExecuteUpdate(s => s.Set(x => x.Name, "root"));
            space.Delete(part);
            space.CommitChanges(); // written into the block's layer; the child leaves its collection when the block commits
        }));
        Assert.True(thrown is not null, "parts " + loaded.Parts.Count);

        using var read = factory.CreateObjectSpace();
        Assert.Equal("root", read.Query<BkRole>().Single().Name);
        Assert.Equal(1, sink.Calls);
    }

    [ConformanceFact]
    public void ABulkChangeInsideABlockThatRollsBackTellsNoSink()
    {
        var (factory, sink) = SinkFactory();
        using var owned = factory;
        using var space = factory.CreateObjectSpace();

        Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
        {
            space.Query<BkRole>().ExecuteUpdate(s => s.Set(x => x.Name, "root"));
            throw new InvalidOperationException("undo");
        }));
        Assert.Equal(0, sink.Calls);

        // A nested block that fails and is caught: its change is undone, so it tells nothing; the outer block's own change does.
        space.ExecuteInTransaction(_ =>
        {
            try
            {
                space.ExecuteInTransaction(_ =>
                {
                    space.Query<BkRole>().ExecuteUpdate(s => s.Set(x => x.Name, "inner"));
                    throw new InvalidOperationException("undo inner");
                });
            }
            catch (InvalidOperationException)
            {
            }
        });
        Assert.Equal(0, sink.Calls);
        using var read = factory.CreateObjectSpace();
        Assert.Equal("admin", read.Query<BkRole>().Single().Name);
    }
}
