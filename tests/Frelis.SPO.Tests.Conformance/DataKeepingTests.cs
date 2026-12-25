using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Data that could be lost, shared or written over where features meet: files under a nested ObjectSpace, and the numbers and tracked
/// objects a bulk statement has outrun.
/// </summary>
public abstract class DataKeepingTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Files()
    {
        var model = new SpoModelBuilder().AddModule<FoModule>().UseFileStorage<FsStores>().Build(NewProvider());
        using (var connection = OpenConnection())
            connection.EnsureSchema(model.Schema, Frelis.SPO.Abstractions.Schema.SpoSchemaMode.CreateOrCheck);
        return model;
    }

    private static SpoImage NewImage(ISpoObjectSpace space, string name)
    {
        var file = space.CreateObject<SpoImage>();
        (file.FileName, file.MimeType) = (name, "image/png");
        file.SpoSetContent(name.Length, SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name)), "Database");
        return file;
    }

    private (Guid A, Guid B) TwoCards(SpoModel model)
    {
        using var space = Open(model);
        var a = space.CreateObject<FoCard>();
        (a.Name, a.Photo) = ("a", NewImage(space, "a.png"));
        var b = space.CreateObject<FoCard>();
        (b.Name, b.Photo) = ("b", NewImage(space, "b.png"));
        space.CommitChanges();
        return (a.Id, b.Id);
    }

    private string[] Images(SpoModel model)
    {
        using var space = Open(model);
        return [.. space.Query<SpoImage>().IncludeDeleted().ToList().Select(f => f.FileName + (f.IsDeleted ? " deleted" : "")).Order(StringComparer.Ordinal)];
    }

    private static FoCard Card(ISpoObjectSpace space, Guid id) => space.Query<FoCard>().IncludeDeleted().Single(c => c.Id == id);

    [ConformanceFact]
    public void AFileClearedInAChildIsDeletedByTheRootCommitAndNotBefore()
    {
        var model = Files();
        var (a, _) = TwoCards(model);
        using var space = Open(model);
        var card = Card(space, a);
        using (var child = space.CreateNestedObjectSpace())
        {
            var copy = child.GetObject(card);
            Assert.NotNull(copy.Photo);
            copy.Photo = null;
            child.CommitChanges();
        }

        Assert.Equal(["a.png", "b.png"], Images(model));
        space.CommitChanges();
        Assert.Equal(["a.png deleted", "b.png"], Images(model));
    }

    [ConformanceFact]
    public void AnOwnerDeletedAndRestoredThroughChildrenTakesItsFileAlong()
    {
        var model = Files();
        var (a, _) = TwoCards(model);
        using var space = Open(model);
        using (var child = space.CreateNestedObjectSpace())
        {
            child.Delete(Card(child, a));
            child.CommitChanges();
        }
        space.CommitChanges();
        Assert.Equal(["a.png deleted", "b.png"], Images(model));

        using var next = Open(model);
        var deleted = Card(next, a);
        using (var child = next.CreateNestedObjectSpace())
        {
            child.Restore(child.GetObject(deleted));
            child.CommitChanges();
        }
        next.CommitChanges();
        Assert.Equal(["a.png", "b.png"], Images(model));
    }

    [ConformanceFact]
    public void AChildCannotGiveAnotherObjectsFileToASecondOwner()
    {
        var model = Files();
        var (a, b) = TwoCards(model);
        using var space = Open(model);
        using (var child = space.CreateNestedObjectSpace())
        {
            Card(child, a).Photo = Card(child, b).Photo;
            child.CommitChanges();
        }

        Assert.Equal(SpoObjectSpaceException.FileAlreadyOwned, Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges()).Code);
        Assert.Equal(["a.png", "b.png"], Images(model));
        using var read = Open(model);
        Assert.Equal(("a.png", "b.png"), (Card(read, a).Photo!.FileName, Card(read, b).Photo!.FileName));
    }

    [ConformanceFact]
    public void CloningAFileOwnerInAChildIsRefusedAndLeavesNothingNew()
    {
        var model = Files();
        var (a, _) = TwoCards(model);
        using var space = Open(model);
        using var child = space.CreateNestedObjectSpace();
        var copy = Card(child, a);

        Assert.Equal("SPO1300", Assert.Throws<SpoObjectSpaceException>(() => child.Clone(copy)).Code);

        Assert.Empty(child.ModifiedObjects);
        child.CommitChanges();
        Assert.Empty(space.ModifiedObjects);
        space.CommitChanges();
        Assert.Equal(["a.png", "b.png"], Images(model));
    }

    private SpoModel Numbered() => new SpoModelBuilder().AddModule<SequenceModule>().Build(NewProvider());

    private static SqInvoice Invoice(ISpoObjectSpace space, string device = "A")
    {
        var invoice = space.CreateObject<SqInvoice>();
        (invoice.DeviceCode, invoice.Year) = (device, 2026);
        return invoice;
    }

    [ConformanceFact]
    public void RowsDeletedByABulkCallKeepTheirNumbersAndTheSeriesGoesOn()
    {
        var model = Numbered();
        using var space = Open(model);
        Invoice(space);
        Invoice(space);
        space.CommitChanges();

        Assert.Equal(2, space.Query<SqInvoice>().ExecuteDelete());
        using var next = Open(model);
        var third = Invoice(next);
        next.CommitChanges();

        Assert.Equal((3L, 3), (third.Number, third.Ticket));
        Assert.Equal([1L, 2L, 3L], next.Query<SqInvoice>().IncludeDeleted().OrderBy(i => i.Number).Select(i => i.Number).ToList());
        Assert.False(next.CheckNumbers<SqInvoice>(i => i.Number).HasCountersBehind);
    }

    [ConformanceFact]
    public void AStaleObjectCannotBringBackARowABulkCallDeleted()
    {
        var model = new SpoModelBuilder().AddModule<BulkStatementModule>().Build(NewProvider());
        using var space = Open(model);
        var item = space.CreateObject<BkItem>(1);
        item.Name = "stored";
        space.CommitChanges();
        using (var other = Open(model))
            Assert.Equal(1, other.Query<BkItem>().ExecuteDelete());

        item.Name = "late";

        Assert.Throws<SpoConcurrencyException>(() => space.CommitChanges());
        using var read = Open(model);
        Assert.Equal(0, read.Query<BkItem>().Count());
        Assert.Equal("stored", read.Query<BkItem>().IncludeDeleted().Single().Name);
    }

    [ConformanceFact]
    public void AChildOfAnObjectABulkCallChangedCannotOverwriteTheRow()
    {
        var model = new SpoModelBuilder().AddModule<BulkStatementModule>().Build(NewProvider());
        using var space = Open(model);
        var item = space.CreateObject<BkItem>(1);
        (item.Name, item.Amount) = ("stored", 10);
        space.CommitChanges();
        using (var other = Open(model))
            Assert.Equal(1, other.Query<BkItem>().ExecuteUpdate(s => s.Set(x => x.Amount, 99)));

        using (var child = space.CreateNestedObjectSpace())
        {
            child.GetObject(item).Amount = 11;
            child.CommitChanges();
        }

        Assert.Throws<SpoConcurrencyException>(() => space.CommitChanges());
        using var read = Open(model);
        Assert.Equal(99, read.Query<BkItem>().Single().Amount);
    }
}
