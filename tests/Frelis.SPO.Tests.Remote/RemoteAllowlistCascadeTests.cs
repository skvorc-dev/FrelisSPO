using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

/// <summary>
/// Allowlist cascades over the wire (card P1.F26.12b): a commit or read that reaches a class the server does not expose for the operation, through a
/// reference, an include, a load, a filter, a sort, a link, a cascade delete or restore of owned rows, or the classes below a hierarchy base, is refused
/// as a whole with <c>SPO1215</c>, and nothing of it is applied. Each refusal is checked against the database, and the same calls go through when
/// everything is exposed.
/// </summary>
/// <remarks>Derive it with the provider's <see cref="RemoteFixture"/>. The model is <see cref="RemoteCascadeModule"/>.</remarks>
public abstract class RemoteAllowlistCascadeTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string NotExposed = "SPO1215";
    private static readonly Guid FolderId = RcFolder.SpoMetadata.Id.Value;
    private static readonly Guid PageId = RcPage.SpoMetadata.Id.Value;
    private static readonly Guid FileId = RcFile.SpoMetadata.Id.Value;
    private static readonly Guid ImageId = RcImage.SpoMetadata.Id.Value;
    private static readonly Guid SecretId = RcSecret.SpoMetadata.Id.Value;
    private static readonly int FolderName = RemoteWire.Field(RcFolder.SpoMetadata, nameof(RcFolder.Name));
    private static readonly int FolderSecret = RemoteWire.Field(RcFolder.SpoMetadata, nameof(RcFolder.Secret));
    private static readonly int SecretCode = RemoteWire.Field(RcSecret.SpoMetadata, nameof(RcSecret.Code));
    private const string FolderTags = "RcFolder-Tags";

    private const SpoRemoteAccess AllButDelete = SpoRemoteAccess.Read | SpoRemoteAccess.Create | SpoRemoteAccess.Update;

    private RemoteObjectSpaceFactory Factory(Action<SpoMiddleTierOptions>? expose = null)
    {
        var definition = new SpoModelBuilder().AddModule<RemoteCascadeModule>().Define();
        var inner = Db is RemoteDatabase remote ? remote.Inner : throw new InvalidOperationException("Derive the remote cascade tests with a RemoteFixture.");
        return new RemoteObjectSpaceFactory(definition, inner, o => o.AllowSystemObjectSpace = true, expose);
    }

    // Every class exposed for everything, then the test's changes on top (Expose again replaces a class's operations).
    private static Action<SpoMiddleTierOptions> Exposing(Action<SpoMiddleTierOptions>? change = null) => o =>
    {
        o.Expose<RcFolder>().Expose<RcPage>().Expose<RcFile>().Expose<RcImage>().Expose<RcTag>().Expose<RcSecret>();
        change?.Invoke(o);
    };

    private sealed record Seeded(Guid Folder, Guid Empty, Guid Page, Guid File, Guid Image, Guid Tag, Guid Secret);

    // A folder that owns a page, a file and an image, refers to a secret and is linked to a tag; and a folder that owns nothing.
    private static Seeded Seed(ISpoObjectSpaceFactory factory)
    {
        using var space = factory.CreateSystemObjectSpace("cascade seed");
        var secret = space.CreateObject<RcSecret>();
        secret.Code = "s-1";
        var tag = space.CreateObject<RcTag>();
        tag.Name = "t-1";
        var folder = space.CreateObject<RcFolder>();
        (folder.Name, folder.Secret) = ("f-1", secret);
        folder.Tags.Add(tag);
        var page = space.CreateObject<RcPage>();
        (page.Text, page.Folder) = ("p-1", folder);
        var file = space.CreateObject<RcFile>();
        (file.Path, file.Folder) = ("file-1", folder);
        var image = space.CreateObject<RcImage>();
        (image.Path, image.Width, image.Folder) = ("img-1", 640, folder);
        var empty = space.CreateObject<RcFolder>();
        empty.Name = "f-empty";
        space.CommitChanges();
        return new Seeded(folder.Id, empty.Id, page.Id, file.Id, image.Id, tag.Id, secret.Id);
    }

    // Every row of the model, deleted ones and links included, read by the local oracle.
    private static string Everything(ISpoObjectSpaceFactory factory)
    {
        using var oracle = factory.CreateSystemObjectSpace("cascade check");
        var lines = new List<string>();
        foreach (var folder in oracle.Query<RcFolder>().IncludeDeleted().Include(x => x.Tags).OrderBy(x => x.Id).ToList())
            lines.Add($"folder|{folder.Id}|{folder.Name}|{folder.IsDeleted}|{folder.Secret?.Id}|{string.Join(',', folder.Tags.Select(t => t.Id).Order())}");
        foreach (var page in oracle.Query<RcPage>().IncludeDeleted().OrderBy(x => x.Id).ToList())
            lines.Add($"page|{page.Id}|{page.Text}|{page.IsDeleted}|{page.Folder?.Id}");
        foreach (var file in oracle.Query<RcFile>().IncludeDeleted().OrderBy(x => x.Id).ToList())
            lines.Add($"file|{file.Id}|{file.GetType().Name}|{file.Path}|{file.IsDeleted}|{file.Folder?.Id}|{(file as RcImage)?.Width}");
        foreach (var tag in oracle.Query<RcTag>().OrderBy(x => x.Id).ToList())
            lines.Add($"tag|{tag.Id}|{tag.Name}");
        foreach (var secret in oracle.Query<RcSecret>().OrderBy(x => x.Id).ToList())
            lines.Add($"secret|{secret.Id}|{secret.Code}");
        return string.Join("\n", lines);
    }

    private static long Version<T>(ISpoObjectSpaceFactory factory, Guid key)
        where T : Frelis.SPO.Abstractions.Entities.SPOBaseObject
    {
        using var oracle = factory.CreateSystemObjectSpace("cascade version");
        return oracle.Query<T>().IncludeDeleted().Single(x => x.Id == key).Version;
    }

    private static SpoChangeInsert NewFolder(string name) =>
        new() { Entity = FolderId, Key = SpoWireValue.From(Guid.CreateVersion7()), Fields = [new SpoWireField(FolderName, SpoWireValue.From(name))] };

    public static TheoryData<string> DeleteGaps() => new() { "image not exposed", "image read only", "file without delete", "page without delete" };

    [ConformanceTheory]
    [MemberData(nameof(DeleteGaps))]
    public async Task ACascadeDeleteThatReachesAClassWithoutDeleteIsRefusedAsAWhole(string gap)
    {
        using var factory = Factory(gap switch
        {
            // Not exposing a class below the base also hides the base from reads; the delete walk refuses on the class.
            "image not exposed" => o => o.Expose<RcFolder>().Expose<RcPage>().Expose<RcFile>().Expose<RcTag>().Expose<RcSecret>(),
            "image read only" => Exposing(o => o.Expose<RcImage>(SpoRemoteAccess.Read)),
            "file without delete" => Exposing(o => o.Expose<RcFile>(AllButDelete)),
            _ => Exposing(o => o.Expose<RcPage>(AllButDelete)),
        });
        var seeded = Seed(factory);
        var before = Everything(factory);
        var server = factory.Server;
        var missing = gap is "page without delete" ? PageId : gap is "file without delete" ? FileId : ImageId;

        // The folder that owns rows and the one that owns none get the same answer: the walk is over the model, not the data.
        foreach (var folder in new[] { seeded.Folder, seeded.Empty })
        {
            var delete = new SpoChangeDelete { Entity = FolderId, Key = SpoWireValue.From(folder) };
            var refused = RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, null, delete), null, NotExposed);
            Assert.Equal(missing, refused.Entity);
            // In a change set with entries that are fine on their own, before and after them: nothing of it is applied.
            RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, null, NewFolder("before"), delete), null, NotExposed);
            RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, null, delete, NewFolder("after")), null, NotExposed);
        }
        // Direct deletes. Without Delete on the file class, a plain file is refused. Without it on the image class, an image is refused by its own
        // class; named by the base class, an image is out of reach (an entry reaches rows of the class it names only) and answers like a missing row.
        if (gap is "file without delete")
            RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, null,
                new SpoChangeDelete { Entity = FileId, Key = SpoWireValue.From(seeded.File), Version = Version<RcFile>(factory, seeded.File) }), null, NotExposed);
        if (gap is "image read only" or "image not exposed")
        {
            RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, null,
                new SpoChangeDelete { Entity = ImageId, Key = SpoWireValue.From(seeded.Image), Version = Version<RcFile>(factory, seeded.Image) }), null, NotExposed);
            RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, null,
                new SpoChangeDelete { Entity = FileId, Key = SpoWireValue.From(seeded.Image), Version = Version<RcFile>(factory, seeded.Image) }), null, "SPO1017");
        }
        Assert.Equal(before, Everything(factory));

        // The client's own delete of the folder fails the same way and leaves everything as it was.
        if (gap is not "image not exposed")
        {
            using var space = factory.CreateObjectSpace();
            var folder = space.GetObjectByKey<RcFolder>(seeded.Folder)!;
            space.Delete(folder);
            space.CreateObject<RcFolder>().Name = "with the delete";
            Assert.ThrowsAny<Exception>(() => space.CommitChanges());
        }
        Assert.Equal(before, Everything(factory));
    }

    [ConformanceFact]
    public async Task ARestoreThatReachesAClassWithoutUpdateIsRefusedAsAWhole()
    {
        using var factory = Factory(Exposing(o => o.Expose<RcPage>(SpoRemoteAccess.Read | SpoRemoteAccess.Delete)));
        var seeded = Seed(factory);
        // The folder is deleted with what it owns; restoring it would restore the page too, which the server may not update.
        using (var space = factory.CreateObjectSpace())
        {
            space.Delete(space.GetObjectByKey<RcFolder>(seeded.Folder)!);
            space.CommitChanges();
        }
        var before = Everything(factory);
        Assert.Contains($"page|{seeded.Page}|p-1|True|", before, StringComparison.Ordinal);

        var restore = new SpoChangeRestore { Entity = FolderId, Key = SpoWireValue.From(seeded.Folder) };
        Assert.Equal(PageId, RemoteWire.Refused(await RemoteWire.SendCommitAsync(factory.Server, null, restore), null, NotExposed).Entity);
        RemoteWire.Refused(await RemoteWire.SendCommitAsync(factory.Server, null, NewFolder("with the restore"), restore), null, NotExposed);
        RemoteWire.Refused(await RemoteWire.SendCommitAsync(factory.Server, null, new SpoChangeRestore { Entity = FolderId, Key = SpoWireValue.From(seeded.Empty) }), null, NotExposed);
        Assert.Equal(before, Everything(factory));
    }

    [ConformanceFact]
    public async Task AReferenceIncludeLoadFilterSortOrProjectionIntoAnUnexposedClassIsRefused()
    {
        // The secret and the image are not exposed: files, the hierarchy base above the image, cannot be read either.
        using var factory = Factory(o => o.Expose<RcFolder>().Expose<RcPage>().Expose<RcFile>().Expose<RcTag>());
        var seeded = Seed(factory);
        var before = Everything(factory);
        var server = factory.Server;
        Task<(int Status, SpoWireError? Error, string Body)> Read(SpoRemoteRead read) => server.SendAsync(SpoWireProtocol.ReadRoute, RemoteWire.Read(read), null);
        Task<(int Status, SpoWireError? Error, string Body)> Query(SpoRemoteQuery query) => Read(new SpoRemoteQueryRead { Query = query });

        // Writes that name a row of the unexposed class through a reference.
        var secret = SpoWireValue.From(seeded.Secret);
        RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, null, new SpoChangeInsert
        {
            Entity = FolderId, Key = SpoWireValue.From(Guid.CreateVersion7()), Fields = [new SpoWireField(FolderName, SpoWireValue.From("n")), new SpoWireField(FolderSecret, secret)],
        }), null, NotExposed);
        RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, null, NewFolder("fine"), new SpoChangeUpdate
        {
            Entity = FolderId, Key = SpoWireValue.From(seeded.Empty), Fields = [new SpoWireField(FolderSecret, secret)],
        }), null, NotExposed);
        // The unexposed class and the hierarchy whose lower class is unexposed, read directly, by include, load, filter, sort and projection.
        RemoteWire.Refused(await Query(new SpoRemoteQuery { Entity = SecretId }), null, NotExposed);
        RemoteWire.Refused(await Query(new SpoRemoteQuery { Entity = FileId }), null, NotExposed);
        RemoteWire.Refused(await Query(new SpoRemoteQuery { Entity = ImageId }), null, NotExposed);
        RemoteWire.Refused(await Read(new SpoRemoteGet { Entity = FileId, Key = SpoWireValue.From(seeded.File) }), null, NotExposed);
        RemoteWire.Refused(await Query(new SpoRemoteQuery { Entity = FolderId, Include = [[nameof(RcFolder.Secret)]] }), null, NotExposed);
        RemoteWire.Refused(await Query(new SpoRemoteQuery { Entity = FolderId, Include = [[nameof(RcFolder.Files)]] }), null, NotExposed);
        RemoteWire.Refused(await Query(new SpoRemoteQuery { Entity = FolderId, Include = [[nameof(RcFolder.Tags)], [nameof(RcFolder.Files)]] }), null, NotExposed);
        RemoteWire.Refused(await Read(new SpoRemoteLoad { Entity = FolderId, Association = nameof(RcFolder.Files), OwnerKeys = [SpoWireValue.From(seeded.Folder)] }), null, NotExposed);
        RemoteWire.Refused(await Query(new SpoRemoteQuery
        {
            Entity = FolderId, Filter = RemoteWire.Filter(SpoFilter.FromLambda<RcFolder>(x => x.Files.Any(f => f.Path == "file-1"))),
        }), null, NotExposed);
        RemoteWire.Refused(await Query(new SpoRemoteQuery
        {
            Entity = FolderId, Filter = RemoteWire.Filter(SpoFilter.FromLambda<RcFolder>(x => x.Secret!.Code == "s-1")),
        }), null, NotExposed, "SPO1221");
        RemoteWire.Refused(await Query(new SpoRemoteQuery { Entity = FolderId, Sort = [new SpoRemoteSort { Path = [FolderSecret, SecretCode] }] }), null, NotExposed);
        RemoteWire.Refused(await Query(new SpoRemoteQuery { Entity = FolderId, Select = [[FolderSecret, SecretCode]] }), null, NotExposed);
        RemoteWire.Refused(await server.SendAsync(SpoWireProtocol.ScalarRoute, RemoteWire.Scalar(new SpoRemoteQuery
        {
            Entity = FolderId, Terminal = SpoRemoteTerminal.Max, TerminalPath = [FolderSecret, SecretCode],
        }), null), null, NotExposed);

        // What is exposed still reads, and the secret's text never travels with the folder (only its key, the folder's own field).
        var rows = RemoteWire.Ok(await Query(new SpoRemoteQuery { Entity = FolderId, Include = [[nameof(RcFolder.Pages)], [nameof(RcFolder.Tags)]] }), _ => { });
        Assert.DoesNotContain("s-1", rows, StringComparison.Ordinal);
        Assert.Contains("p-1", rows, StringComparison.Ordinal);
        Assert.Equal(before, Everything(factory));
    }

    [ConformanceFact]
    public async Task ALinkNeedsUpdateOnBothEnds()
    {
        // Card P1.F26.25: a link changes the links of both ends, so both need Update, whichever end the entry names.
        using (var factory = Factory(Exposing()))
        {
            var seeded = Seed(factory);
            RemoteWire.Ok(await RemoteWire.SendCommitAsync(factory.Server, null, new SpoChangeLink
            {
                Entity = FolderId, Key = SpoWireValue.From(seeded.Empty), Association = FolderTags, Target = SpoWireValue.From(seeded.Tag),
            }), _ => { });
            Assert.Contains($"folder|{seeded.Empty}|f-empty|False||{seeded.Tag}", Everything(factory), StringComparison.Ordinal);
        }
        // A read-only tag is refused from the folder side and from its own side.
        using (var factory = Factory(Exposing(o => o.Expose<RcTag>(SpoRemoteAccess.Read))))
        {
            var seeded = Seed(factory);
            var before = Everything(factory);
            RemoteWire.Refused(await RemoteWire.SendCommitAsync(factory.Server, null, new SpoChangeLink
            {
                Entity = FolderId, Key = SpoWireValue.From(seeded.Empty), Association = FolderTags, Target = SpoWireValue.From(seeded.Tag),
            }), null, NotExposed);
            RemoteWire.Refused(await RemoteWire.SendCommitAsync(factory.Server, null, new SpoChangeUnlink
            {
                Entity = FolderId, Key = SpoWireValue.From(seeded.Folder), Association = FolderTags, Target = SpoWireValue.From(seeded.Tag),
            }), null, NotExposed);
            RemoteWire.Refused(await RemoteWire.SendCommitAsync(factory.Server, null, new SpoChangeLink
            {
                Entity = RcTag.SpoMetadata.Id.Value, Key = SpoWireValue.From(seeded.Tag), Association = FolderTags, Target = SpoWireValue.From(seeded.Empty),
            }), null, NotExposed);
            Assert.Equal(before, Everything(factory));
        }
        foreach (var gap in new[] { "tag not exposed", "folder read only" })
        {
            using var factory = Factory(gap == "tag not exposed"
                ? o => o.Expose<RcFolder>().Expose<RcPage>().Expose<RcFile>().Expose<RcImage>().Expose<RcSecret>()
                : Exposing(o => o.Expose<RcFolder>(SpoRemoteAccess.Read)));
            var seeded = Seed(factory);
            var before = Everything(factory);
            var link = new SpoChangeLink { Entity = FolderId, Key = SpoWireValue.From(seeded.Empty), Association = FolderTags, Target = SpoWireValue.From(seeded.Tag) };
            var unlink = new SpoChangeUnlink { Entity = FolderId, Key = SpoWireValue.From(seeded.Folder), Association = FolderTags, Target = SpoWireValue.From(seeded.Tag) };
            Assert.Equal(gap == "tag not exposed" ? RcTag.SpoMetadata.Id.Value : FolderId,
                RemoteWire.Refused(await RemoteWire.SendCommitAsync(factory.Server, null, link), null, NotExposed).Entity);
            RemoteWire.Refused(await RemoteWire.SendCommitAsync(factory.Server, null, unlink), null, NotExposed);
            RemoteWire.Refused(await RemoteWire.SendCommitAsync(factory.Server, null, gap == "tag not exposed" ? NewFolder("with the link") : link, link), null, NotExposed);
            Assert.Equal(before, Everything(factory));
        }
    }

    [ConformanceFact]
    public async Task WithEverythingExposedTheSameCascadesGoThrough()
    {
        using var factory = Factory(Exposing());
        var seeded = Seed(factory);
        // An entry reaches rows of the class it names only: an image named by the base class answers like a missing row (SPO1017), even here.
        RemoteWire.Refused(await RemoteWire.SendCommitAsync(factory.Server, null,
            new SpoChangeDelete { Entity = FileId, Key = SpoWireValue.From(seeded.Image), Version = Version<RcFile>(factory, seeded.Image) }), null, "SPO1017");
        using (var space = factory.CreateObjectSpace())
        {
            var folder = space.Query<RcFolder>().Include(x => x.Files).Include(x => x.Pages).Include(x => x.Secret).Single(x => x.Id == seeded.Folder);
            Assert.Equal("s-1", folder.Secret!.Code);
            Assert.Equal(["file-1", "img-1"], folder.Files.Select(f => f.Path).Order());
            Assert.Equal(640, Assert.IsType<RcImage>(folder.Files.Single(f => f.Path == "img-1")).Width);
            space.Delete(folder);
            space.CommitChanges();
        }
        var deleted = Everything(factory);
        Assert.Contains($"page|{seeded.Page}|p-1|True|", deleted, StringComparison.Ordinal);
        Assert.Contains($"file|{seeded.File}|RcFile|file-1|True|", deleted, StringComparison.Ordinal);
        Assert.Contains($"file|{seeded.Image}|RcImage|img-1|True|", deleted, StringComparison.Ordinal);
        using (var space = factory.CreateObjectSpace())
        {
            space.Restore(space.Query<RcFolder>().IncludeDeleted().Single(x => x.Id == seeded.Folder));
            space.CommitChanges();
        }
        var restored = Everything(factory);
        Assert.Contains($"page|{seeded.Page}|p-1|False|", restored, StringComparison.Ordinal);
        Assert.Contains($"file|{seeded.Image}|RcImage|img-1|False|", restored, StringComparison.Ordinal);
    }
}
