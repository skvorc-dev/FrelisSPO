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

[SpoEntity("0195f0a2-0000-7000-8000-000000000321")]
public partial class CloneDocument : SPOBaseObject
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2)] public byte[]? Data { get => field; set => SetPropertyValue(nameof(Data), ref field, value); }
    [SpoField(3), SpoNotCloned] public string DraftLabel { get => field; set => SetPropertyValue(nameof(DraftLabel), ref field, value); } = "";
    [SpoField(4), SpoAssociation("CloneDocument-Category")] public partial CloneCategory? Category { get; set; }
    [SpoAssociation("CloneDocument-Tag")] public partial SpoCollection<CloneTag> Tags { get; }

    protected override void AfterConstruction() => DraftLabel = "new draft";
}

[SpoEntity("0195f0a2-0000-7000-8000-000000000324"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class CloneDetailedDocument : CloneDocument
{
    [SpoField(5)] public int Pages { get => field; set => SetPropertyValue(nameof(Pages), ref field, value); }
}

[SpoEntity("0195f0a2-0000-7000-8000-000000000322")]
public partial class CloneCategory : SPOBaseObject
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoAssociation("CloneDocument-Category")] public partial SpoCollection<CloneDocument> Documents { get; }
}

[SpoEntity("0195f0a2-0000-7000-8000-000000000323")]
public partial class CloneTag : SPOBaseObject
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoAssociation("CloneDocument-Tag")] public partial SpoCollection<CloneDocument> Documents { get; }
}

[SpoEntity("0195f0a2-0000-7000-8000-000000000325")]
public partial class CloneKeyRoot : SPOLiteObject<string>
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoAssociation("CloneKeyRoot-Child"), SpoAggregated] public partial SpoCollection<CloneKeyChild> Children { get; }
    [SpoAssociation("CloneKeyRoot-Note"), SpoAggregated] public partial SpoCollection<CloneKeyNote> Notes { get; }
}

[SpoEntity("0195f0a2-0000-7000-8000-000000000326")]
public partial class CloneKeyChild : SPOLiteObject<string>
{
    [SpoField(1), SpoAssociation("CloneKeyRoot-Child")] public partial CloneKeyRoot Root { get; set; }
}

[SpoEntity("0195f0a2-0000-7000-8000-000000000327")]
public partial class CloneKeyNote : SPOBaseObject
{
    [SpoField(1), SpoAssociation("CloneKeyRoot-Note")] public partial CloneKeyRoot Root { get; set; }
}

public sealed class CloneTestModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        CloneDocument.SpoMetadata, CloneDetailedDocument.SpoMetadata, CloneCategory.SpoMetadata, CloneTag.SpoMetadata,
        CloneKeyRoot.SpoMetadata, CloneKeyChild.SpoMetadata, CloneKeyNote.SpoMetadata,
    ];
}

