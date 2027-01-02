using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Shared;

/// <summary>
/// The server ends the session of an open ObjectSpace, as a restart or a failover does. The call that meets it fails with SPO1260; the next call of
/// the same ObjectSpace works on a new connection, without any automatic retry switched on. Linked into the test projects of the database servers.
/// </summary>
public abstract class LostConnectionCases(ProviderFixture fixture) : ConformanceTests(fixture)
{
    /// <summary>The name the ObjectSpace's connections carry on the server.</summary>
    protected string Application { get; } = "spo-lost-" + Guid.NewGuid().ToString("N")[..12];

    protected abstract ISpoProvider NamedProvider();

    /// <summary>Ends every session named <see cref="Application"/> and returns once the server no longer lists them.</summary>
    protected abstract void EndSessions();

    public static TheoryData<string, bool, bool> Calls()
    {
        var data = new TheoryData<string, bool, bool>();
        foreach (var call in new[] { "read", "get", "bulk", "raw", "nested", "rawread", "stream", "reload", "refresh", "key", "linked", "audit" })
            foreach (var async in new[] { false, true })
                foreach (var fromModel in new[] { false, true })
                    if (call != "audit" || !fromModel) // the access to the audit trail is registered on a data layer
                        data.Add(call, async, fromModel);
        return data;
    }

