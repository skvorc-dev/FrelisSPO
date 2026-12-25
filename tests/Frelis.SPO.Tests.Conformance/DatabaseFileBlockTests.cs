using System.Globalization;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Content kept in the database is written in the transaction of the file's row, so a transaction block that rolls back takes it along and
/// leaves what was stored before (D-90).
/// </summary>
public abstract class DatabaseFileBlockTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    // Three whole pieces and a part.
    private const int Length = (3 << 20) + 5;

    private SpoModel Model(bool softFiles = true)
    {
        var model = new SpoModelBuilder().AddModule<FoModule>()
            .UseFileStorage<FcStores>(f => f.AddDatabase(FcStores.Main).Default(FcStores.Main).SoftDelete<SpoImage>(softFiles).SoftDelete<SpoFile>(softFiles))
            .Build(NewProvider());
        using var connection = OpenConnection();
        connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
        return model;
    }

    private static byte[] Content(int seed)
    {
        var content = new byte[Length];
        new Random(seed).NextBytes(content);
        return content;
    }

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT COUNT(*) FROM \"{table}\""), CultureInfo.InvariantCulture);

    private (long Cards, long Files, long Pieces) Stored() => (Count("FoCard"), Count("spo_file"), Count("spo_file_content"));

    private static async Task<FoAttachment> Attach(ISpoObjectSpace space, FoCard card, int seed)
    {
        var file = await SpoFileBase.CreateFromStreamAsync<FoAttachment>(space, new MemoryStream(Content(seed)), "data.bin", CancellationToken.None);
        file.Card = card;
        return file;
    }

    private async Task<byte[]> ReadBack(SpoModel model, Guid file)
    {
        using var space = Open(model);
        var stored = space.GetObjectByKey<FoAttachment>(file)!;
        await using var content = await stored.OpenReadAsync();
        var copy = new MemoryStream();
        await content.CopyToAsync(copy);
        return copy.ToArray();
    }

    private sealed class Abandon : Exception;

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ABlockThatRollsBackLeavesNeitherRowsNorPiecesAndTheNextCommitWritesThemOnce(bool async)
    {
        var model = Model();
        using var space = Open(model);
        var card = space.CreateObject<FoCard>();
        card.Name = "card";
        var file = await Attach(space, card, 1);

        void Save()
        {
            Assert.True(space.CommitChanges().IsPending);
            throw new Abandon();
        }

        if (async)
            await Assert.ThrowsAsync<Abandon>(() => space.ExecuteInTransactionAsync(async _ =>
            {
                Assert.True((await space.CommitChangesAsync()).IsPending);
                throw new Abandon();
            }));
        else
            Assert.Throws<Abandon>(() => space.ExecuteInTransaction(_ => Save()));

        Assert.Equal((0, 0, 0), Stored());

        await space.CommitChangesAsync();
        Assert.Equal((1, 1, 4), Stored());
        Assert.Equal(Content(1), await ReadBack(model, file.Id));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARemovalThatRollsBackKeepsTheStoredContent(bool softFiles)
    {
        var model = Model(softFiles);
        Guid id;
        using (var seed = Open(model))
        {
            var card = seed.CreateObject<FoCard>();
            card.Name = "card";
            id = (await Attach(seed, card, 1)).Id;
            await seed.CommitChangesAsync();
        }
        using var space = Open(model);

        Assert.Throws<Abandon>(() => space.ExecuteInTransaction(_ =>
        {
            space.Delete(space.GetObjectByKey<FoAttachment>(id)!);
            space.CommitChanges();
            throw new Abandon();
        }));

        Assert.Equal((1, 1, 4), Stored());
        Assert.Equal(Content(1), await ReadBack(model, id));
    }

    [ConformanceFact]
    public async Task AnInnerBlockThatRollsBackTakesOnlyItsOwnContent()
    {
        var model = Model();
        using var space = Open(model);
        var card = space.CreateObject<FoCard>();
        card.Name = "card";
        Guid kept = default;

        await space.ExecuteInTransactionAsync(async _ =>
        {
            kept = (await Attach(space, card, 1)).Id;
            await space.CommitChangesAsync();
            await Assert.ThrowsAsync<Abandon>(() => space.ExecuteInTransactionAsync(async _ =>
            {
                await Attach(space, card, 2);
                await space.CommitChangesAsync();
                throw new Abandon();
            }));
            space.Rollback();
        });

        Assert.Equal((1, 1, 4), Stored());
        Assert.Equal(Content(1), await ReadBack(model, kept));
    }
}
