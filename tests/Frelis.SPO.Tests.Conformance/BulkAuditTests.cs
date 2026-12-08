using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A note with soft delete that other rows may refer to.</summary>
[SpoEntity("2b7e5a10-4c3d-4e8f-9a61-7d0c1f2e3b11")]
public partial class BaNote : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

/// <summary>A row that refers to a note.</summary>
[SpoEntity("2b7e5a10-4c3d-4e8f-9a61-7d0c1f2e3b12")]
public partial class BaRef : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("BaRef-Note")] public partial BaNote? Note { get; set; }
}

public sealed class BulkAuditModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [BkItem.SpoMetadata, BkRaw.SpoMetadata, BkTag.SpoMetadata, BaNote.SpoMetadata, BaRef.SpoMetadata];
}

/// <summary>
/// The row limit, the event and the purge of bulk calls (card P1.F22.3, D-137). Audit itself is step F15 and does not exist yet: a class has
/// no audit level, so there is no entry to write and nothing to refuse; the stamps of P1.F22.1 are the audit of level Basic.
/// </summary>
public abstract class BulkAuditTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private ISpoObjectSpaceFactory Factory(int? limit = null)
    {
        var definition = new SpoModelBuilder().AddModule<BulkAuditModule>().Define();
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        return SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o => o.BulkAuditRowLimit = limit));
    }

    private static void SeedItems(ISpoObjectSpaceFactory factory, int count)
    {
        using var space = factory.CreateObjectSpace();
        for (var i = 1; i <= count; i++)
            space.CreateObject<BkItem>(i).Name = "i" + i;
        space.CommitChanges();
    }

    [ConformanceFact]
    public void MoreRowsThanTheLimitRollTheCallBackAndSayHowManyMatched()
    {
        using var factory = Factory(limit: 3);
        SeedItems(factory, 4);
        using var space = factory.CreateObjectSpace();

        var error = Assert.Throws<SpoObjectSpaceException>(() => space.Query<BkItem>().ExecuteUpdate(s => s.Set(x => x.Amount, 7)));
        Assert.Equal("SPO1178", error.Code);
        Assert.Contains('4', error.Message);
        Assert.Contains('3', error.Message);
        Assert.Equal("SPO1178", Assert.Throws<SpoObjectSpaceException>(() => space.Query<BkItem>().ExecuteDelete()).Code);
        Assert.Equal(0, space.Query<BkItem>().Where(x => x.Amount == 7).Count());
        Assert.Equal(4, space.Query<BkItem>().Count());

        // Within the limit it runs; narrowing the call is the way out.
        Assert.Equal(3, space.Query<BkItem>().Where(x => x.Id <= 3).ExecuteUpdate(s => s.Set(x => x.Amount, 7)));
    }

    [ConformanceFact]
    public void ARaisedLimitLetsTheCallRunAndTheDefaultIsTenThousand()
    {
        using (var raised = Factory(limit: 4))
        {
            SeedItems(raised, 4);
            using var space = raised.CreateObjectSpace();
            Assert.Equal(4, space.Query<BkItem>().ExecuteUpdate(s => s.Set(x => x.Amount, 1)));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoDataLayerOptions().BulkAuditRowLimit = 0);
        Assert.Null(new SpoDataLayerOptions().BulkAuditRowLimit); // null takes the default of 10 000
    }

    [ConformanceFact]
    public void ATooLargeCallInsideABlockIsUndoneAndTheBlockStaysUsable()
    {
        using var factory = Factory(limit: 3);
        SeedItems(factory, 4);
        using var space = factory.CreateObjectSpace();
        space.ExecuteInTransaction(_ =>
        {
            Assert.Equal(2, space.Query<BkItem>().Where(x => x.Id <= 2).ExecuteUpdate(s => s.Set(x => x.Amount, 5)));
            Assert.Equal("SPO1178", Assert.Throws<SpoObjectSpaceException>(() => space.Query<BkItem>().ExecuteUpdate(s => s.Set(x => x.Amount, 6))).Code);
            Assert.Equal(2, space.Query<BkItem>().Where(x => x.Amount == 5).Count());
        });
        using var read = factory.CreateObjectSpace();
        Assert.Equal(2, read.Query<BkItem>().Where(x => x.Amount == 5).Count());
        Assert.Equal(0, read.Query<BkItem>().Where(x => x.Amount == 6).Count());
    }

    [ConformanceFact]
    public void BulkExecutedFiresOnceForEachCallWithTheOperationAndTheCount()
    {
        using var factory = Factory();
        SeedItems(factory, 3);
        using var space = factory.CreateObjectSpace();
        var seen = new List<(string Type, SpoWriteOperation Operation, int Rows)>();
        space.BulkExecuted += (_, e) => seen.Add((e.Type.ClrName, e.Operation, e.RowsAffected));

        space.Query<BkItem>().ExecuteUpdate(s => s.Set(x => x.Amount, 1));
        space.Query<BkItem>().Where(x => x.Id == 1).ExecuteDelete();
        space.Query<BkItem>().OnlyDeleted().ExecuteDelete(purge: true);
        space.Query<BkItem>().Where(x => x.Id == 99).ExecuteDelete(); // nothing matched: it still ran, with a count of 0

        Assert.Equal([(BkItem.SpoMetadata.ClrName, SpoWriteOperation.Update, 3), (BkItem.SpoMetadata.ClrName, SpoWriteOperation.Delete, 1),
            (BkItem.SpoMetadata.ClrName, SpoWriteOperation.Purge, 1), (BkItem.SpoMetadata.ClrName, SpoWriteOperation.Delete, 0)], seen);
    }

    [ConformanceFact]
    public void PurgeDeletesSoftDeletedRowsAndTheirLinkRowsForGood()
    {
        using var factory = Factory();
        using (var seed = factory.CreateObjectSpace())
        {
            var tag = seed.CreateObject<BkTag>(new SpoKeyValue("t"));
            tag.Name = "tag";
            for (var i = 1; i <= 3; i++)
            {
                var item = seed.CreateObject<BkItem>(i);
                item.Name = "i" + i;
                item.Tags.Add(tag);
            }
            seed.CommitChanges();
        }
        using var space = factory.CreateObjectSpace();
        Assert.Equal(2, space.Query<BkItem>().Where(x => x.Id <= 2).ExecuteDelete());
        Assert.Equal(2, space.Query<BkItem>().IncludeDeleted().Where(x => x.Id <= 2).Count());

        Assert.Equal(2, space.Query<BkItem>().OnlyDeleted().ExecuteDelete(purge: true));
        Assert.Equal(1, space.Query<BkItem>().IncludeDeleted().Count());
        Assert.Equal([3], space.Query<BkTag>().Include(x => x.Items).Single().Items.Select(x => x.Id).ToArray());
    }

    [ConformanceFact]
    public void PurgeNeedsOnlyDeletedAndASoftDeleteClass()
    {
        using var factory = Factory();
        SeedItems(factory, 2);
        using var space = factory.CreateObjectSpace();

        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<BkItem>().ExecuteDelete(purge: true));
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<BkRaw>().ExecuteDelete(purge: true));
        Assert.Equal(2, space.Query<BkItem>().Count()); // nothing ran
    }

    [ConformanceFact]
    public void APurgeOfAReferencedRowFailsAndNothingIsDeleted()
    {
        using var factory = Factory();
        using (var seed = factory.CreateObjectSpace())
        {
            var kept = seed.CreateObject<BaNote>(1);
            kept.Text = "referenced";
            seed.CreateObject<BaNote>(2).Text = "free";
            seed.CreateObject<BaRef>(1).Note = kept;
            seed.CommitChanges();
        }
        using var space = factory.CreateObjectSpace();
        Assert.Equal(2, space.Query<BaNote>().ExecuteDelete()); // soft: the row stays, so no foreign key complains

        Assert.Throws<SpoForeignKeyViolationException>(() => space.Query<BaNote>().OnlyDeleted().ExecuteDelete(purge: true));
        Assert.Equal(2, space.Query<BaNote>().OnlyDeleted().Count()); // the whole call rolled back: the free row is still there too
    }
}