    [ConformanceTheory]
    [MemberData(nameof(Calls))]
    public async Task TheCallAfterALostConnectionWorks(string call, bool async, bool fromModel)
    {
        using var source = Source(fromModel, audit: call == "audit");
        await using var space = source.Open();
        var note = space.CreateObject<CrNote>();
        note.Name = "note";
        space.CommitChanges();
        await using var nested = space.CreateNestedObjectSpace();
        Assert.Equal(1, nested.Query<CrNote>().Count());
        EndSessions();

        await Assert.ThrowsAsync<SpoTransientException>(() => Call(call, async, space, nested, note.Id));

        Assert.Equal(1, await Call(call, async, space, nested, note.Id));
        Assert.Equal(1, nested.Query<CrNote>().Count());
        Assert.Equal(1, space.Query<CrNote>().Count());
    }

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ABlockWithARetryRunsAgainOnANewConnection(bool async, bool fromModel)
    {
        using var source = Source(fromModel);
        await using var space = source.Open();
        var runs = 0;
        void Body()
        {
            var note = space.CreateObject<CrNote>();
            note.Name = "note";
            space.CommitChanges();
            if (++runs == 1)
                EndSessions();
            _ = space.Query<CrNote>().Count();
        }

        var options = new SpoTransactionOptions { Retries = 1 };
        if (async)
            await space.ExecuteInTransactionAsync(_ => { Body(); return Task.CompletedTask; }, options);
        else
            space.ExecuteInTransaction(_ => Body(), options);

        Assert.Equal(2, runs);
        Assert.Equal(1, space.Query<CrNote>().Count());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStreamThatLosesItsConnectionMidwayFailsAndTheNextCallWorks(bool async)
    {
        using var source = Source(fromModel: false);
        await using var space = source.Open();
        const int Rows = 80_000; // more than the network buffers usually hold, so the server is still sending when its session ends
        for (var i = 0; i < Rows; i++)
            space.CreateObject<CrNote>().Name = new string('x', 40);
        space.CommitChanges();
        await using var reader = source.Open();

        var read = 0;
        var failure = await Record.ExceptionAsync(async () =>
        {
            if (async)
            {
                await foreach (var _ in reader.Query<CrNote>().AsAsyncEnumerable())
                    if (++read == 1)
                        EndSessions();
            }
            else
                foreach (var _ in reader.Query<CrNote>().AsEnumerable())
                    if (++read == 1)
                        EndSessions();
        });

        if (failure is null)
        {
            // The buffers had grown enough to hold every row: a normal end is right only for the complete result.
            Assert.Equal(Rows, read);
            NextCallMeetsTheLossOrANewConnection(reader, Rows);
        }
        else
            Assert.True(failure is SpoTransientException, $"{read} of {Rows} rows, then {failure}");

        Assert.Equal(Rows, reader.Query<CrNote>().Count());
    }

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task TheSameSpaceRecoversFromTwoSeparateLosses(bool useAsync, bool fromModel)
    {
        using var source = Source(fromModel);
        await using var space = source.Open();
        space.CreateObject<CrNote>().Name = "once";
        await Save(space, useAsync);

        async Task<int> Read() => useAsync ? await space.Query<CrNote>().CountAsync() : space.Query<CrNote>().Count();

        Assert.Equal(1, await Read());
        EndSessions();
        await AssertConnectionLoss(async () => { await Read(); });
        Assert.Equal(1, await Read());
        EndSessions();
        await AssertConnectionLoss(async () => { await Read(); });
        Assert.Equal(1, await Read());
        Assert.Empty((await Save(space, useAsync)).Inserted);
    }

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LosingTheConnectionInsideASavepointRollsBackBothBlocks(bool useAsync, bool fromModel)
    {
        using var source = Source(fromModel);
        await using var space = source.Open();

        await AssertConnectionLoss(() => InBlock(space, useAsync, async () =>
        {
            space.CreateObject<CrNote>().Name = "outer";
            await Save(space, useAsync);
            await InBlock(space, useAsync, async () =>
            {
                space.CreateObject<CrNote>().Name = "inner";
                await Save(space, useAsync);
                EndSessions();
                // SQL Server has no wire command for releasing a savepoint. Both providers must observe the loss before COMMIT.
                if (useAsync)
                    await space.Query<CrNote>().CountAsync();
                else
                    space.Query<CrNote>().Count();
            });
        }));

        Assert.Equal(0, await space.Query<CrNote>().CountAsync());
        space.Rollback();
        space.CreateObject<CrNote>().Name = "recovered";
        Assert.Single((await Save(space, useAsync)).Inserted);
        await using var reader = source.Open();
        Assert.Equal(["recovered"], await reader.Query<CrNote>().Select(note => note.Name).ToListAsync());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARowLockAfterConnectionLossCanBeTakenInANewBlock(bool useAsync)
    {
        using var source = Source(fromModel: false);
        await using var space = source.Open();
        var note = space.CreateObject<CrNote>();
        note.Name = "locked";
        await Save(space, useAsync);
        var key = SpoKeyValue.FromGuid(note.Id);

        Task<CrNote?> Lock() => useAsync
            ? space.GetForUpdateAsync<CrNote>(key, SpoLockMode.Exclusive)
            : Task.FromResult(space.GetForUpdate<CrNote>(key, SpoLockMode.Exclusive));

        await AssertConnectionLoss(() => InBlock(space, useAsync, async () =>
        {
            EndSessions();
            await Lock();
        }));
        await InBlock(space, useAsync, async () => Assert.Equal("locked", (await Lock())?.Name));
        Assert.Equal(1, await space.Query<CrNote>().CountAsync());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADeferredValueLoadAfterConnectionLossCanBeRepeated(bool useAsync)
    {
        using var source = Source(fromModel: false, configure: builder => builder.AddModule<DelayedScanModule>());
        await using (var seed = source.Open())
        {
            var scan = seed.CreateObject<DlScan>(1);
            scan.Notes = "loaded";
            await Save(seed, useAsync);
        }
        await using var space = source.Open();
        var row = Assert.IsType<DlScan>(await space.GetObjectByKeyAsync<DlScan>(1));
        EndSessions();

        async Task<string?> Load()
        {
            if (useAsync)
                await space.LoadDelayedAsync(row, scan => scan.Notes);
            return row.Notes;
        }

        await AssertConnectionLoss(async () => { await Load(); });
        Assert.Equal("loaded", await Load());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADeferredReferenceLoadAfterConnectionLossCanBeRepeated(bool useAsync)
    {
        using var source = Source(fromModel: false, configure: builder => builder.AddModule<LazyModule>());
        Guid orderId;
        await using (var seed = source.Open())
        {
            var customer = seed.CreateObject<LzCustomer>();
            customer.Name = "customer";
            var order = seed.CreateObject<LzOrder>();
            order.Customer = customer;
            await Save(seed, useAsync);
            orderId = order.Id;
        }
        await using var space = source.Open();
        var row = Assert.IsType<LzOrder>(await space.GetObjectByKeyAsync<LzOrder>(orderId));
        EndSessions();

        async Task<string> Load()
        {
            if (useAsync)
                await space.LoadAsync(row, order => order.Customer);
            return row.Customer.Name;
        }

        await AssertConnectionLoss(async () => { await Load(); });
        Assert.Equal("customer", await Load());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheNextNumberCanBeSetOnceAfterConnectionLoss(bool useAsync)
    {
        using var source = Source(fromModel: false, configure: builder => builder.AddModule<SequentialModule>());
        await using var space = source.Open();
        Assert.Equal(0, await space.Query<SaInvoice>().CountAsync());
        var series = SaInvoice.NumberSeries("DEV1", 2026);
        async Task Set()
        {
            if (useAsync)
                await space.SetNextNumberAsync(series, 100);
            else
                space.SetNextNumber(series, 100);
        }

        EndSessions();
        await AssertConnectionLoss(Set);
        Assert.Equal(0, await space.Query<SaInvoice>().CountAsync());
        await Set();
        var invoice = space.CreateObject<SaInvoice>();
        (invoice.DeviceCode, invoice.Year, invoice.Status, invoice.Kind) = ("DEV1", 2026, 2, SaKind.Sale);
        Assert.Single((await Save(space, useAsync)).Inserted);
        await using var reader = source.Open();
        Assert.Equal(100L, Assert.Single(await reader.Query<SaInvoice>().ToListAsync()).Number);
    }

    [ConformanceTheory]
    [InlineData("scan")]
    [InlineData("purge preview")]
    [InlineData("clean")]
    [InlineData("move")]
    public async Task FileMaintenanceReportsConnectionLossAndCanBeRepeated(string operation)
    {
        var provider = NamedProvider();
        var definition = new SpoModelBuilder().AddModule<FoModule>()
            .UseFileStorage<FcStores>(files => files.AddDatabase(FcStores.Main).Add(FcStores.Other, new FcStore()).Default(FcStores.Main))
            .Define();
        using var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, options => options.AllowSystemObjectSpace = true));
        await using var space = factory.CreateSystemObjectSpace("test file maintenance");

        async Task<long> Maintain()
        {
            switch (operation)
            {
                case "scan":
                    return (await space.Files.FindOrphanFileRowsAsync()).Count;
                case "purge preview":
                    return (await space.Files.PurgeOrphanFileRowsAsync()).Count;
                case "clean":
                    var cleaned = await space.Files.CleanupOrphanFilesAsync();
                    Assert.Empty(cleaned.Errors);
                    return cleaned.DatabaseContentRemoved;
                case "move":
                    var moved = await space.Files.MoveFilesAsync(FcStores.Main, FcStores.Other);
                    Assert.Empty(moved.Errors);
                    return moved.Moved;
                default:
                    throw new ArgumentOutOfRangeException(nameof(operation));
            }
        }

        Assert.Equal(0, await Maintain());
        EndSessions();
        await AssertConnectionLoss(async () => { await Maintain(); });
        Assert.Equal(0, await Maintain());
    }

    [ConformanceFact]
    public async Task AKeyCheckCanBeRepeatedAfterConnectionLoss()
    {
        var trace = new EndFirstCommand(EndSessions);
        var tenant = Guid.NewGuid();
        using var factory = PrivacyFactory(trace);
        await SeedSubject(factory, tenant);
        trace.Armed = true;

        await AssertConnectionLoss(() => factory.Keys.CheckKeysAsync(tenant, "check test keys"));
        Assert.True(trace.Ended);
        var report = await factory.Keys.CheckKeysAsync(tenant, "check test keys");
        Assert.True(report.IsClean);
        Assert.Equal(1, report.ValuesChecked);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASubjectExportCanBeRepeatedAfterConnectionLoss(bool useAsync)
    {
        var trace = new EndFirstCommand(EndSessions);
        var tenant = Guid.NewGuid();
        using var factory = PrivacyFactory(trace);
        var key = SpoKeyValue.FromGuid(await SeedSubject(factory, tenant));
        await using var space = factory.CreateSystemObjectSpace("export test subject", SpoTenantScope.ForTenant(tenant));
        trace.Armed = true;

        Task<SpoSubjectExport> Export() => useAsync
            ? space.PersonalData.ExportSubjectAsync<SrchPerson>(key)
            : Task.FromResult(space.PersonalData.ExportSubject<SrchPerson>(key));

        await AssertConnectionLoss(Export);
        Assert.True(trace.Ended);
        var export = await Export();
        Assert.Equal(key, export.Key);
        Assert.Equal(1, export.RowCount);
        Assert.Single(await space.Audit.Query().ByKind(SpoAuditKind.PrivacyExport).ToListAsync());
    }

    private ISpoObjectSpaceFactory PrivacyFactory(ISpoTrace trace)
    {
        var provider = NamedProvider();
        var definition = new SpoModelBuilder().AddModule<SrchModule>().UseTenantMode().UseTrace(trace)
            .UseAudit(SpoAuditLevel.Changes, options => options.NoSeals()).Define();
        return SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, options =>
            {
                options.AllowSystemObjectSpace = true;
                options.UseTenantKeys(new TestRoot());
            }));
    }

    private static async Task<Guid> SeedSubject(ISpoObjectSpaceFactory factory, Guid tenant)
    {
        await using var space = factory.CreateSystemObjectSpace("seed test subject", SpoTenantScope.ForTenant(tenant));
        var subject = space.CreateObject<SrchPerson>();
        subject.Name = "subject";
        subject.Email = "subject@example.invalid";
        await space.CommitChangesAsync();
        return subject.Id;
    }

    private sealed class TestRoot : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => [.. Enumerable.Range(31, 32).Select(value => (byte)value)];

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(GetRootKey(tenantId));
    }

    private sealed class EndFirstCommand(Action end) : ISpoTrace
    {
        public bool Armed { get; set; }
        public bool Ended { get; private set; }
        public bool IsActive => Armed;

        public void CommandStart(SpoTraceCommand command)
        {
            if (!Armed)
                return;
            Armed = false;
            end();
            Ended = true;
        }

        public void FirstRow(SpoTraceCommand command) { }
        public void CommandFinish(SpoTraceCommand command) { }
        public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception) { }
        public void Message(SpoTraceEvent id, string message) { }
    }