public abstract class CloneTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    [ConformanceFact]
    public async Task ValuesAreCopiedAndReferencesAndLinksKeepTheirTargets()
    {
        var model = new SpoModelBuilder().AddModule<CloneTestModule>().UseExplicitLoading().Build(NewProvider());
        Guid sourceId;
        using (var seed = Open(model))
        {
            var category = seed.CreateObject<CloneCategory>();
            category.Title = "category";
            var tag = seed.CreateObject<CloneTag>();
            tag.Title = "tag";
            var source = seed.CreateObject<CloneDetailedDocument>();
            source.Title = "Original";
            source.Pages = 27;
            source.Data = [1, 2, 3];
            source.DraftLabel = "old draft";
            source.Category = category;
            source.Tags.Add(tag);
            seed.CommitChanges();
            sourceId = source.Id;
        }

        using var space = Open(model);
        CloneDocument original = Assert.IsType<CloneDetailedDocument>(space.GetObjectByKey<CloneDocument>(sourceId));
        var copy = await space.CloneAsync(original);
        Assert.NotEqual(original.Id, copy.Id);
        Assert.Equal(original.Title, copy.Title);
        Assert.Equal(27, Assert.IsType<CloneDetailedDocument>(copy).Pages);
        Assert.Equal(original.Data, copy.Data);
        Assert.NotSame(original.Data, copy.Data);
        Assert.Equal("new draft", copy.DraftLabel);
        Assert.True(space.IsNewObject(copy));
        Assert.False(copy.IsDeleted);
        Assert.Equal(default, copy.CreatedAt);
        Assert.Single(space.Query<CloneDocument>());
        await space.LoadAsync(original, item => item.Category);
        await space.LoadAsync(copy, item => item.Category);
        Assert.Same(original.Category, copy.Category);
        Assert.Same(Assert.Single(original.Tags), Assert.Single(copy.Tags));
        await space.CommitChangesAsync();
        Assert.Equal(2, space.Query<CloneDocument>().Count());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KeyFactoryRunsRootFirstAndSkipsGeneratedKeys(bool includeGuidChild)
    {
        var model = new SpoModelBuilder().AddModule<CloneTestModule>().UseExplicitLoading().Build(NewProvider());
        using (var seed = Open(model))
        {
            var root = seed.CreateObject<CloneKeyRoot>("original");
            root.Title = "Order";
            seed.CreateObject<CloneKeyChild>("first").Root = root;
            seed.CreateObject<CloneKeyChild>("second").Root = root;
            if (includeGuidChild)
                seed.CreateObject<CloneKeyNote>().Root = root;
            seed.CommitChanges();
        }

        using var space = Open(model);
        var rootSource = Assert.IsType<CloneKeyRoot>(space.GetObjectByKey<CloneKeyRoot>("original"));
        var calls = new List<object>();
        var copiedRootKey = "";
        var copy = await space.CloneAsync(rootSource, new SpoCloneOptions
        {
            KeyFactory = source =>
            {
                calls.Add(source);
                return source switch
                {
                    CloneKeyRoot => copiedRootKey = "copy",
                    CloneKeyChild child => copiedRootKey + "-" + child.Id,
                    _ => throw new InvalidOperationException("The factory received a generated-key object."),
                };
            },
        });

        Assert.Equal(3, calls.Count);
        Assert.Same(rootSource, calls[0]);
        Assert.Equal(rootSource.Children.ToArray(), calls.Skip(1).Cast<CloneKeyChild>().ToArray());
        Assert.Equal("copy", copy.Id);
        Assert.Equal("Order", copy.Title);
        Assert.Equal(["copy-first", "copy-second"], copy.Children.Select(child => child.Id).Order(StringComparer.Ordinal));
        Assert.All(copy.Children, child => Assert.Same(copy, child.Root));
        if (includeGuidChild)
        {
            var note = Assert.Single(copy.Notes);
            Assert.NotEqual(Assert.Single(rootSource.Notes).Id, note.Id);
            Assert.Same(copy, note.Root);
        }
        await space.CommitChangesAsync();
        Assert.Same(copy, await space.GetObjectByKeyAsync<CloneKeyRoot>("copy"));
    }

    [ConformanceTheory]
    [InlineData("missing")]
    [InlineData("null-result")]
    [InlineData("wrong-type")]
    public async Task InvalidFactoryKeysRefuseTheWholeGraphBeforeConstruction(string caseName)
    {
        var model = new SpoModelBuilder().AddModule<CloneTestModule>().Build(NewProvider());
        using var space = Open(model);
        var root = space.CreateObject<CloneKeyRoot>("original");
        space.CreateObject<CloneKeyChild>("first").Root = root;
        space.CommitChanges();
        var created = 0;
        space.ObjectsChanged += (_, args) =>
        {
            if (args.Kind == SpoObjectsChangeKind.Created)
                created += args.Objects.Count;
        };

        var options = caseName switch
        {
            "missing" => new SpoCloneOptions(),
            "null-result" => new SpoCloneOptions { KeyFactory = source => source is CloneKeyRoot ? "copy" : null! },
            _ => new SpoCloneOptions { KeyFactory = source => source is CloneKeyRoot ? "copy" : 47 },
        };
        var error = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CloneAsync(root, options));
        Assert.Equal(SpoObjectSpaceException.CloneKeyRequired, error.Code);
        Assert.Contains(nameof(SpoCloneOptions.KeyFactory), error.Message, StringComparison.Ordinal);
        Assert.Contains(caseName == "missing" ? nameof(CloneKeyRoot) : nameof(CloneKeyChild), error.Message, StringComparison.Ordinal);
        Assert.Equal(0, created);
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public void ATrackedKeyCollisionIsReportedAtCommitAndCanBeCorrected()
    {
        var model = new SpoModelBuilder().AddModule<CloneTestModule>().Build(NewProvider());
        using var space = Open(model);
        var original = space.CreateObject<CloneKeyRoot>("original");
        space.CommitChanges();

        var copy = space.Clone(original, new SpoCloneOptions { KeyFactory = _ => original.Id });
        Assert.True(space.IsNewObject(copy));
        Assert.Same(copy, space.GetObject(copy));
        Assert.Same(original, space.GetObjectByKey<CloneKeyRoot>(original.Id));
        Assert.Throws<ArgumentException>(() => space.CommitChanges());
        Assert.True(space.IsNewObject(copy));

        copy.Id = "corrected";
        space.CommitChanges();
        Assert.Equal(2, space.Query<CloneKeyRoot>().Count());
    }

    [ConformanceFact]
    public void CloningLoadsAndCopiesThreeLevelsOfOwnedObjects()
    {
        var model = new SpoModelBuilder().AddModule<AggregatedModule>().UseExplicitLoading().Build(NewProvider());
        Guid sourceId;
        using (var seed = Open(model))
        {
            var invoice = seed.CreateObject<AgInvoice>();
            invoice.Number = 101;
            invoice.Address = seed.CreateObject<AgAddress>();
            invoice.Address.City = "Zagreb";
            var line = invoice.Lines.AddNew();
            line.Number = 102;
            line.Parts.AddNew().Number = 103;
            seed.CommitChanges();
            sourceId = invoice.Id;
        }

        using var space = Open(model);
        var original = Assert.IsType<AgInvoice>(space.GetObjectByKey<AgInvoice>(sourceId));
        var copy = space.Clone(original);
        Assert.NotEqual(original.Id, copy.Id);
        Assert.Equal(101, copy.Number);
        var originalLine = Assert.Single(original.Lines);
        var copiedLine = Assert.Single(copy.Lines);
        Assert.Equal(102, copiedLine.Number);
        Assert.NotEqual(originalLine.Id, copiedLine.Id);
        Assert.Same(original, originalLine.Invoice);
        Assert.Same(copy, copiedLine.Invoice);
        var copiedPart = Assert.Single(copiedLine.Parts);
        Assert.Equal(103, copiedPart.Number);
        Assert.NotEqual(Assert.Single(originalLine.Parts).Id, copiedPart.Id);
        Assert.Same(copiedLine, copiedPart.Line);
        Assert.NotSame(original.Address, copy.Address);
        Assert.Equal("Zagreb", copy.Address?.City);
        space.CommitChanges();
        Assert.Equal(2, space.Query<AgInvoice>().Count());
    }

    [ConformanceFact]
    public async Task CancellationWhileLoadingAnOwnedChildLeavesNoNewObjects()
    {
        var model = new SpoModelBuilder().AddModule<AggregatedModule>().UseExplicitLoading().Build(NewProvider());
        Guid sourceId;
        using (var seed = Open(model))
        {
            var invoice = seed.CreateObject<AgInvoice>();
            invoice.Number = 401;
            invoice.Lines.AddNew().Number = 402;
            seed.CommitChanges();
            sourceId = invoice.Id;
        }

        using var space = Open(model);
        var original = Assert.IsType<AgInvoice>(space.GetObjectByKey<AgInvoice>(sourceId));
        using var caller = new CancellationTokenSource();
        space.ObjectLoaded += (_, args) =>
        {
            if (args.Object is AgLine)
                caller.Cancel();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.CloneAsync(original, cancellationToken: caller.Token));
        Assert.True(caller.IsCancellationRequested);
        Assert.False(space.IsModified);
        Assert.True(space.IsNewObject(await space.CloneAsync(original)));
    }

    [ConformanceFact]
    public async Task DeletedSourcesAndCancelledCallsLeaveNoNewObjects()
    {
        var model = new SpoModelBuilder().AddModule<CloneTestModule>().Build(NewProvider());
        using var space = Open(model);
        var source = space.CreateObject<CloneDocument>();
        source.Title = "old";
        space.CommitChanges();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.CloneAsync(source, cancellationToken: new CancellationToken(canceled: true)));
        Assert.False(space.IsModified);
        space.Delete(source);
        space.CommitChanges();
        var deleted = space.Query<CloneDocument>().IncludeDeleted().Single(item => item.Id == source.Id);
        var error = Assert.Throws<SpoObjectSpaceException>(() => space.Clone(deleted));
        Assert.Equal(SpoObjectSpaceException.CloneSourceRefused, error.Code);
        Assert.False(space.IsModified);
    }
}
