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

[SpoEntity("80fa660f-6f10-4661-a19c-4a235cb893f9")]
public partial class SdAuthor : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("4e377102-8577-4c2f-9b91-e8af107fc848")]
public partial class SdTag : SPOBaseObject
{
    [SpoAssociation("SdDoc-Tags")] public partial SpoCollection<SdDoc> Docs { get; }
}

[SpoEntity("6f16ffba-46b5-4b52-b123-9eea7c693ccb")]
public partial class SdCover : SPOBaseObject
{
    [SpoAssociation("SdDoc-Cover")] public partial SpoCollection<SdDoc> Docs { get; }
}

[SpoEntity("c469a34d-2c1f-4385-972d-b90340941e61")]
public partial class SdPart : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SdPart-Doc")] public partial SdDoc? Doc { get; set; }
}

[SpoEntity("85534cf3-c6ac-43c1-94e4-537d5a3925e8")]
public partial class SdDoc : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SdDoc-Author")] public partial SdAuthor? Author { get; set; }
    [SpoField(2), SpoAssociation("SdDoc-Cover"), SpoAggregated] public partial SdCover? Cover { get; set; }
    [SpoAssociation("SdPart-Doc"), SpoAggregated] public partial SpoCollection<SdPart> Parts { get; }
    [SpoAssociation("SdDoc-Tags")] public partial SpoCollection<SdTag> Tags { get; }
}

public sealed class SdModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [SdAuthor.SpoMetadata, SdTag.SpoMetadata, SdCover.SpoMetadata, SdPart.SpoMetadata, SdDoc.SpoMetadata];
}

