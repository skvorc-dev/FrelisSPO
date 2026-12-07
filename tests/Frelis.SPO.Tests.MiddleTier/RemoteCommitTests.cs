using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Operations;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

/// <summary>Change sets, answers, markers and rows over the commit and outcome routes of a test server (card P1.F26.9).</summary>
internal static class CommitWire
{
    public const int NameField = 1;
    public const int NumberField = 2;
    public const int NoteField = 3;

    public static SpoChangeSet Insert(string name, Guid? requestId = null, params SpoWireField[] extra) => new()
    {
        RequestId = requestId ?? Guid.CreateVersion7(),
        Entries = [new SpoChangeInsert { Entity = MiddleTierModel.OrderId, Key = SpoWireValue.From(Guid.CreateVersion7()), Fields = [Field(NameField, name), .. extra] }],
    };

    public static SpoChangeSet Of(params SpoRemoteChange[] entries) => new() { RequestId = Guid.CreateVersion7(), Entries = entries };

    public static SpoWireField Field(int number, object? value) => new(number, SpoWireValue.From(value));

    public static string Body(SpoChangeSet set) => TestServerHost.Json(set, SpoWireJsonContext.Default.SpoChangeSet);

    public static async Task<SpoRemoteCommitAnswer> CommitAsync(TestServerHost host, SpoChangeSet set, string user = "u1")
    {
        var (status, error, body) = await host.SendAsync(host.Request(SpoWireProtocol.CommitRoute, Body(set), user));
        Assert.True(status == 200, $"{status} {error?.Code}");
        return SpoWireJson.Read(Encoding.UTF8.GetBytes(body), SpoWireJsonContext.Default.SpoRemoteCommitAnswer);
    }

    public static async Task<(int Status, SpoWireError? Error)> FailAsync(TestServerHost host, SpoChangeSet set, string user = "u1")
    {
        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.CommitRoute, Body(set), user));
        return (status, error);
    }

    public static async Task<SpoRemoteOutcome> OutcomeAsync(TestServerHost host, Guid requestId, string user = "u1")
    {
        var body = TestServerHost.Json(new SpoRemoteOutcomeRequest { RequestId = requestId }, SpoWireJsonContext.Default.SpoRemoteOutcomeRequest);
        var (status, error, text) = await host.SendAsync(host.Request(SpoWireProtocol.OutcomeRoute, body, user));
        Assert.True(status == 200, $"{status} {error?.Code}");
        return SpoWireJson.Read(Encoding.UTF8.GetBytes(text), SpoWireJsonContext.Default.SpoRemoteOutcome);
    }

    /// <summary>Every order row, soft-deleted ones included, read past the pipeline.</summary>
    public static async Task<int> CountOrdersAsync(TestServerHost host)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        var space = (SpoObjectSpace)scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
        var count = await space.ServerScalarAsync(true, new ServerQuery(MiddleTierModel.OrderId, null, null, null, null, IncludeDeleted: true, OnlyDeleted: false),
            SpoRemoteTerminal.Count, null, default);
        return (int)count!;
    }

    public static async Task<MtOrder> SeedAsync(TestServerHost host, string name)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        var space = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
        var order = space.CreateObject<MtOrder>();
        order.Name = name;
        await space.CommitChangesAsync();
        return order;
    }

    public static async Task RenameAsync(TestServerHost host, Guid key, string name)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        var space = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
        var order = await space.GetObjectByKeyAsync<MtOrder>(new SpoKeyValue(key));
        order!.Name = name;
        await space.CommitChangesAsync();
    }

    public static async Task<RequestMarker?> MarkerAsync(TestServerHost host, Guid requestId, string user = "u1")
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        var space = (SpoObjectSpace)scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
        return await RequestLog.ReadAsync(space, new RequestKey(Guid.Empty, RequestLog.HashUser(user), requestId), default);
    }

    public static async Task<long> CountMarkersAsync(TestServerHost host)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        var space = (SpoObjectSpace)scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
        var table = space.RequestLogTable!;
        return await space.RunOnRequestLogAsync(true, false, (connection, _, ct) => connection.CountAsync(new SpoQuery(table, null, [], null, null), ct), default);
    }

    public static object? Value(SpoRemoteRow row, int field, Type type) => row.Fields.Single(f => f.Number == field).Value.ToClr(SpoWireType.Of(type));

    public static Guid KeyOf(SpoRemoteRow row) => (Guid)row.Key.ToClr(SpoWireType.Of(typeof(Guid)))!;
}

