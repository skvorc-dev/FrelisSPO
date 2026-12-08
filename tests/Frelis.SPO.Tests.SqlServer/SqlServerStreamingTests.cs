using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

[SpoEntity("0199e3d3-8c42-7f51-a074-9e1d5c6f7b01")]
public partial class SqlStmBlob : SPOLiteObject<int>
{
    [SpoField(1)] public string? LeadNote { get => field; set => SetPropertyValue(nameof(LeadNote), ref field, value); }
    [SpoField(2)] public byte[]? Payload { get => field; set => SetPropertyValue(nameof(Payload), ref field, value); }
    [SpoField(3)] public string? Body { get => field; set => SetPropertyValue(nameof(Body), ref field, value); }
    [SpoField(4)] public int Seq { get => field; set => SetPropertyValue(nameof(Seq), ref field, value); }
    [SpoField(5)] public Guid Tag { get => field; set => SetPropertyValue(nameof(Tag), ref field, value); }
}

public sealed class SqlServerStreamingModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SqlStmBlob.SpoMetadata];
}

/// <summary>SQL Server streaming override (card P1.F12.20): <c>SequentialAccess</c> on <c>Stream</c>/<c>StreamAsync</c> with large binary and text columns.</summary>
public sealed class SqlServerStreamingTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    private static byte[] MakeBytes(int length, byte seed)
    {
        var data = new byte[length];
        for (var i = 0; i < data.Length; i++)
            data[i] = (byte)((i * 31 + seed) & 0xFF);
        return data;
    }

    private static string MakeText(int repeatCount, string chunk) =>
        string.Concat(Enumerable.Repeat(chunk, repeatCount));

    [Fact]
    public async Task ConnectionOverridesStreamAndStreamAsyncWithValidation()
    {
        var map = typeof(SqlServerSpoConnection).GetInterfaceMap(typeof(ISpoConnection));
        for (var i = 0; i < map.InterfaceMethods.Length; i++)
        {
            if (map.InterfaceMethods[i].Name is nameof(ISpoConnection.Stream) or nameof(ISpoConnection.StreamAsync))
                Assert.Same(typeof(SqlServerSpoConnection), map.TargetMethods[i].DeclaringType);
        }

        var provider = new SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1");
        using var connection = new SqlServerSpoConnection(provider, null);

        Assert.Throws<ArgumentNullException>(() => connection.Stream(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(async () =>
        {
            await using var enumerator = connection.StreamAsync(null!, CancellationToken.None).GetAsyncEnumerator();
            await enumerator.MoveNextAsync();
        });

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await using var enumerator = connection.StreamAsync(null!, canceled.Token).GetAsyncEnumerator();
            await enumerator.MoveNextAsync();
        });
    }

    [ConformanceFact]
    public async Task StreamsLargeBinaryAndTextColumnsInOrderSyncAndAsync()
    {
        using var db = fixture.CreateDatabase();
        var model = new SpoModelBuilder().AddModule<SqlServerStreamingModule>().Build(db.CreateProvider());

        (int Seq, string? LeadNote, byte[]? Payload, string? Body, Guid Tag)[] expected =
        [
            (1, "lead-1", MakeBytes(512 * 1024, 17), MakeText(10_000, "0123456789abcdefghijčžš"), new Guid("0199a000-0000-7000-8000-000000000101")),
            (2, null, null, MakeText(8_000, "second-large-text-chunk-"), new Guid("0199a000-0000-7000-8000-000000000102")),
            (3, "lead-3", MakeBytes(384 * 1024, 91), null, new Guid("0199a000-0000-7000-8000-000000000103")),
            (4, "lead-4", [], "", new Guid("0199a000-0000-7000-8000-000000000104")),
            (5, "lead-5", MakeBytes(128 * 1024, 43), MakeText(5_000, "čžš𝄞-unicode-"), new Guid("0199a000-0000-7000-8000-000000000105")),
            (6, null, null, null, new Guid("0199a000-0000-7000-8000-000000000106")),
        ];

        using (var writer = db.OpenObjectSpace(model))
        {
            foreach (var item in expected)
            {
                var row = writer.CreateObject<SqlStmBlob>(item.Seq);
                row.LeadNote = item.LeadNote;
                row.Payload = item.Payload;
                row.Body = item.Body;
                row.Seq = item.Seq;
                row.Tag = item.Tag;
            }
            writer.CommitChanges();
        }

        using (var reader = db.OpenObjectSpace(model))
        {
            var actualSync = reader.Query<SqlStmBlob>().ReadOnly().OrderBy(r => r.Seq).AsEnumerable().ToList();
            Assert.Equal(expected.Length, actualSync.Count);
            for (var i = 0; i < expected.Length; i++)
            {
                Assert.Equal(expected[i].Seq, actualSync[i].Seq);
                Assert.Equal(expected[i].LeadNote, actualSync[i].LeadNote);
                Assert.Equal(expected[i].Payload, actualSync[i].Payload);
                Assert.Equal(expected[i].Body, actualSync[i].Body);
                Assert.Equal(expected[i].Tag, actualSync[i].Tag);
            }

            // Projected columns in a different ordinal order also stream cleanly under SequentialAccess.
            var projected = reader.Query<SqlStmBlob>()
                .OrderBy(r => r.Seq)
                .Select(r => new { r.Seq, r.Body, r.Payload, r.LeadNote, r.Tag })
                .AsEnumerable()
                .ToList();
            Assert.Equal(expected.Length, projected.Count);
            for (var i = 0; i < expected.Length; i++)
            {
                Assert.Equal(expected[i].Seq, projected[i].Seq);
                Assert.Equal(expected[i].Body, projected[i].Body);
                Assert.Equal(expected[i].Payload, projected[i].Payload);
                Assert.Equal(expected[i].LeadNote, projected[i].LeadNote);
                Assert.Equal(expected[i].Tag, projected[i].Tag);
            }
        }

        await using (var asyncReader = db.OpenObjectSpace(model))
        {
            var index = 0;
            await foreach (var row in asyncReader.Query<SqlStmBlob>().ReadOnly().OrderBy(r => r.Seq).AsAsyncEnumerable())
            {
                Assert.True(index < expected.Length);
                Assert.Equal(expected[index].Seq, row.Seq);
                Assert.Equal(expected[index].LeadNote, row.LeadNote);
                Assert.Equal(expected[index].Payload, row.Payload);
                Assert.Equal(expected[index].Body, row.Body);
                Assert.Equal(expected[index].Tag, row.Tag);
                index++;
            }
            Assert.Equal(expected.Length, index);
        }
    }

    [ConformanceFact]
    public async Task EarlyBreakWhileStreamingLargeColumnsClosesReaderCleanly()
    {
        using var db = fixture.CreateDatabase();
        var model = new SpoModelBuilder().AddModule<SqlServerStreamingModule>().Build(db.CreateProvider());
        var bigBytes = MakeBytes(256 * 1024, 7);
        var bigText = MakeText(6_000, "early-break-large-text-");

        using (var writer = db.OpenObjectSpace(model))
        {
            for (var i = 1; i <= 5; i++)
            {
                var row = writer.CreateObject<SqlStmBlob>(i);
                row.LeadNote = "note-" + i;
                row.Payload = bigBytes;
                row.Body = bigText;
                row.Seq = i;
                row.Tag = new Guid($"0199a000-0000-7000-8000-00000000020{i}");
            }
            writer.CommitChanges();
        }

        await using var space = db.OpenObjectSpace(model);

        var seenSync = 0;
        foreach (var row in space.Query<SqlStmBlob>().ReadOnly().OrderBy(r => r.Seq).AsEnumerable())
        {
            seenSync++;
            Assert.Equal(bigBytes.Length, row.Payload!.Length);
            Assert.Equal(bigText.Length, row.Body!.Length);
            if (seenSync == 2)
                break;
        }
        Assert.Equal(2, seenSync);
        Assert.Equal(5, space.Query<SqlStmBlob>().Count());

        var seenAsync = 0;
        await foreach (var row in space.Query<SqlStmBlob>().ReadOnly().OrderBy(r => r.Seq).AsAsyncEnumerable())
        {
            seenAsync++;
            Assert.Equal(bigBytes.Length, row.Payload!.Length);
            Assert.Equal(bigText.Length, row.Body!.Length);
            if (seenAsync == 2)
                break;
        }
        Assert.Equal(2, seenAsync);
        Assert.Equal(5, await space.Query<SqlStmBlob>().CountAsync());
    }
}
