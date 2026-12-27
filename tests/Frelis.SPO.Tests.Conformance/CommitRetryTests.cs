using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>What the hooks of the commit-retry entities saw, per test (an async-local list, so parallel tests never share it).</summary>
public static class CrScript
{
    private static readonly AsyncLocal<List<string>?> Current = new();

    public static List<string> Now => Current.Value ??= [];

    public static void Reset() => Current.Value = [];
}

[SpoEntity("4f6c2a10-7e3b-4c55-9a1d-2b8e0c7d5a01")]
public partial class CrItem : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    protected override void OnSavingServer(SpoSavingContext save) => CrScript.Now.Add("server " + Name);

    protected override void OnSaved() => CrScript.Now.Add("saved " + Name);
}

/// <summary>A class without hooks, so a bulk call may change its rows.</summary>
[SpoEntity("4f6c2a10-7e3b-4c55-9a1d-2b8e0c7d5a04")]
public partial class CrNote : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>A parent whose key the database generates, with a sequential number, stamps and a version.</summary>
[SpoDatabaseKey]
[SpoEntity("4f6c2a10-7e3b-4c55-9a1d-2b8e0c7d5a02")]
public partial class CrParent : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoSequential] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    protected override void OnSavingServer(SpoSavingContext save) =>
        CrScript.Now.Add(string.Create(CultureInfo.InvariantCulture, $"server parent id={Id} number={Number}"));

    protected override void OnSaved() => CrScript.Now.Add("saved parent");
}

/// <summary>A child whose key the database generates, referring to a new parent: its row needs the parent's final key.</summary>
[SpoDatabaseKey]
[SpoEntity("4f6c2a10-7e3b-4c55-9a1d-2b8e0c7d5a03")]
public partial class CrChild : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("CrChild-Parent")] public partial CrParent? Parent { get; set; }
}

public sealed class CommitRetryModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CrItem.SpoMetadata, CrNote.SpoMetadata];
}

public sealed class CommitRetryKeyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CrParent.SpoMetadata, CrChild.SpoMetadata];
}

/// <summary>
/// The retry of a whole commit after a transient error (card P1.F23.6, D-120 (2)): only when nothing can have been committed, on a new connection,
/// from the start of the commit's transaction with the same pending set, and with the objects put back to the state of a failed commit between
/// attempts. The faults are injected where a connection would raise them, with the provider's real error type; the back-off runs on an injected
/// clock, so nothing sleeps.
/// </summary>
public abstract class CommitRetryTests : ConformanceTests
{
    /// <summary>A text no event may carry: it is in the provider exception's own message.</summary>
    protected const string Marker = "secret-retry-text-71ab";

    private readonly RecordingTrace trace = new();
    private readonly RetryClock clock = new();
    private readonly List<string> log = [];
    private Func<string, Exception?>? fault;
    private int inserts;

    protected CommitRetryTests(ProviderFixture fixture) : base(fixture) => CrScript.Reset();

    /// <summary>The provider's error for a connection that dropped in the middle of a statement.</summary>
    protected abstract Exception LostConnection();

    /// <summary>The provider's error for a server that refused the connection before anything was sent; null when the provider has none.</summary>
    protected virtual Exception? RefusedConnection() => null;

    // A clock that never waits: each timer moves the time by its due time and fires at once, unless the test holds it.
    private sealed class RetryClock : TimeProvider
    {
        private long now;
        private readonly List<TimeSpan> pauses = [];

        public bool Hold { get; set; }

        public Action? OnPause { get; set; }

        public IReadOnlyList<TimeSpan> Pauses
        {
            get
            {
                lock (pauses)
                    return [.. pauses];
            }
        }

        public override long GetTimestamp() => Interlocked.Read(ref now);

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (pauses)
                pauses.Add(dueTime);
            Interlocked.Add(ref now, dueTime.Ticks);
            OnPause?.Invoke();
            if (!Hold)
                callback(state);
            return new NoTimer();
        }

        private sealed class NoTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    // The fault wrapper hides the provider's marker interfaces; these keep the two the model asks for (generated keys, microsecond times).
    private class KeyedFaultProvider(ISpoProvider inner, Action? beforeCommit, Action? onBegin, Action<string>? onWrite, Action<string, int>? onRows)
        : CommitFaultProvider(inner, beforeCommit, onBegin: onBegin, onWrite: onWrite, onRows: onRows), IDatabaseKeyProvider
    {
        public bool GeneratesKeyInTenantMode { get; } = ((IDatabaseKeyProvider)inner).GeneratesKeyInTenantMode;
    }