/// <summary>Card P1.F26.9: the commit route applies a change set on the server and answers per entry; every failure leaves no marker.</summary>
public sealed class RemoteCommitTests
{
    [Fact]
    public async Task AnInsertAnswersTheSequentialNumberTheStampsAndTheServerHookValue()
    {
        await using var host = await TestServerHost.StartAsync();

        var first = await CommitWire.CommitAsync(host, CommitWire.Insert("a"));
        var second = await CommitWire.CommitAsync(host, CommitWire.Insert("b"));

        var entry = Assert.Single(first.Entries);
        Assert.Equal((0, SpoRemoteEntryStatus.Saved), (entry.Index, entry.Status));
        var row = entry.Row!;
        Assert.Equal(1L, CommitWire.Value(row, CommitWire.NumberField, typeof(long)));
        Assert.Equal("server:a", CommitWire.Value(row, CommitWire.NoteField, typeof(string)));
        Assert.Equal(1L, row.Version);
        Assert.Contains(row.Fields, f => f.Number > 1_000_000); // the audit stamps the server set
        Assert.DoesNotContain(row.Fields, f => f.Number == CommitWire.NameField); // what the client sent is not a server change
        Assert.Equal(2L, CommitWire.Value(second.Entries[0].Row!, CommitWire.NumberField, typeof(long)));
        Assert.Equal(2, await CommitWire.CountOrdersAsync(host));
    }

    [Fact]
    public async Task AServerSetFieldIsRefusedWithItsNumberAndNothingIsWritten()
    {
        await using var host = await TestServerHost.StartAsync();
        var seeded = await CommitWire.SeedAsync(host, "seeded");

        var number = CommitWire.Insert("a", null, CommitWire.Field(CommitWire.NumberField, 41L));
        var (status, error) = await CommitWire.FailAsync(host, number);
        Assert.Equal((403, "SPO1218", 0, CommitWire.NumberField, MiddleTierModel.OrderId), (status, error?.Code, error?.Index, error?.Field, error?.Entity));

        // A stamp of a saved row, in the second entry: the first entry's insert is not written either.
        var stamp = CommitWire.Of(
            CommitWire.Insert("b").Entries[0],
            new SpoChangeUpdate { Entity = MiddleTierModel.OrderId, Key = SpoWireValue.From(seeded.Id), Version = 1, Fields = [CommitWire.Field(1_000_002, DateTime.UtcNow)] });
        (status, error) = await CommitWire.FailAsync(host, stamp);
        Assert.Equal((403, "SPO1218", 1, 1_000_002), (status, error?.Code, error?.Index, error?.Field));

        Assert.Equal(1, await CommitWire.CountOrdersAsync(host));
        Assert.Equal(0, await CommitWire.CountMarkersAsync(host));
    }

    [Fact]
    public async Task AHookRejectionArrivesAsItsCodeAndLeavesNoMarker()
    {
        await using var host = await TestServerHost.StartAsync();

        var (status, error) = await CommitWire.FailAsync(host, CommitWire.Insert("rejected"));

        Assert.Equal((422, "SPO1081", MiddleTierModel.OrderId, CommitWire.NameField), (status, error?.Code, error?.Entity, error?.Field));
        Assert.Equal(0, await CommitWire.CountOrdersAsync(host));
        Assert.Equal(0, await CommitWire.CountMarkersAsync(host));
    }

    [Fact]
    public async Task AStaleVersionIsTheConcurrencyErrorAndLeavesNoMarker()
    {
        await using var host = await TestServerHost.StartAsync();
        var seeded = await CommitWire.SeedAsync(host, "seeded");

        var stale = CommitWire.Of(new SpoChangeUpdate
        {
            Entity = MiddleTierModel.OrderId, Key = SpoWireValue.From(seeded.Id), Version = 7, Fields = [CommitWire.Field(CommitWire.NameField, "late")],
        });
        var (status, error) = await CommitWire.FailAsync(host, stale);

        Assert.Equal((409, "SPO1017", MiddleTierModel.OrderId), (status, error?.Code, error?.Entity));
        Assert.Null(error?.Key); // code and entity id only
        Assert.Null(await CommitWire.MarkerAsync(host, stale.RequestId));
        Assert.Equal(0, await CommitWire.CountMarkersAsync(host));
    }

