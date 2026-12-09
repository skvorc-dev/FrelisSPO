using System.Globalization;
using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Card P1.F5d.4 (D-90): content kept in the database goes in pieces into the content tables, in the transaction of the file's row, comes
/// back through a copy that is checked, and goes with a row that goes for good.
/// </summary>
public abstract class DatabaseFileStoreTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const int Piece = 1 << 20;

    private SpoModel Model(bool softFiles = true, Func<Frelis.SPO.Abstractions.Providers.ISpoProvider>? provider = null)
    {
        var model = new SpoModelBuilder().AddModule<FoModule>()
            .UseFileStorage<FcStores>(f => f.AddDatabase(FcStores.Main).Default(FcStores.Main).SoftDelete<SpoImage>(softFiles).SoftDelete<SpoFile>(softFiles))
            .Build(provider?.Invoke() ?? NewProvider());
        using (var connection = OpenConnection())
            connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
        return model;
    }

    private static byte[] Content(int length)
    {
        var content = new byte[length];
        new Random(length).NextBytes(content);
        return content;
    }

    private long Pieces() => Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM \"spo_file_content\""), CultureInfo.InvariantCulture);

    private async Task<(Guid Card, Guid File)> Saved(SpoModel model, byte[] content)
    {
        using var space = Open(model);
        var card = space.CreateObject<FoCard>();
        card.Name = "card";
        var file = await SpoFileBase.CreateFromStreamAsync<FoAttachment>(space, new MemoryStream(content), "data.bin", CancellationToken.None);
        file.Card = card;
        await space.CommitChangesAsync();
        return (card.Id, file.Id);
    }

    private static byte[] Bytes(Stream content)
    {
        using (content)
        {
            var copy = new MemoryStream();
            content.CopyTo(copy);
            return copy.ToArray();
        }
    }

    [ConformanceFact]
    public void TheContentClassesAreNotPartOfTheModelTheApplicationSees()
    {
        var model = Model();

        Assert.DoesNotContain(model.Entities, static e => e.ClrName.EndsWith("Content", StringComparison.Ordinal));
        Assert.Contains(model.Schema.Tables, static t => t.Name == "spo_file_content");
        Assert.Contains(model.Schema.Tables, static t => t.Name == "spo_image_content");
    }

    [ConformanceFact]
    public void AModelWithoutADatabaseStoreHasNoContentTable()
    {
        var model = new SpoModelBuilder().AddModule<FoModule>().UseFileStorage<FcStores>(f => f.Add(FcStores.Main, new FcStore()).Default(FcStores.Main)).Build(NewProvider());

        Assert.DoesNotContain(model.Schema.Tables, static t => t.Name.EndsWith("_content", StringComparison.Ordinal));
    }

    [ConformanceTheory]
    [InlineData(0, 0, true)]
    [InlineData(1, 1, false)]
    [InlineData(Piece, 1, true)]
    [InlineData((3 * Piece) + 5, 4, true)]
    [InlineData((3 * Piece) + 5, 4, false)]
    public async Task ContentComesBackAsItWentIn(int length, int pieces, bool async)
    {
        var model = Model();
        var content = Content(length);
        Guid id;
        using (var space = Open(model))
        {
            var card = space.CreateObject<FoCard>();
            card.Name = "card";
            var file = SpoFileBase.CreateFromStream<FoAttachment>(space, new MemoryStream(content), "data.bin");
            file.Card = card;
            if (async)
                await space.CommitChangesAsync();
            else
                space.CommitChanges();
            id = file.Id;
        }

        Assert.Equal(pieces, Pieces());
        using var read = Open(model);
        var stored = read.GetObjectByKey<FoAttachment>(id)!;
        Assert.Equal(("Main", (long)length), (stored.Store, stored.Size));
        Assert.Equal(SHA256.HashData(content), stored.Sha256);
        Assert.Equal(content, Bytes(async ? await stored.OpenReadAsync() : stored.OpenRead()));
        if (async)
            await stored.VerifyAsync();
        else
            stored.Verify();
    }

    [ConformanceFact]
    public void OneHundredMiBRoundTripsUnderTheStreamingAllocationBudget()
    {
        const int length = 100 * Piece;
        const long operationBudget = 8L * Piece;
        const long downloadBudget = 256L * Piece;
        var model = Model();

        Guid id;
        using (var write = Open(model))
        {
            var owner = write.CreateObject<FoCard>();
            owner.Name = "large-file owner";
            using var source = new RepeatedContent(length);
            var beforeStage = GC.GetAllocatedBytesForCurrentThread();
            var file = SpoFileBase.CreateFromStream<FoAttachment>(write, source, "large.bin");
            var stagingBytes = GC.GetAllocatedBytesForCurrentThread() - beforeStage;
            file.Card = owner;
            write.CommitChanges();
            id = file.Id;
            Assert.True(stagingBytes < operationBudget, $"Staging allocated {stagingBytes} bytes.");
        }

        Assert.Equal(100L, Pieces());
        var bytes = model.Provider.Name switch
        {
            "SQLite" => "length(\"Data\")",
            "SQL Server" => "DATALENGTH(\"Data\")",
            _ => "octet_length(\"Data\")",
        };
        var fullPieces = Db.Scalar($"SELECT COUNT(*) FROM \"spo_file_content\" WHERE {bytes} = {Piece.ToString(CultureInfo.InvariantCulture)}");
        Assert.Equal(100L, Convert.ToInt64(fullPieces, CultureInfo.InvariantCulture));

        using var space = Open(model);
        var stored = space.GetObjectByKey<FoAttachment>(id)!;
        Assert.Equal((long)length, stored.Size);
        var buffer = new byte[64 * 1024];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var beforeOpen = GC.GetAllocatedBytesForCurrentThread();
        using var content = stored.OpenRead();
        var openBytes = GC.GetAllocatedBytesForCurrentThread() - beforeOpen;
        long readBytes = 0, largestRead = 0;
        var received = 0;
        while (true)
        {
            var beforeRead = GC.GetAllocatedBytesForCurrentThread();
            var count = content.Read(buffer);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - beforeRead;
            readBytes += allocated;
            largestRead = Math.Max(largestRead, allocated);
            if (count == 0)
                break;
            var data = buffer.AsSpan(0, count);
            Assert.False(data.ContainsAnyExcept(RepeatedContent.Value));
            hash.AppendData(data);
            received += count;
        }

        Assert.Equal(length, received);
        Assert.Equal(hash.GetHashAndReset(), stored.Sha256);
        Assert.True(openBytes < operationBudget, $"Opening allocated {openBytes} bytes.");
        Assert.True(largestRead < operationBudget, $"One read allocated {largestRead} bytes.");
        Assert.True(readBytes < downloadBudget, $"Reading the whole file allocated {readBytes} bytes across its pieces.");
    }

    private sealed class RepeatedContent(int length) : Stream
    {
        public const byte Value = 0xA5;
        private int remaining = length;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var take = Math.Min(remaining, buffer.Length);
            buffer[..take].Fill(Value);
            remaining -= take;
            return take;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [ConformanceFact]
    public async Task AFailureBetweenThePiecesLeavesNeitherRowNorPiece()
    {
        var written = 0;
        var model = Model(provider: () => CommitFaultProvider.Wrap(NewProvider(), onWrite: w =>
        {
            if (w.Contains("spo_file_content", StringComparison.Ordinal) && ++written == 2)
                throw new InvalidOperationException("stop");
        }));
        using var space = Open(model);
        var card = space.CreateObject<FoCard>();
        card.Name = "card";
        var file = await SpoFileBase.CreateFromStreamAsync<FoAttachment>(space, new MemoryStream(Content(3 * Piece)), "data.bin", CancellationToken.None);
        file.Card = card;

        await Assert.ThrowsAnyAsync<Exception>(() => space.CommitChangesAsync());

        Assert.Equal(0, Pieces());
        using (var read = Open(model))
            Assert.Empty(read.Query<FoCard>().ToList());
        // The content is still staged: the commit works the next time.
        await space.CommitChangesAsync();
        Assert.Equal(3, Pieces());
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PiecesStayWithASoftDeletedFileAndGoWithARowThatGoes(bool softFiles)
    {
        var model = Model(softFiles);
        var (card, _) = await Saved(model, Content(Piece + 1));
        using (var space = Open(model))
        {
            space.Delete(space.GetObjectByKey<FoCard>(card)!);
            await space.CommitChangesAsync();
        }

        Assert.Equal(2, Pieces());

        using (var space = Open(model))
        {
            space.Purge(space.Query<FoCard>().IncludeDeleted().Single());
            await space.CommitChangesAsync();
        }
        Assert.Equal(0, Pieces());
    }

    [ConformanceTheory]
    [InlineData("DELETE FROM \"spo_file_content\" WHERE \"Seq\" = 2")]
    [InlineData("DELETE FROM \"spo_file_content\" WHERE \"Seq\" = 1")]
    [InlineData("UPDATE \"spo_file_content\" SET \"Seq\" = 7 WHERE \"Seq\" = 2")]
    public async Task AMissingOrMovedPieceIsFound(string damage)
    {
        var model = Model();
        var (_, id) = await Saved(model, Content((2 * Piece) + 1));
        Db.Execute(damage);
        using var space = Open(model);
        var file = space.GetObjectByKey<FoAttachment>(id)!;

        Assert.Equal(SpoFileStoreException.ContentMismatch, (await Assert.ThrowsAsync<SpoFileStoreException>(() => file.VerifyAsync())).Code);
        // A read that finds a place empty fails there; a moved piece leaves a gap in the same way.
        using var content = await file.OpenReadAsync();
        Assert.Equal(SpoFileStoreException.ContentMismatch, (await Assert.ThrowsAsync<SpoFileStoreException>(() => content.CopyToAsync(Stream.Null))).Code);
    }

    [ConformanceFact]
    public async Task APieceBehindTheLastOneFailsTheCheck()
    {
        var model = Model();
        var (_, id) = await Saved(model, Content(10));
        // The same file's piece a second time, at a place behind a gap.
        Db.Execute("INSERT INTO \"spo_file_content\" (\"Id\", \"FileId\", \"Seq\", \"Data\") SELECT \"FileId\", \"FileId\", 5, \"Data\" FROM \"spo_file_content\"");
        using var space = Open(model);
        var file = space.GetObjectByKey<FoAttachment>(id)!;

        Assert.Equal(SpoFileStoreException.ContentMismatch, (await Assert.ThrowsAsync<SpoFileStoreException>(() => file.VerifyAsync())).Code);
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AReadPullsOnePieceAtATime(bool async)
    {
        var pulled = 0;
        var model = Model(provider: () => CommitFaultProvider.Wrap(NewProvider(), onQuery: q =>
        {
            if (q.Table.Name == "spo_file_content")
                pulled++;
        }));
        var content = Content((3 * Piece) + 5);
        var (_, id) = await Saved(model, content);
        using var space = Open(model);
        var file = space.GetObjectByKey<FoAttachment>(id)!;
        pulled = 0;

        using var read = async ? await file.OpenReadAsync() : file.OpenRead();
        Assert.Equal(0, pulled);
        var first = new byte[100];
        if (async)
            await read.ReadExactlyAsync(first);
        else
            read.ReadExactly(first);

        Assert.Equal(1, pulled);
        Assert.Equal(content[..100], first);
        var rest = new MemoryStream();
        read.CopyTo(rest);
        Assert.Equal(content[100..], rest.ToArray());
        Assert.Equal(4, pulled);
    }

    [ConformanceFact]
    public async Task ACopyHasItsOwnPiecesAndASetDeleteOfFilesIsRefused()
    {
        var model = Model();
        var content = Content(Piece + 7);
        var (_, id) = await Saved(model, content);
        Guid copied;
        using (var space = Open(model))
        {
            var card = space.CreateObject<FoCard>();
            card.Name = "second";
            var copy = await space.GetObjectByKey<FoAttachment>(id)!.CopyAsync(space);
            copy.Card = card;
            await space.CommitChangesAsync();
            copied = copy.Id;
        }

        Assert.Equal(4, Pieces());
        using var read = Open(model);
        Assert.Equal(content, Bytes(await read.GetObjectByKey<FoAttachment>(copied)!.OpenReadAsync()));
        Assert.Equal(SpoObjectSpaceException.BulkRefused, Assert.Throws<SpoObjectSpaceException>(() => read.Query<FoAttachment>().ExecuteDelete()).Code);
    }
}