    private sealed class KeyedMicrosecondFaultProvider(ISpoProvider inner, Action? beforeCommit, Action? onBegin, Action<string>? onWrite, Action<string, int>? onRows)
        : KeyedFaultProvider(inner, beforeCommit, onBegin, onWrite, onRows), IMicrosecondTimestamps;

    /// <summary>Whether the provider can generate keys; the tests of generated keys need it.</summary>
    private bool GeneratesKeys => Db.CreateProvider() is IDatabaseKeyProvider;

    private ISpoObjectSpaceFactory KeyFactory() => Factory(keys: true);

    private ISpoObjectSpaceFactory Factory(int? maxRetries = 3, TimeSpan? baseDelay = null, bool keys = false)
    {
        var builder = new SpoModelBuilder().UseTrace(trace).UseTimeProvider(clock);
        var definition = (keys ? builder.AddModule<CommitRetryKeyModule>() : builder.AddModule<CommitRetryModule>()).Define();
        var inner = Db.CreateProvider();
        Action beforeCommit = () => Step("commit");
        Action onBegin = () =>
        {
            inserts = 0;
            Step("begin");
        };
        Action<string> onWrite = statement =>
        {
            if (statement.StartsWith("insert", StringComparison.Ordinal))
                Step("insert" + (++inserts).ToString(CultureInfo.InvariantCulture));
            else if (statement.StartsWith("update", StringComparison.Ordinal))
                Step("update");
        };
        Action<string, int> onRows = (kind, _) =>
        {
            // Also what makes the connection the typed row connection, the one whose dialect maps the provider's errors.
            if (kind == "insert")
                Step("insert" + (++inserts).ToString(CultureInfo.InvariantCulture));
            else
                Step(kind);
        };
        ISpoProvider provider = !keys ? CommitFaultProvider.Wrap(inner, beforeCommit: beforeCommit, onBegin: onBegin, onWrite: onWrite, onRows: onRows)
            : inner is IMicrosecondTimestamps ? new KeyedMicrosecondFaultProvider(inner, beforeCommit, onBegin, onWrite, onRows)
            : new KeyedFaultProvider(inner, beforeCommit, onBegin, onWrite, onRows);
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        return SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o =>
        {
            if (maxRetries is { } max)
                o.RetryOnTransientError(max, baseDelay ?? TimeSpan.FromMilliseconds(100));
        }));
    }

    private void Step(string step)
    {
        if (fault is null)
            return; // not armed: the schema and the seeding are not part of the script
        log.Add(step);
        if (fault(step) is { } error)
            throw error;
    }

    // Fails the given step of the first attempts only.
    private void FailAt(string step, int times = 1, Func<Exception>? error = null)
    {
        var left = times;
        fault = s =>
        {
            if (s != step || left == 0)
                return null;
            left--;
            return (error ?? LostConnection)();
        };
    }

    private int Attempts => log.Count(static s => s == "begin");

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), CultureInfo.InvariantCulture);

    private static void Warm(ISpoObjectSpaceFactory factory, bool keys = false)
    {
        // The first open creates the schema; the tests start behind it.
        using var space = factory.CreateObjectSpace();
        _ = keys ? space.Query<CrParent>().Count() : space.Query<CrItem>().Count();
    }

    private static CrItem Item(ISpoObjectSpace space, string name)
    {
        var item = space.CreateObject<CrItem>();
        item.Name = name;
        return item;
    }

    private IReadOnlyList<string> RetryEvents() =>
        [.. trace.Entries.Where(static e => e.Id == SpoTraceEvent.RetryAttempt).Select(static e => e.Message ?? "")];

    [ConformanceFact]
    public void ACommitThatFailsBeforeCommitIsSentIsRetriedAndEachRowIsWrittenOnce()
    {
        using var factory = Factory();
        Warm(factory);
        using var space = factory.CreateObjectSpace();
        Item(space, "a");
        Item(space, "b");
        FailAt("insert1");

        var result = space.CommitChanges();

        Assert.Equal(2, result.Inserted.Count);
        Assert.Equal(2, Attempts);
        Assert.Equal(2L, Count("CrItem")); // counted outside FrankenSPO, on another connection
        // The server hooks ran in each attempt; the hooks behind the commit once, after the attempt that succeeded.
        Assert.Equal(["server a", "server b", "server a", "server b", "saved a", "saved b"], CrScript.Now);
        Assert.Single(clock.Pauses);
        var message = Assert.Single(RetryEvents());
        Assert.Contains("SPO1260", message, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, message, StringComparison.Ordinal);
        Assert.Empty(space.ModifiedObjects);
    }

    [ConformanceFact]
    public async Task AnAsyncCommitWhoseTransactionCouldNotStartIsRetriedOnANewConnection()
    {
        using var factory = Factory();
        Warm(factory);
        await using var space = factory.CreateObjectSpace();
        Item(space, "a");
        FailAt("begin");

        var result = await space.CommitChangesAsync();

        Assert.Single(result.Inserted);
        Assert.Equal(2, Attempts);
        Assert.Equal(1L, Count("CrItem"));
        Assert.Equal(["server a", "saved a"], CrScript.Now); // the failed attempt never reached its server phase
    }

    [ConformanceFact]
    public void BetweenAttemptsGeneratedKeysNumbersAndStampsReturnSoTheRetryWritesEachRowOnceWithTheFinalKeyAndNoGap()
    {
        if (!GeneratesKeys)
            return; // this provider cannot generate keys
        using var factory = KeyFactory();
        Warm(factory, keys: true);
        using var space = factory.CreateObjectSpace();
        var parent = space.CreateObject<CrParent>();
        parent.Name = "p";
        var child = space.CreateObject<CrChild>();
        (child.Name, child.Parent) = ("c", parent);
        // The parent's insert has run and returned its key, the number is taken; the child's insert, the last statement, fails.
        FailAt("insert2");

        space.CommitChanges();

        Assert.Equal(2, Attempts);
        // The second attempt saw the state of a failed commit: key-pending again (Id 0) and the number taken once more from the rolled-back counter.
        Assert.Equal(["server parent id=0 number=1", "server parent id=0 number=1", "saved parent"], CrScript.Now);
        Assert.Equal(1L, Count("CrParent"));
        Assert.Equal(1L, Count("CrChild"));
        Assert.True(parent.Id > 0);
        Assert.Same(parent, child.Parent);
        var id = parent.Id.ToString(CultureInfo.InvariantCulture);
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"CrChild\" WHERE \"Parent\" = {id}"), CultureInfo.InvariantCulture));
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar($"SELECT \"Number\" FROM \"CrParent\" WHERE \"Id\" = {id}"), CultureInfo.InvariantCulture));
        Assert.Equal(1L, parent.Number);
        Assert.Equal(1L, parent.Version);
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar($"SELECT \"Version\" FROM \"CrParent\" WHERE \"Id\" = {id}"), CultureInfo.InvariantCulture));
        Assert.Equal(parent.CreatedAt, Db.ToUtc(Db.Scalar($"SELECT \"CreatedAt\" FROM \"CrParent\" WHERE \"Id\" = {id}")!), TimeSpan.FromMilliseconds(1));

        // No gap: the next number is 2.
        using var next = factory.CreateObjectSpace();
        var second = next.CreateObject<CrParent>();
        second.Name = "q";
        next.CommitChanges();
        Assert.Equal(2L, second.Number);
    }

    [ConformanceFact]
    public void AnUpdateThatFailsTransientlyIsRetriedWithItsStampsAndVersionRestored()
    {
        if (!GeneratesKeys)
            return; // this provider cannot generate keys
        using var factory = KeyFactory();
        Warm(factory, keys: true);
        int id;
        using (var seed = factory.CreateObjectSpace())
        {
            var created = seed.CreateObject<CrParent>();
            created.Name = "old";
            seed.CommitChanges();
            id = created.Id;
        }
        using var space = factory.CreateObjectSpace();
        var parent = space.GetObjectByKey<CrParent>(new SpoKeyValue(id))!;
        var (version, modified) = (parent.Version, parent.ModifiedAt);
        parent.Name = "new";
        FailAt("update");

        space.CommitChanges();

        Assert.Equal(2, Attempts);
        Assert.Equal(version + 1, parent.Version); // stepped once, not once per attempt
        Assert.True(parent.ModifiedAt >= modified);
        using var check = factory.CreateObjectSpace();
        var stored = check.GetObjectByKey<CrParent>(new SpoKeyValue(id))!;
        Assert.Equal(("new", version + 1), (stored.Name, stored.Version));
    }

    [ConformanceFact]
    public void ACommitThatWasNeverSentBecauseTheConnectionWasRefusedIsRetried()
    {
        if (RefusedConnection() is null)
            return; // this provider has no error that says "never sent"
        using var factory = Factory();
        Warm(factory);
        using var space = factory.CreateObjectSpace();
        Item(space, "a");
        FailAt("commit", error: () => RefusedConnection()!);

        space.CommitChanges();

        Assert.Equal(2, Attempts);
        Assert.Equal(1L, Count("CrItem"));
        Assert.Equal(["server a", "server a", "saved a"], CrScript.Now);
    }

    [ConformanceFact]
    public void AFailureDuringCommitOfUnknownOutcomeIsTheUncertainCommitAndIsNeverRetried()
    {
        using var factory = Factory();
        Warm(factory);
        using var space = factory.CreateObjectSpace();
        Item(space, "a");
        FailAt("commit");

        var error = Assert.Throws<SpoCommitUncertainException>(space.CommitChanges);

        Assert.Equal("SPO1014", error.Code);
        Assert.Equal(1, Attempts);
        Assert.Empty(clock.Pauses);
        Assert.Empty(RetryEvents());
        Assert.Throws<SpoObjectSpaceException>(space.CommitChanges); // the ObjectSpace is discarded
    }

    [ConformanceFact]
    public void ACommitInsideATransactionBlockIsNeverRetried()
    {
        using var factory = Factory();
        Warm(factory);
        using var space = factory.CreateObjectSpace();
        FailAt("insert1");

        Assert.ThrowsAny<Exception>(() => space.ExecuteInTransaction(_ =>
        {
            Item(space, "a");
            space.CommitChanges();
        }));

        Assert.Equal(1, Attempts);
        Assert.Empty(clock.Pauses);
        Assert.Equal(0L, Count("CrItem"));
    }

    [ConformanceFact]
    public void ACommitOnAnApplicationConnectionIsNeverRetried()
    {
        using var factory = Factory();
        Warm(factory);
        SpoModel model;
        using (var probe = factory.CreateObjectSpace())
            model = ((SpoObjectSpace)probe).Model;
        using var space = model.OpenOn(Db.OpenConnection(model.Provider), null, SpoSchemaMode.CheckOnly);
        Item(space, "a");
        FailAt("insert1");

        var error = Assert.Throws<SpoTransientException>(space.CommitChanges);

        Assert.Equal("SPO1260", error.Code);
        Assert.Equal(1, Attempts);
        Assert.Empty(clock.Pauses);
        Assert.Equal(0L, Count("CrItem"));
    }

    // A provider whose connections keep the set-based and raw write paths of the real one (the commit fault wrapper hides them) and can fail
    // the start of a transaction, where a bulk call and a raw write begin their own.
    internal class WriteFaultProvider(ISpoProvider inner, Action onBegin, Action<SpoQuery>? onQuery = null) : ISpoProvider
    {
        public string Name => inner.Name;

        public IReadOnlySet<SpoCapability> Capabilities => inner.Capabilities;

        public int MaxIdentifierLength => inner.MaxIdentifierLength;

        public int MaxParameters => inner.MaxParameters;

        public bool HasConnectionSource => inner.HasConnectionSource;

        public ISpoConnection Open() => new Connection(inner.Open(), onBegin, onQuery);

        public ISpoConnection Open(string connectionString) => new Connection(inner.Open(connectionString), onBegin, onQuery);
    }

    internal sealed class MicrosecondWriteFaultProvider(ISpoProvider inner, Action onBegin, Action<SpoQuery>? onQuery = null) : WriteFaultProvider(inner, onBegin, onQuery), IMicrosecondTimestamps;

    private sealed class Connection(ISpoConnection inner, Action onBegin, Action<SpoQuery>? onQuery) : ISpoConnection, IBulkConnection, IRawWriteConnection, ISqlDialectProvider
    {
        public ISqlDialect Dialect => ((ISqlDialectProvider)inner).Dialect;

        public void EnsureSchema(SchemaModel model, SpoSchemaMode mode) => inner.EnsureSchema(model, mode);

        public Task EnsureSchemaAsync(SchemaModel model, SpoSchemaMode mode, CancellationToken cancellationToken) => inner.EnsureSchemaAsync(model, mode, cancellationToken);

        public ISpoTransaction BeginTransaction()
        {
            onBegin();
            return inner.BeginTransaction();
        }

        public Task<ISpoTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
        {
            onBegin();
            return inner.BeginTransactionAsync(cancellationToken);
        }

        public ISpoTransaction BeginTransaction(SpoTransactionStart start)
        {
            onBegin();
            return inner.BeginTransaction(start);
        }

        public Task<ISpoTransaction> BeginTransactionAsync(SpoTransactionStart start, CancellationToken cancellationToken)
        {
            onBegin();
            return inner.BeginTransactionAsync(start, cancellationToken);
        }

        public IReadOnlyList<object?>? ReadRow(SchemaTable table, SpoKeyValue key) => inner.ReadRow(table, key);

        public Task<IReadOnlyList<object?>?> ReadRowAsync(SchemaTable table, SpoKeyValue key, CancellationToken cancellationToken) => inner.ReadRowAsync(table, key, cancellationToken);

        public IReadOnlyList<object?> Insert(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values) => inner.Insert(transaction, table, values);

        public Task<IReadOnlyList<object?>> InsertAsync(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values, CancellationToken cancellationToken) =>
            inner.InsertAsync(transaction, table, values, cancellationToken);

        public int Update(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion) =>
            inner.Update(transaction, table, key, changes, versionColumn, expectedVersion);

        public Task<int> UpdateAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn,
            long? expectedVersion, CancellationToken cancellationToken) => inner.UpdateAsync(transaction, table, key, changes, versionColumn, expectedVersion, cancellationToken);

        public int Delete(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn = null, long? expectedVersion = null) =>
            inner.Delete(transaction, table, key, versionColumn, expectedVersion);

        public Task<int> DeleteAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn, long? expectedVersion, CancellationToken cancellationToken) =>
            inner.DeleteAsync(transaction, table, key, versionColumn, expectedVersion, cancellationToken);

        public IReadOnlyList<IReadOnlyList<object?>> Query(SpoQuery query)
        {
            onQuery?.Invoke(query);
            return inner.Query(query);
        }

        public Task<IReadOnlyList<IReadOnlyList<object?>>> QueryAsync(SpoQuery query, CancellationToken cancellationToken)
        {
            onQuery?.Invoke(query);
            return inner.QueryAsync(query, cancellationToken);
        }

        public long Count(SpoQuery query) => inner.Count(query);

        public Task<long> CountAsync(SpoQuery query, CancellationToken cancellationToken) => inner.CountAsync(query, cancellationToken);

        public object? Aggregate(SpoQuery query, SpoAggregate aggregate, string column) => inner.Aggregate(query, aggregate, column);

        public Task<object?> AggregateAsync(SpoQuery query, SpoAggregate aggregate, string column, CancellationToken cancellationToken) =>
            inner.AggregateAsync(query, aggregate, column, cancellationToken);

        public bool Any(SpoQuery query) => inner.Any(query);

        public Task<bool> AnyAsync(SpoQuery query, CancellationToken cancellationToken) => inner.AnyAsync(query, cancellationToken);

        public int ExecuteBulk(ISpoTransaction transaction, BulkCommand command) => ((IBulkConnection)inner).ExecuteBulk(transaction, command);

        public Task<int> ExecuteBulkAsync(ISpoTransaction transaction, BulkCommand command, CancellationToken cancellationToken) =>
            ((IBulkConnection)inner).ExecuteBulkAsync(transaction, command, cancellationToken);

        public BulkOutcome ExecuteBulkReturning(ISpoTransaction transaction, BulkCommand command, int keep) => ((IBulkConnection)inner).ExecuteBulkReturning(transaction, command, keep);

        public Task<BulkOutcome> ExecuteBulkReturningAsync(ISpoTransaction transaction, BulkCommand command, int keep, CancellationToken cancellationToken) =>
            ((IBulkConnection)inner).ExecuteBulkReturningAsync(transaction, command, keep, cancellationToken);

        public int ExecuteRaw(ISpoTransaction transaction, IReadOnlyList<RawPart> parts) => ((IRawWriteConnection)inner).ExecuteRaw(transaction, parts);

        public Task<int> ExecuteRawAsync(ISpoTransaction transaction, IReadOnlyList<RawPart> parts, CancellationToken cancellationToken) =>
            ((IRawWriteConnection)inner).ExecuteRawAsync(transaction, parts, cancellationToken);

        public void Dispose() => inner.Dispose();

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [ConformanceFact]
    public void ABulkCallAndARawWriteAreNeverRetried()
    {
        var inner = Db.CreateProvider();
        Action onBegin = () => Step("begin");
        ISpoProvider provider = inner is IMicrosecondTimestamps ? new MicrosecondWriteFaultProvider(inner, onBegin) : new WriteFaultProvider(inner, onBegin);
        var definition = new SpoModelBuilder().AddModule<CommitRetryModule>().UseTrace(trace).UseTimeProvider(clock).Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o => o.RetryOnTransientError(3, TimeSpan.FromMilliseconds(100))));
        using (var seed = factory.CreateObjectSpace())
        {
            seed.CreateObject<CrNote>().Name = "a";
            seed.CommitChanges();
        }
        using var space = factory.CreateObjectSpace();

        FailAt("begin");
        var bulk = Record.Exception(() => space.Query<CrNote>().Where(x => x.Name == "a").ExecuteUpdate(s => s.Set(x => x.Name, "b")));
        Assert.True(bulk is SpoTransientException, bulk?.ToString());
        Assert.Equal(1, Attempts);

        log.Clear();
        FailAt("begin");
        var raw = Record.Exception(() => space.ExecuteSql($"UPDATE {SpoSql.Table<CrNote>()} SET {SpoSql.Identifier("Name")} = {"c"}"));
        Assert.True(raw is SpoTransientException, raw?.ToString());
        Assert.Equal(1, Attempts);

        Assert.Empty(clock.Pauses);
        Assert.Empty(RetryEvents());
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"CrNote\" WHERE \"Name\" = 'a'"), CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void AfterTheMaximumOfRetriesTheLastTransientErrorSurfaces()
    {
        using var factory = Factory(maxRetries: 2);
        Warm(factory);
        using var space = factory.CreateObjectSpace();
        Item(space, "a");
        FailAt("insert1", times: int.MaxValue);

        var error = Assert.Throws<SpoTransientException>(space.CommitChanges);

        Assert.Equal("SPO1260", error.Code);
        Assert.Equal(3, Attempts); // the first and two retries
        Assert.Equal(2, clock.Pauses.Count);
        Assert.Equal(2, RetryEvents().Count);
        Assert.Equal(0L, Count("CrItem"));
        // The objects are as a failed commit leaves them: the save can be repeated, and now it works.
        fault = null;
        space.CommitChanges();
        Assert.Equal(1L, Count("CrItem"));
    }

    [ConformanceFact]
    public void ThePerCallTimeoutCoversAllAttemptsAndEndsThemEarly()
    {
        // Pauses of at least 0.5 s, 1 s, 2 s: inside a 3 s timeout at most two of them fit.
        using var factory = Factory(maxRetries: 10, baseDelay: TimeSpan.FromSeconds(1));
        Warm(factory);
        using var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Timeout = TimeSpan.FromSeconds(3) });
        Item(space, "a");
        FailAt("insert1", times: int.MaxValue);

        Assert.Throws<SpoTransientException>(space.CommitChanges);

        Assert.InRange(clock.Pauses.Count, 1, 2);
        Assert.Equal(clock.Pauses.Count + 1, Attempts);
    }

    [ConformanceFact]
    public async Task CancellationStopsTheBackOff()
    {
        using var factory = Factory();
        Warm(factory);
        await using var space = factory.CreateObjectSpace();
        Item(space, "a");
        FailAt("insert1");
        using var cancel = new CancellationTokenSource();
        clock.Hold = true;
        clock.OnPause = cancel.Cancel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.CommitChangesAsync(cancel.Token));

        Assert.Equal(1, Attempts);
        Assert.Single(clock.Pauses);
        Assert.Equal(0L, Count("CrItem"));
        Assert.Equal(["server a"], CrScript.Now);
        (clock.Hold, clock.OnPause) = (false, null);
        await space.CommitChangesAsync();
        Assert.Equal(1L, Count("CrItem"));
    }

    [ConformanceFact]
    public void WithRetryOffATransientErrorSurfacesAtOnce()
    {
        using var factory = Factory(maxRetries: null);
        Warm(factory);
        using var space = factory.CreateObjectSpace();
        Item(space, "a");
        FailAt("insert1");

        Assert.Throws<SpoTransientException>(space.CommitChanges);

        Assert.Equal(1, Attempts);
        Assert.Empty(clock.Pauses);
        Assert.Empty(RetryEvents());
        Assert.Equal(0L, Count("CrItem"));
    }
}