    [Fact]
    public async Task ALockTimeoutArrivesAsItsCodeAndLeavesNoMarker()
    {
        await using var host = await TestServerHost.StartAsync(layer: o => o.LockWait = TimeSpan.FromMilliseconds(200));
        await CommitWire.SeedAsync(host, "seeded"); // the schema exists before the lock is taken
        var set = CommitWire.Insert("blocked");

        // Another writer holds SQLite's write lock for longer than the layer's lock wait.
        await using (var holder = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={host.DatabasePath};Pooling=False"))
        {
            await holder.OpenAsync();
            await using var command = holder.CreateCommand();
            command.CommandText = "BEGIN IMMEDIATE";
            await command.ExecuteNonQueryAsync();
            var (status, error) = await CommitWire.FailAsync(host, set);
            Assert.Equal((409, "SPO1113"), (status, error?.Code));
            command.CommandText = "ROLLBACK";
            await command.ExecuteNonQueryAsync();
        }

        Assert.Equal(1, await CommitWire.CountOrdersAsync(host));
        Assert.Null(await CommitWire.MarkerAsync(host, set.RequestId));
    }

    [Fact]
    public async Task UnexposedOrNotGrantedOperationsAreRefusedOnTheCommitRoute()
    {
        await using var host = await TestServerHost.StartAsync(o => o.Expose<MtOrder>(SpoRemoteAccess.Read | SpoRemoteAccess.Create));
        var seeded = await CommitWire.SeedAsync(host, "seeded");
        var key = SpoWireValue.From(seeded.Id);

        foreach (var (entry, entity) in new (SpoRemoteChange, Guid)[]
        {
            (new SpoChangeInsert { Entity = MiddleTierModel.CountryId, Key = SpoWireValue.From(Guid.CreateVersion7()), Fields = [] }, MiddleTierModel.CountryId),
            (new SpoChangeUpdate { Entity = MiddleTierModel.CountryId, Key = SpoWireValue.From(Guid.CreateVersion7()), Fields = [] }, MiddleTierModel.CountryId),
            (new SpoChangeInsert { Entity = MiddleTierModel.StrangerId, Key = SpoWireValue.From(Guid.CreateVersion7()), Fields = [] }, MiddleTierModel.StrangerId),
            (new SpoChangeUpdate { Entity = MiddleTierModel.OrderId, Key = key, Version = 1, Fields = [CommitWire.Field(CommitWire.NameField, "x")] }, MiddleTierModel.OrderId),
            (new SpoChangeDelete { Entity = MiddleTierModel.OrderId, Key = key, Version = 1 }, MiddleTierModel.OrderId),
            (new SpoChangeRestore { Entity = MiddleTierModel.OrderId, Key = key, Version = 1 }, MiddleTierModel.OrderId),
        })
        {
            var (status, error) = await CommitWire.FailAsync(host, CommitWire.Of(entry));
            Assert.Equal((403, "SPO1215", entity), (status, error?.Code, error?.Entity));
        }

        Assert.Equal(SpoRemoteEntryStatus.Saved, (await CommitWire.CommitAsync(host, CommitWire.Insert("created"))).Entries[0].Status);
        Assert.Equal(2, await CommitWire.CountOrdersAsync(host));
        Assert.Equal(1, await CommitWire.CountMarkersAsync(host));
    }

    [Fact]
    public async Task AnAfterCommitFailureStillAnswersBecauseTheCommitIsDurable()
    {
        await using var host = await TestServerHost.StartAsync();
        var set = CommitWire.Insert("after-fail");

        var answer = await CommitWire.CommitAsync(host, set);

        var entry = Assert.Single(answer.Entries);
        Assert.Equal(SpoRemoteEntryStatus.Saved, entry.Status);
        Assert.Equal("server:after-fail", CommitWire.Value(entry.Row!, CommitWire.NoteField, typeof(string)));
        // The whole current row, as the marker's answer reads it back (a direct answer carries only what the server set).
        Assert.Equal("after-fail", CommitWire.Value(entry.Row!, CommitWire.NameField, typeof(string)));
        Assert.Equal(1, await CommitWire.CountOrdersAsync(host));
        Assert.False((await CommitWire.MarkerAsync(host, set.RequestId))!.Void);
    }

    [Fact]
    public async Task ACommitThatWritesNothingLeavesNoMarker()
    {
        await using var host = await TestServerHost.StartAsync();
        var seeded = await CommitWire.SeedAsync(host, "same");

        var set = CommitWire.Of(new SpoChangeUpdate
        {
            // No fields: a field sent with its stored value is written (card P1.F26.28).
            Entity = MiddleTierModel.OrderId, Key = SpoWireValue.From(seeded.Id), Version = 1, Fields = [],
        });
        var answer = await CommitWire.CommitAsync(host, set);

        Assert.Equal(SpoRemoteEntryStatus.Unchanged, Assert.Single(answer.Entries).Status);
        Assert.Null(await CommitWire.MarkerAsync(host, set.RequestId));
    }

    [Fact]
    public async Task ARequestIdHeaderOtherThanTheChangeSetsIsMalformedAndNothingIsWritten()
    {
        await using var host = await TestServerHost.StartAsync();
        var set = CommitWire.Insert("a");

        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.CommitRoute, CommitWire.Body(set), requestId: Guid.CreateVersion7()));