/// <summary><c>GetObject</c>, <c>Clone</c> and the links from them when the target is soft-deleted (D-83, D-118).</summary>
public abstract class SoftDeletedTargetTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed record Seed(Guid Doc, Guid Author, Guid Tag, Guid Part, Guid Cover);

    private (SpoModel Model, Seed Seed) Seeded()
    {
        var model = new SpoModelBuilder().AddModule<SdModule>().Build(NewProvider());
        using var space = Open(model);
        var doc = space.CreateObject<SdDoc>();
        doc.Author = space.CreateObject<SdAuthor>();
        doc.Cover = space.CreateObject<SdCover>();
        var part = space.CreateObject<SdPart>();
        doc.Parts.Add(part);
        var tag = space.CreateObject<SdTag>();
        doc.Tags.Add(tag);
        space.CommitChanges();
        return (model, new(doc.Id, doc.Author.Id, tag.Id, part.Id, doc.Cover.Id));
    }

    private void Delete<T>(SpoModel model, Guid id) where T : SPOLiteObject<Guid>
    {
        using var space = Open(model);
        space.Delete(space.GetObjectByKey<T>(id)!);
        space.CommitChanges();
    }

    private static string Code(Action call) => Assert.Throws<SpoObjectSpaceException>(call).Code;

    [ConformanceFact]
    public void GetObjectOfASoftDeletedRowFromAnotherObjectSpaceIsAMissingRow()
    {
        var (model, seed) = Seeded();
        using var other = Open(model);
        var held = other.GetObjectByKey<SdAuthor>(seed.Author)!;
        var readOnly = other.Query<SdAuthor>().ReadOnly().Single();
        Delete<SdAuthor>(model, seed.Author);
        using var space = Open(model);

        Assert.Equal("SPO1021", Code(() => space.GetObject(held)));
        Assert.Equal("SPO1021", Code(() => space.GetObject(readOnly)));
        Assert.Null(space.GetObjectByKey<SdAuthor>(seed.Author));
    }

    [ConformanceFact]
    public void ATargetTheObjectSpaceAlreadyTracksIsReturnedAlsoWhenItIsSoftDeleted()
    {
        var (model, seed) = Seeded();
        using var other = Open(model);
        var held = other.GetObjectByKey<SdAuthor>(seed.Author)!;
        Delete<SdAuthor>(model, seed.Author);
        using var space = Open(model);
        var target = space.GetObjectByKey<SdDoc>(seed.Doc)!.Author!; // a reference loads a soft-deleted target

        Assert.True(target.IsDeleted);
        Assert.Same(target, space.GetObject(target));
        Assert.Same(target, space.GetObject(held));
        Assert.Same(target, space.GetObjectByKey<SdAuthor>(seed.Author));
    }

    [ConformanceFact]
    public void ADeletedAndCommittedObjectLeavesItsObjectSpace()
    {
        var (model, seed) = Seeded();
        using var space = Open(model);
        var author = space.GetObjectByKey<SdAuthor>(seed.Author)!;
        space.Delete(author);
        space.CommitChanges();

        Assert.Equal("SPO1021", Code(() => space.GetObject(author)));
        Assert.Null(space.GetObjectByKey<SdAuthor>(seed.Author));
    }

    [ConformanceFact]
    public void ACopyKeepsAReferenceToASoftDeletedTarget()
    {
        var (model, seed) = Seeded();
        Delete<SdAuthor>(model, seed.Author);
        using var space = Open(model);

        var copy = space.Clone(space.GetObjectByKey<SdDoc>(seed.Doc)!);
        Assert.Equal(seed.Author, copy.Author!.Id);
        space.CommitChanges();

        using var check = Open(model);
        Assert.Equal(seed.Author, check.GetObjectByKey<SdDoc>(copy.Id)!.Author!.Id);
    }

    [ConformanceFact]
    public void ACopyLeavesOutASoftDeletedOwnedChildAndLinkAndARestoreDoesNotAddThem()
    {
        var (model, seed) = Seeded();
        Delete<SdTag>(model, seed.Tag);
        Delete<SdPart>(model, seed.Part);
        Guid copy;
        using (var space = Open(model))
        {
            var made = space.Clone(space.GetObjectByKey<SdDoc>(seed.Doc)!);
            copy = made.Id;
            space.CommitChanges();
        }
        using (var space = Open(model))
        {
            space.Restore(space.Query<SdTag>().IncludeDeleted().Single());
            space.Restore(space.Query<SdPart>().IncludeDeleted().Single());
            space.CommitChanges();
        }

        using var check = Open(model);
        var source = check.GetObjectByKey<SdDoc>(seed.Doc)!;
        var clone = check.GetObjectByKey<SdDoc>(copy)!;
        Assert.Single(source.Tags);
        Assert.Single(source.Parts);
        Assert.Empty(clone.Tags);
        Assert.Empty(clone.Parts);
    }

    [ConformanceFact]
    public void ASoftDeletedTargetOfAnOwnedReferenceRefusesTheCopyAndNothingIsCreated()
    {
        var (model, seed) = Seeded();
        Delete<SdCover>(model, seed.Cover);
        using var space = Open(model);
        var doc = space.GetObjectByKey<SdDoc>(seed.Doc)!;

        Assert.Equal(SpoObjectSpaceException.CloneSourceRefused, Code(() => space.Clone(doc)));
        Assert.False(space.IsModified);
    }

    [ConformanceTheory]
    [InlineData("rollback")]
    [InlineData("discard")]
    [InlineData("restore")]
    public void AChildReferenceRecoversWhenTheParentClearsTheDeleteMark(string action)
    {
        var (model, seed) = Seeded();
        if (action == "restore")
            Delete<SdAuthor>(model, seed.Author);
        using var root = Open(model);
        var author = root.Query<SdAuthor>().IncludeDeleted().Single(a => a.Id == seed.Author);
        root.Delete(author);
        using var child = root.CreateNestedObjectSpace();
        var doc = child.GetObjectByKey<SdDoc>(seed.Doc)!;
        Assert.Null(doc.Author);

        switch (action)
        {
            case "rollback":
                root.Rollback();
                break;
            case "discard":
                root.Discard(author);
                break;
            default:
                root.Restore(author);
                break;
        }

        Assert.Equal(seed.Author, doc.Author?.Id);
        Assert.NotSame(author, doc.Author);
        Assert.False(child.IsModified);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReloadNotificationSeesTheRecoveredReference(bool nested)
    {
        var (model, seed) = Seeded();
        using var root = Open(model);
        _ = root.GetObjectByKey<SdAuthor>(seed.Author);
        using var child = nested ? root.CreateNestedObjectSpace() : null;
        var space = child ?? root;
        var author = space.GetObjectByKey<SdAuthor>(seed.Author)!;
        space.Delete(author);
        var doc = space.GetObjectByKey<SdDoc>(seed.Doc)!;
        Assert.Null(doc.Author);

        SdAuthor? atReloaded = null;
        SdAuthor? atPropertyChanged = null;
        space.ObjectReloaded += (_, _) =>
        {
            _ = space.IsModified;
            atReloaded = doc.Author;
        };
        author.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == string.Empty)
                atPropertyChanged = doc.Author;
        };
        space.ReloadObject(author);

        Assert.Same(author, atReloaded);
        Assert.Same(author, atPropertyChanged);
        Assert.Same(author, doc.Author);
    }

    [ConformanceFact]
    public void AChildDoesNotGetAnObjectTheParentMarkedForDelete()
    {
        var (model, seed) = Seeded();
        using var root = Open(model);
        var author = root.GetObjectByKey<SdAuthor>(seed.Author)!;
        root.Delete(author);
        using var child = root.CreateNestedObjectSpace();

        Assert.Equal("SPO1021", Code(() => child.GetObject(author)));
        Assert.Null(child.GetObjectByKey<SdAuthor>(seed.Author));
    }
}
