using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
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
        const int Rows = 80_000; // more than the network buffers hold, so the server is still sending when its session ends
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

        Assert.True(failure is SpoTransientException, $"{read} of {Rows} rows, then {failure?.ToString() ?? "a normal end"}");
        Assert.InRange(read, 1, Rows - 1);
        Assert.Equal(Rows, reader.Query<CrNote>().Count());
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

    private static readonly SpoSqlOptions Accept = new() { AcceptNotEnforcedReadOnly = true };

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

    private Opened Source(bool fromModel, bool audit = false)
    {
        var provider = NamedProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        if (!fromModel)
        {
            var builder = new SpoModelBuilder().AddModule<CommitRetryModule>();
            if (audit)
                builder.UseAudit(SpoAuditLevel.Changes, static options => options.NoSeals());
            var factory = SpoDataLayers.Create(d => d.Default(builder.Define(), provider, connectionString, options =>
            {
                if (audit)
                    options.UseAuditAccess(new ReadAccess());
            }));
            return new(() => factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(user => user.UserId = "reader") }), factory);
        }
        var model = new SpoModelBuilder().AddModule<CommitRetryModule>().Build(provider);
        return new(() => connectionString is null ? model.OpenObjectSpace() : model.OpenObjectSpace(connectionString), null);
    }
}