        Assert.Equal((400, "SPO1200"), (status, error?.Code));
        Assert.Equal(0, await CommitWire.CountOrdersAsync(host));
        Assert.Equal(0, await CommitWire.CountMarkersAsync(host));
    }

    [Fact]
    public async Task AUserIdWithQuotesAndSemicolonsIsOnlyDataInTheMarkerKey()
    {
        await using var host = await TestServerHost.StartAsync();
        const string user = "o'brien\"; DROP TABLE spo_requests; --";
        var set = CommitWire.Insert("a");

        await CommitWire.CommitAsync(host, set, user);
        var repeat = await CommitWire.CommitAsync(host, set, user);

        Assert.Equal(SpoRemoteEntryStatus.Saved, repeat.Entries[0].Status);
        Assert.Equal(1, await CommitWire.CountOrdersAsync(host));
        Assert.NotNull(await CommitWire.MarkerAsync(host, set.RequestId, user));
        Assert.Null(await CommitWire.MarkerAsync(host, set.RequestId, "o'brien"));
    }

    [Fact]
    public async Task UsersDifferingOnlyInCaseHaveSeparateMarkersForTheSameRequestId()
    {
        await using var host = await TestServerHost.StartAsync();
        var set = CommitWire.Insert("mine");
        await CommitWire.CommitAsync(host, set, "Bob");

        Assert.Equal(SpoRemoteOutcomeStatus.Voided, (await CommitWire.OutcomeAsync(host, set.RequestId, user: "bob")).Status);
        Assert.Equal(SpoRemoteOutcomeStatus.NotCommitted, (await CommitWire.OutcomeAsync(host, set.RequestId, user: "bob")).Status);
        Assert.False((await CommitWire.MarkerAsync(host, set.RequestId, "Bob"))!.Void);
        Assert.True((await CommitWire.MarkerAsync(host, set.RequestId, "bob"))!.Void);
        Assert.Equal(2, await CommitWire.CountMarkersAsync(host));
    }

    [Fact]
    public async Task AUserIdLongerThan256CharactersHasAMarker()
    {
        // The audit stamp column of an application row takes 250 characters, so a row is committed with the longest user it holds; the marker has
        // no such limit, which the outcome route (no stamps) shows with a user of 300.
        await using var host = await TestServerHost.StartAsync();
        var committer = new string('u', 250);
        var set = CommitWire.Insert("long");
        await CommitWire.CommitAsync(host, set, committer);
        var repeat = await CommitWire.CommitAsync(host, set, committer);
        Assert.Equal(SpoRemoteEntryStatus.Saved, repeat.Entries[0].Status);
        Assert.Equal(1, await CommitWire.CountOrdersAsync(host));

        var user = new string('v', 300);
        var other = Guid.CreateVersion7();
        Assert.Equal(SpoRemoteOutcomeStatus.Voided, (await CommitWire.OutcomeAsync(host, other, user: user)).Status);
        Assert.Equal(SpoRemoteOutcomeStatus.NotCommitted, (await CommitWire.OutcomeAsync(host, other, user: user)).Status);
        Assert.True((await CommitWire.MarkerAsync(host, other, user))!.Void);
    }
}
