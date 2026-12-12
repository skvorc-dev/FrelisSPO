using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>An application class with two file properties and a collection of attachments.</summary>
[SpoEntity("2b7d5a10-4c8e-4f31-9a6b-1d0e7c5f9a01")]
public partial class FoCard : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => GetPropertyValue(nameof(Name), ref field); set => SetPropertyValue(nameof(Name), ref field, value); } = null!;

    [SpoField(2), SpoAssociation("FoCard-Photo")] public partial SpoImage? Photo { get; set; }

    [SpoField(3), SpoAssociation("FoCard-Cover")] public partial SpoImage? Cover { get; set; }

    [SpoAssociation("FoAttachment-Card"), SpoAggregated] public partial SpoCollection<FoAttachment> Attachments { get; }
}

[SpoMapInheritance(SpoInheritance.ParentTable)]
[SpoEntity("2b7d5a10-4c8e-4f31-9a6b-1d0e7c5f9a02")]
public partial class FoAttachment : SpoFile
{
    [SpoField(1000), SpoAssociation("FoAttachment-Card")] public partial FoCard? Card { get; set; }

    public void ForgeDetectedType(string? type) => DetectedType = type;
}

[SpoDatabaseKey]
[SpoEntity("2b7d5a10-4c8e-4f31-9a6b-1d0e7c5f9a03")]
public partial class FoNumbered : SPOObject<int>
{
    [SpoField(1), SpoAssociation("FoNumbered-Photo")] public partial SpoImage? Photo { get; set; }
}

public sealed class FoNumberedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FoNumbered.SpoMetadata];
}

public sealed class FoModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FoCard.SpoMetadata, FoAttachment.SpoMetadata];
}