    private static async Task AssertConnectionLoss(Func<Task> call) =>
        Assert.Equal("SPO1260", (await Assert.ThrowsAsync<SpoTransientException>(call)).Code);

    private static Task<SpoCommitResult> Save(ISpoObjectSpace space, bool useAsync) =>
        useAsync ? space.CommitChangesAsync() : Task.FromResult(space.CommitChanges());

    private static Task InBlock(ISpoObjectSpace space, bool useAsync, Func<Task> body)
    {
        if (useAsync)
            return space.ExecuteInTransactionAsync(_ => body());
        // All operations in the supplied synchronous test body finish before it returns.
        space.ExecuteInTransaction(_ => body().GetAwaiter().GetResult());
        return Task.CompletedTask;
    }

    private static async Task<int> Call(string call, bool async, ISpoObjectSpace space, ISpoObjectSpace nested, Guid id) => call switch
    {
        "read" => async ? await space.Query<CrNote>().CountAsync() : space.Query<CrNote>().Count(),
        "get" => (async ? await space.Query<CrNote>().Where(x => x.Id == id).ToListAsync() : space.Query<CrNote>().Where(x => x.Id == id).ToList()).Count,
        "bulk" => async
            ? await space.Query<CrNote>().ExecuteUpdateAsync(set => set.Set(x => x.Name, "changed"))
            : space.Query<CrNote>().ExecuteUpdate(set => set.Set(x => x.Name, "changed")),
        "raw" => async
            ? await space.ExecuteSqlAsync($"UPDATE {SpoSql.Table<CrNote>()} SET {SpoSql.Identifier("Name")} = {"raw"}")
            : space.ExecuteSql($"UPDATE {SpoSql.Table<CrNote>()} SET {SpoSql.Identifier("Name")} = {"raw"}"),
        "rawread" => (async
            ? await space.SqlQuery<int>($"SELECT COUNT(*) FROM {SpoSql.Table<CrNote>()}", Accept).ToListAsync()
            : space.SqlQuery<int>($"SELECT COUNT(*) FROM {SpoSql.Table<CrNote>()}", Accept).ToList())[0],
        "stream" => async ? await CountAsync(space.Query<CrNote>().AsAsyncEnumerable()) : space.Query<CrNote>().AsEnumerable().Count(),
        "reload" => await Reload(async, space, space.GetObjectByKey<CrNote>(id)!),
        "refresh" => await Refresh(async, space),
        "key" => (async ? await space.GetObjectByKeyAsync<CrNote>(Guid.NewGuid()) : space.GetObjectByKey<CrNote>(Guid.NewGuid())) is null ? 1 : 0,
        "audit" => (async ? await space.Audit.ForObjectAsync(space.GetObjectByKey<CrNote>(id)!) : space.Audit.ForObject(space.GetObjectByKey<CrNote>(id)!)).Count,
        "linked" => await Linked(async, space),
        _ => async ? await nested.Query<CrNote>().CountAsync() : nested.Query<CrNote>().Count(),
    };

