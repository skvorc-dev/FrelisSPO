using System.Text;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Card P1.F5d.5a (D-90): content in a folder is written before the commit's transaction opens, named by the file's id alone, and removed
/// behind the commit that removes its row.
/// </summary>
public abstract class FileSystemStoreTests(ProviderFixture fixture) : ConformanceTests(fixture), IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "spo-store-" + Guid.NewGuid().ToString("N"));
    private int filesAtBegin = -1;

    void IDisposable.Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private string[] Files() => Directory.Exists(root) ? Directory.GetFiles(root, "*", SearchOption.AllDirectories) : [];

    private SpoModel Model()
    {
        var model = new SpoModelBuilder().AddModule<FoModule>()
            .UseFileStorage<FcStores>(f => f.AddFileSystem(FcStores.Main, root).Default(FcStores.Main).SoftDelete<SpoFile>(false))
            .Build(CommitFaultProvider.Wrap(NewProvider(), onBegin: () => filesAtBegin = Files().Length));
        using (var connection = OpenConnection())
            connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
        return model;
    }

    [ConformanceTheory]
    [InlineData("../../../etc/passwd.txt")]
    [InlineData("a/b\\c.txt")]
    [InlineData("CON.txt")]
    [InlineData("čćž '; DROP TABLE x --.txt")]
    public async Task TheContentIsWrittenBeforeTheTransactionUnderTheIdWhateverTheNameIs(string name)
    {
        var model = Model();
        using var space = Open(model);
        var card = space.CreateObject<FoCard>();
        card.Name = "card";
        var file = await SpoFileBase.CreateFromStreamAsync<FoAttachment>(space, new MemoryStream(Encoding.UTF8.GetBytes("text")), name, CancellationToken.None);
        file.Card = card;
        filesAtBegin = -1;

        await space.CommitChangesAsync();

        Assert.Equal(1, filesAtBegin);
        var path = Assert.Single(Files());
        Assert.Equal(file.StoredContentId.ToString("N"), Path.GetFileName(path));
        Assert.StartsWith(Path.GetFullPath(root), path, StringComparison.Ordinal);
        using var read = Open(model);
        var stored = read.GetObjectByKey<FoAttachment>(file.Id)!;
        Assert.Equal(name, stored.FileName);
        using var reader = new StreamReader(await stored.OpenReadAsync());
        Assert.Equal("text", await reader.ReadToEndAsync());
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReplacingAFileRemovesTheOldContentBehindTheCommit(bool rollBack)
    {
        var model = Model();
        Guid card;
        using (var space = Open(model))
        {
            var created = space.CreateObject<FoCard>();
            (created.Name, card) = ("card", created.Id);
            created.Attachments.Add(SpoFileBase.CreateFromStream<FoAttachment>(space, new MemoryStream([1, 2, 3]), "old.bin"));
            space.CommitChanges();
        }
        var old = Assert.Single(Files());
        using var again = Open(model);
        var loaded = again.GetObjectByKey<FoCard>(card)!;
        again.Delete(loaded.Attachments.Single());

        if (rollBack)
            again.Rollback();
        else
            again.CommitChanges();

        Assert.Equal(rollBack, File.Exists(old));
    }

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void InsideATransactionBlockContentGoesBehindTheBlocksCommitOnly(bool blockFails, bool innerFails)
    {
        var model = Model();
        Guid card;
        using (var space = Open(model))
        {
            var created = space.CreateObject<FoCard>();
            (created.Name, card) = ("card", created.Id);
            created.Attachments.Add(SpoFileBase.CreateFromStream<FoAttachment>(space, new MemoryStream([1, 2, 3]), "old.bin"));
            space.CommitChanges();
        }
        var old = Assert.Single(Files());
        using var again = Open(model);
        void Remove(ISpoObjectSpace space)
        {
            space.Delete(space.GetObjectByKey<FoCard>(card)!.Attachments.Single());
            space.CommitChanges();
            Assert.True(File.Exists(old)); // nothing is committed yet
        }

        try
        {
            again.ExecuteInTransaction(_ =>
            {
                if (innerFails)
                    Assert.Throws<InvalidOperationException>(() => again.ExecuteInTransaction(_ =>
                    {
                        Remove(again);
                        throw new InvalidOperationException("inner");
                    }));
                else
                    Remove(again);
                if (blockFails)
                    throw new InvalidOperationException("outer");
            });
        }
        catch (InvalidOperationException) when (blockFails)
        {
        }

        Assert.Equal(blockFails || innerFails, File.Exists(old));
    }

    [ConformanceFact]
    public void FoldersThatLieInOneAnotherAreRefused()
    {
        string Refused(Action<Frelis.SPO.Core.Files.SpoFileStorageBuilder> configure) =>
            Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<FoModule>().UseFileStorage<FcStores>(configure).Define()).Code;

        Assert.Equal(SpoModelException.FileFoldersNest, Refused(f => f.AddFileSystem(FcStores.Main, root).AddFileSystem(FcStores.Other, Path.Combine(root, "in")).Default(FcStores.Main)));
        Assert.Equal(SpoModelException.FileFoldersNest, Refused(f => f.AddFileSystem(FcStores.Main, root).StagingFolder(root).Default(FcStores.Main)));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BulkDeleteOnFilesIsRefusedForFileSystemOnlyStore(bool useAsync)
    {
        var model = Model();
        using (var space = Open(model))
        {
            var card = space.CreateObject<FoCard>();
            card.Name = "card";
            card.Attachments.Add(SpoFileBase.CreateFromStream<FoAttachment>(space, new MemoryStream([1, 2, 3]), "stored.bin"));
            space.CommitChanges();
        }
        var storedPath = Assert.Single(Files());

        using (var space = Open(model))
        {
            var error = useAsync
                ? await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.Query<SpoFile>().ExecuteDeleteAsync())
                : Assert.Throws<SpoObjectSpaceException>(() => space.Query<SpoFile>().ExecuteDelete());
            Assert.Equal(SpoObjectSpaceException.BulkRefused, error.Code);
        }

        Assert.True(File.Exists(storedPath));
        using (var check = Open(model))
            Assert.Equal(1, check.Query<SpoFile>().Count());
    }
}