/// <summary>
/// Card P1.F5d.1b (D-90): a file belongs to one object's property. It is replaced, cleared, deleted, restored and purged with that
/// owner, in both soft-delete modes of the file type. Content comes with later cards, so a test sets what describes it as FrankenSPO will.
/// </summary>
public abstract class FileOwnershipTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model(bool softFiles = true)
    {
        var model = new SpoModelBuilder().AddModule<FoModule>()
            .UseFileStorage<FsStores>(f => f.SoftDelete<SpoImage>(softFiles).SoftDelete<SpoFile>(softFiles))
            .Build(NewProvider());
        using (var connection = OpenConnection())
            connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
        return model;
    }

    private static T NewFile<T>(ISpoObjectSpace space, string name) where T : SpoFileBase
    {
        var file = space.CreateObject<T>();
        (file.FileName, file.MimeType) = (name, "image/png");
        file.SpoSetContent(name.Length, SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name)), "Database");
        return file;
    }

    [ConformanceFact]
    public void CloningTheOwnerKeepsItsAttachmentsWithIt()
    {
        var model = Model();
        using var space = Open(model);
        var card = space.CreateObject<FoCard>();
        card.Name = "card";
        var attachment = NewFile<FoAttachment>(space, "attachment");
        card.Attachments.Add(attachment);
        var copy = space.Clone(card);
        Assert.Equal(card.Name, copy.Name);
        Assert.Empty(copy.Attachments);
        Assert.Same(attachment, Assert.Single(card.Attachments));
    }

    private (Guid Card, Guid Photo) Seed(SpoModel model)
    {
        using var space = Open(model);
        var card = space.CreateObject<FoCard>();
        (card.Name, card.Photo) = ("card", NewFile<SpoImage>(space, "old"));
        space.CommitChanges();
        return (card.Id, card.Photo!.Id);
    }

    // Every image row by name, with whether it is soft-deleted.
    private string[] Images(SpoModel model, bool softFiles)
    {
        using var space = Open(model);
        var query = softFiles ? space.Query<SpoImage>().IncludeDeleted() : space.Query<SpoImage>();
        return [.. query.ToList().Select(f => f.FileName + (softFiles && f.IsDeleted ? " deleted" : "")).Order(StringComparer.Ordinal)];
    }

    private static FoCard Card(ISpoObjectSpace space, Guid id) => space.Query<FoCard>().IncludeDeleted().Single(c => c.Id == id);

    [ConformanceFact]
    public void AnOwnerWhoseKeyTheDatabaseGeneratesIsRefusedWithTheModel() =>
        Assert.Equal(SpoModelException.FileOwnerDatabaseKey,
            Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<FoNumberedModule>().UseFileStorage<FsStores>().Define()).Code);

    [ConformanceFact]
    public void ACommitStampsTheOwnerIntoANewFile()
    {
        var model = Model();
        var (card, photo) = Seed(model);

        using var space = Open(model);
        var file = space.GetObjectByKey<SpoImage>(photo)!;

        Assert.Equal((FoCard.SpoMetadata.Id.Value, card.ToString("D"), 2), (file.OwnerType, file.OwnerId, file.OwnerField));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReplacingAFileDeletesTheOldOneAndTheNewOneGetsTheOwner(bool softFiles)
    {
        var model = Model(softFiles);
        var (card, _) = Seed(model);
        Guid added;
        using (var space = Open(model))
        {
            var loaded = Card(space, card);
            loaded.Photo = NewFile<SpoImage>(space, "new");
            space.CommitChanges();
            added = loaded.Photo!.Id;
            Assert.Equal(2, loaded.Photo.OwnerField);
        }

        Assert.Equal(softFiles ? ["new", "old deleted"] : ["new"], Images(model, softFiles));
        using var read = Open(model);
        var file = read.GetObjectByKey<SpoImage>(added)!;
        Assert.Equal((card.ToString("D"), 2), (file.OwnerId, file.OwnerField));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClearingAFileDeletesIt(bool softFiles)
    {
        var model = Model(softFiles);
        var (card, _) = Seed(model);
        using (var space = Open(model))
        {
            var loaded = Card(space, card);
            _ = loaded.Photo;
            loaded.Photo = null;
            space.CommitChanges();
        }

        Assert.Equal(softFiles ? ["old deleted"] : [], Images(model, softFiles));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeletingAndRestoringTheOwnerTakesItsFileAlong(bool softFiles)
    {
        var model = Model(softFiles);
        var (card, _) = Seed(model);
        using (var space = Open(model))
        {
            space.Delete(Card(space, card));
            space.CommitChanges();
        }

        // Without soft delete the file stays, still owned and readable.
        Assert.Equal([softFiles ? "old deleted" : "old"], Images(model, softFiles));

        using (var space = Open(model))
        {
            space.Restore(Card(space, card));
            space.CommitChanges();
        }
        Assert.Equal(["old"], Images(model, softFiles));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void PurgingTheOwnerRemovesItsFile(bool softFiles)
    {
        var model = Model(softFiles);
        var (card, _) = Seed(model);
        using (var space = Open(model))
        {
            space.Delete(Card(space, card));
            space.CommitChanges();
        }
        using (var space = Open(model))
        {
            space.Purge(Card(space, card));
            space.CommitChanges();
        }

        Assert.Empty(Images(model, softFiles));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnOwnedFileGivenToAnotherPropertyIsRefused(bool sameCommit)
    {
        var model = Model();
        var (card, photo) = Seed(model);
        using (var space = Open(model))
        {
            if (sameCommit)
            {
                var other = space.CreateObject<FoCard>();
                var shared = NewFile<SpoImage>(space, "shared");
                (other.Name, other.Photo, other.Cover) = ("other", shared, shared);
            }
            else
                Card(space, card).Cover = space.GetObjectByKey<SpoImage>(photo);

            var error = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());

            Assert.Equal(SpoObjectSpaceException.FileAlreadyOwned, error.Code);
        }
        Assert.Equal(["old"], Images(model, softFiles: true));
    }

    [ConformanceFact]
    public void ASecondObjectSpaceCannotGiveTheSamePropertyASecondFile()
    {
        var model = Model();
        Guid card;
        using (var space = Open(model))
        {
            var created = space.CreateObject<FoCard>();
            created.Name = "empty";
            space.CommitChanges();
            card = created.Id;
        }
        using var first = Open(model);
        using var second = Open(model);
        Card(first, card).Photo = NewFile<SpoImage>(first, "first");
        Card(second, card).Photo = NewFile<SpoImage>(second, "second");
        first.CommitChanges();

        Assert.Throws<SpoUniqueViolationException>(() => second.CommitChanges());

        Assert.Equal(["first"], Images(model, softFiles: true));
    }

    [ConformanceFact]
    public void ANewFileThatNothingOwnsFailsTheCommitAndNothingIsWritten()
    {
        var model = Model();
        using var space = Open(model);
        space.CreateObject<FoCard>().Name = "not written";
        var orphan = NewFile<SpoImage>(space, "orphan");

        var error = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());

        Assert.Equal(SpoObjectSpaceException.FileWithoutOwner, error.Code);
        Assert.Equal(orphan.Id, error.Key!.ValueAt(0));
        using var read = Open(model);
        Assert.Empty(read.Query<FoCard>().ToList());
        Assert.Empty(Images(model, softFiles: true));
    }

    [ConformanceFact]
    public void AFailedCommitCanBeRepeatedAfterItsCauseIsGone()
    {
        var model = Model();
        var (card, _) = Seed(model);
        using var space = Open(model);
        Card(space, card).Photo = NewFile<SpoImage>(space, "new");
        var orphan = NewFile<SpoImage>(space, "orphan");
        Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());

        space.Delete(orphan);
        space.CommitChanges();

        Assert.Equal(["new", "old deleted"], Images(model, softFiles: true));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void RollbackAfterAReplaceRestoresTheOldFile(bool afterAFailedCommit)
    {
        var model = Model();
        var (card, photo) = Seed(model);
        using var space = Open(model);
        var loaded = Card(space, card);
        _ = loaded.Photo;
        loaded.Photo = NewFile<SpoImage>(space, "new");
        if (afterAFailedCommit)
        {
            NewFile<SpoImage>(space, "orphan");
            Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());
        }

        space.Rollback();
        space.CommitChanges();

        Assert.Equal(photo, loaded.Photo!.Id);
        Assert.Equal(["old"], Images(model, softFiles: true));
    }

    [ConformanceFact]
    public void AReferenceSetBackAfterAFailedCommitKeepsTheFile()
    {
        var model = Model();
        var (card, photo) = Seed(model);
        using var space = Open(model);
        var loaded = Card(space, card);
        var old = loaded.Photo;
        loaded.Photo = null;
        var orphan = NewFile<SpoImage>(space, "orphan");
        Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());

        space.Delete(orphan);
        loaded.Photo = old;
        space.CommitChanges();

        Assert.Equal(photo, loaded.Photo!.Id);
        Assert.Equal(["old"], Images(model, softFiles: true));
    }

    [ConformanceFact]
    public void SeveralAttachmentsBelongToTheirObjectAndGoWithIt()
    {
        var model = Model();
        Guid card;
        using (var space = Open(model))
        {
            var created = space.CreateObject<FoCard>();
            created.Name = "with attachments";
            foreach (var name in new[] { "a", "b" })
                created.Attachments.Add(NewFile<FoAttachment>(space, name));
            space.CommitChanges();
            card = created.Id;
        }
        using (var space = Open(model))
        {
            var loaded = Card(space, card);
            Assert.Equal(["a", "b"], loaded.Attachments.Select(static a => a.FileName).Order(StringComparer.Ordinal));
            space.Delete(loaded);
            space.CommitChanges();
        }

        using var read = Open(model);
        Assert.Empty(read.Query<FoAttachment>().ToList());
        Assert.Equal(2, read.Query<FoAttachment>().IncludeDeleted().ToList().Count);
    }

    [ConformanceFact]
    public void AnAttachmentCannotMoveToAnotherObject()
    {
        var model = Model();
        using var space = Open(model);
        var one = space.CreateObject<FoCard>();
        var two = space.CreateObject<FoCard>();
        (one.Name, two.Name) = ("one", "two");
        var attachment = NewFile<FoAttachment>(space, "a");
        attachment.Card = one;
        space.CommitChanges();

        attachment.Card = two;
        var error = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());

        Assert.Equal(SpoObjectSpaceException.FileAlreadyOwned, error.Code);
    }
}