    // After a read that got every row, the driver may already know that its connection is gone (the end of the read's transaction met it): then
    // the next call runs on a new connection. Otherwise that call is the one that meets the loss.
    private static void NextCallMeetsTheLossOrANewConnection(ISpoObjectSpace space, int rows)
    {
        var count = -1;
        var failure = Record.Exception(() => count = space.Query<CrNote>().Count());
        Assert.True(failure is SpoTransientException || (failure is null && count == rows), $"{count} of {rows} rows, {failure}");
    }

    private static readonly SpoSqlOptions Accept = new() { AcceptNotEnforcedReadOnly = true };

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARawReadInterruptedWhileBufferingNeverReturnsPartialRows(bool enumerate)
    {
        const int rows = 80_000;
        var trace = new EndRawReadOnFirstRow(EndSessions);
        var definition = new SpoModelBuilder().AddModule<CommitRetryModule>().UseTrace(trace).Define();
        var provider = NamedProvider();
        using var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString));

        await using (var seed = factory.CreateObjectSpace())
        {
            var name = new string('x', 40);
            for (var i = 0; i < rows; i++)
                seed.CreateObject<CrNote>().Name = name;
            seed.CommitChanges();
        }

        await using var reader = factory.CreateObjectSpace();
        var query = reader.SqlQuery<string>($"SELECT {SpoSql.Column<CrNote>(note => note.Name)} FROM {SpoSql.Table<CrNote>()}", Accept);
        trace.Armed = true;
        var seen = 0;
        var failure = await Record.ExceptionAsync(async () =>
        {
            if (enumerate)
            {
                await foreach (var _ in query.AsAsyncEnumerable())
                    seen++;
            }
            else
                seen = query.ToList().Count;
        });

        Assert.Null(trace.StopFailure);
        Assert.True(trace.ReachedFirstRow);
        if (failure is null)
        {
            // Every row was already in the network buffers when the session ended: a normal end is right only for the complete result.
            Assert.Equal(rows, seen);
            NextCallMeetsTheLossOrANewConnection(reader, rows);
        }
        else
        {
            Assert.Equal(SpoTransientException.ErrorCode, Assert.IsType<SpoTransientException>(failure).Code);
            Assert.Equal(0, seen);
        }

        Assert.Equal(rows, reader.Query<CrNote>().Count());
    }

    private sealed class EndRawReadOnFirstRow(Action stop) : ISpoTrace
    {
        public bool IsActive => Armed && !ReachedFirstRow;
        public bool Armed { get; set; }
        public bool ReachedFirstRow { get; private set; }
        public Exception? StopFailure { get; private set; }

        public void CommandStart(SpoTraceCommand command) { }

        public void FirstRow(SpoTraceCommand command)
        {
            if (ReachedFirstRow || command.Operation != SpoTraceOperation.Raw)
                return;
            ReachedFirstRow = true;
            try
            {
                stop();
            }
            catch (Exception failure)
            {
                // A trace callback's exception is swallowed by the trace sink. Check explicitly that ending the session worked.
                StopFailure = failure;
            }
        }

        public void CommandFinish(SpoTraceCommand command) { }

        public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception) { }

        public void Message(SpoTraceEvent id, string message) { }
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LosingTheConnectionBetweenFilePiecesFailsInsteadOfEndingTheStream(bool useAsync)
    {
        const int pieceLength = 1 << 20;
        var bytes = new byte[2 * pieceLength + 17];
        new Random(57).NextBytes(bytes);
        var definition = new SpoModelBuilder().AddModule<FoModule>()
            .UseFileStorage<FcStores>(stores => stores.AddDatabase(FcStores.Main).Default(FcStores.Main))
            .Define();
        var provider = NamedProvider();
        using var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString));

        Guid id;
        await using (var seed = factory.CreateObjectSpace())
        {
            var card = seed.CreateObject<FoCard>();
            card.Name = "streamed attachment";
            using var content = new MemoryStream(bytes, writable: false);
            var attachment = await SpoFileBase.CreateFromStreamAsync<FoAttachment>(seed, content, "stream.bin", CancellationToken.None);
            attachment.Card = card;
            await seed.CommitChangesAsync();
            id = attachment.Id;
        }

        await using var reader = factory.CreateObjectSpace();
        var file = (await reader.GetObjectByKeyAsync<FoAttachment>(id))!;
        await using (var stream = useAsync ? await file.OpenReadAsync() : file.OpenRead())
        {
            var prefix = new byte[pieceLength];
            if (useAsync)
                await stream.ReadExactlyAsync(prefix);
            else
                stream.ReadExactly(prefix);
            Assert.Equal(bytes[..pieceLength], prefix);

            // There is no live data reader between pieces. The next call must report the lost session, not EOF.
            EndSessions();
            var failure = useAsync
                ? await Assert.ThrowsAsync<SpoTransientException>(() => stream.ReadExactlyAsync(new byte[1]).AsTask())
                : Assert.Throws<SpoTransientException>(() => stream.ReadByte());
            Assert.Equal(SpoTransientException.ErrorCode, failure.Code);
            Assert.Equal(pieceLength, stream.Position);
        }

        await using var recovered = await file.OpenReadAsync();
        using var read = new MemoryStream();
        await recovered.CopyToAsync(read);
        Assert.Equal(bytes, read.ToArray());
    }

    private static async Task<int> CountAsync<T>(IAsyncEnumerable<T> rows)
    {
        var count = 0;
        await foreach (var _ in rows)
            count++;
        return count;
    }

    private static async Task<int> Reload(bool async, ISpoObjectSpace space, CrNote note)
    {
        if (async)
            await space.ReloadObjectAsync(note);
        else
            space.ReloadObject(note);
        return 1;
    }

    private static async Task<int> Refresh(bool async, ISpoObjectSpace space)
    {
        if (async)
            await space.RefreshAsync();
        else
            space.Refresh();
        return 1;
    }

    private static async Task<int> Linked(bool async, ISpoObjectSpace space)
    {
        await using var linked = space.CreateNonPersistentObjectSpace();
        return async ? await linked.Query<CrNote>().CountAsync() : linked.Query<CrNote>().Count();
    }

    private sealed class ReadAccess : ISpoAuditAccess, ISpoSynchronousAuditAccess
    {
        public bool IsAllowed(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken) =>
            permission == SpoAuditPermission.Read;

        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) =>
            Task.FromResult(IsAllowed(context, permission, cancellationToken));
    }

    private sealed record Opened(Func<ISpoObjectSpace> Open, IDisposable? Owner) : IDisposable
    {
        public void Dispose() => Owner?.Dispose();
    }

    private Opened Source(bool fromModel, bool audit = false, Action<SpoModelBuilder>? configure = null)
    {
        var provider = NamedProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        var builder = new SpoModelBuilder().AddModule<CommitRetryModule>();
        configure?.Invoke(builder);
        if (!fromModel)
        {
            if (audit)
                builder.UseAudit(SpoAuditLevel.Changes, static options => options.NoSeals());
            var factory = SpoDataLayers.Create(d => d.Default(builder.Define(), provider, connectionString, options =>
            {
                if (audit)
                    options.UseAuditAccess(new ReadAccess());
            }));
            return new(() => factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(user => user.UserId = "reader") }), factory);
        }
        var model = builder.Build(provider);
        return new(() => connectionString is null ? model.OpenObjectSpace() : model.OpenObjectSpace(connectionString), null);
    }
}
