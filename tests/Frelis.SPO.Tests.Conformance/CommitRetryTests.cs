using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Audit;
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
    private bool closed;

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

    private ISpoObjectSpaceFactory Factory(int? maxRetries = 3, TimeSpan? baseDelay = null, bool keys = false, bool faultAfterCommit = false, Action<bool>? onDispose = null, bool audit = false)
    {
        var builder = new SpoModelBuilder().UseTrace(trace).UseTimeProvider(clock);
        if (audit)
            builder.UseAudit(SpoAuditLevel.Changes, static a => a.NoSeals());
        var definition = (keys ? builder.AddModule<CommitRetryKeyModule>() : builder.AddModule<CommitRetryModule>()).Define();
        var provider = FaultProvider(keys, faultAfterCommit, onDispose);
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        return SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o =>
        {
            if (audit)
                o.UseAuditAccess(new ReadAccess());
            if (maxRetries is { } max)
                o.RetryOnTransientError(max, baseDelay ?? TimeSpan.FromMilliseconds(100));
        }));
    }

    private sealed class ReadAccess : ISpoAuditAccess, ISpoSynchronousAuditAccess
    {
        public bool IsAllowed(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken) =>
            permission == SpoAuditPermission.Read;

        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) =>
            Task.FromResult(IsAllowed(context, permission, cancellationToken));
    }

    private ISpoProvider FaultProvider(bool keys = false, bool faultAfterCommit = false, Action<bool>? onDispose = null)
    {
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
        if (!keys)
        {
            var wrapped = CommitFaultProvider.Wrap(inner, beforeCommit: faultAfterCommit ? null : beforeCommit,
                afterCommit: faultAfterCommit ? beforeCommit : null, onBegin: onBegin, onDispose: onDispose, onWrite: onWrite, onRows: onRows);
            wrapped.SaysClosed = () => closed;
            return wrapped;
        }

        return inner is IMicrosecondTimestamps ? new KeyedMicrosecondFaultProvider(inner, beforeCommit, onBegin, onWrite, onRows)
            : new KeyedFaultProvider(inner, beforeCommit, onBegin, onWrite, onRows);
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
        Assert.Equal(2L, Count("CrItem")); // counted outside Frelis SPO, on another connection
        // The server hooks ran in each attempt; the hooks behind the commit once, after the attempt that succeeded.
        Assert.Equal(["server a", "server b", "server a", "server b", "saved a", "saved b"], CrScript.Now);
        Assert.Single(clock.Pauses);
        var message = Assert.Single(RetryEvents());
        Assert.Contains("SPO1260", message, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, message, StringComparison.Ordinal);
        Assert.Empty(space.ModifiedObjects);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AConnectionClosedAfterARetriedCommitIsReplacedByTheNextCall(bool async)
    {
        // The first BEGIN loses connection one, the retry saves on connection two, and a driver then closes connection two without an
        // error that says so. What was noted about connection one must not hide that.
        var disposals = 0;
        using var factory = Factory(onDispose: _ =>
        {
            disposals++;
            closed = false; // the connection opened in its place is an open one
        });
        Warm(factory);
        disposals = 0;
        await using var space = factory.CreateObjectSpace();
        Item(space, "a");
        FailAt("begin");
        _ = async ? await space.CommitChangesAsync() : space.CommitChanges();
        Assert.Equal((2, 1), (Attempts, disposals));

        closed = true;
        var rows = async ? await space.Query<CrItem>().CountAsync() : space.Query<CrItem>().Count();

        Assert.Equal((1, 2), (rows, disposals));
        Assert.False(closed);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AConnectionLossBeforeCommitKeepsPendingInsertsForAnExplicitRetry(bool async)
    {
        var closedConnections = new List<bool>();
        using var factory = Factory(maxRetries: null, onDispose: closedConnections.Add);
        Warm(factory);
        closedConnections.Clear();
        await using var space = factory.CreateObjectSpace();
        var item = Item(space, "item");
        var note = space.CreateObject<CrNote>();
        note.Name = "note";
        var versions = (item.Version, note.Version);
        // Two entity types force separate writes. The first completes before the wrapper faults at the second.
        FailAt("insert2");

        var error = async
            ? await Assert.ThrowsAsync<SpoTransientException>(() => space.CommitChangesAsync())
            : Assert.Throws<SpoTransientException>(space.CommitChanges);

        Assert.Equal(SpoTransientException.ErrorCode, error.Code);
        Assert.Equal(SpoTransientPhase.AfterSend, error.Phase); // the insert was interrupted, not COMMIT
        Assert.Equal(["begin", "insert1", "insert2"], log);
        Assert.Empty(RetryEvents());
        Assert.Equal(async, Assert.Single(closedConnections));
        Assert.Equal(SpoPendingIntent.Insert, space.GetPendingIntent(item));
        Assert.Equal(SpoPendingIntent.Insert, space.GetPendingIntent(note));
        Assert.Equal(versions, (item.Version, note.Version));
        Assert.Equal(0L, Count("CrItem"));
        Assert.Equal(0L, Count("CrNote"));

        var saved = async ? await space.CommitChangesAsync() : space.CommitChanges();
        var repeated = async ? await space.CommitChangesAsync() : space.CommitChanges();

        Assert.Equal(2, saved.Inserted.Count);
        Assert.True(repeated.IsEmpty);
        Assert.Equal(2, Attempts);
        Assert.Empty(space.ModifiedObjects);
        Assert.Equal(1L, item.Version);
        Assert.Equal(1L, note.Version);
        Assert.Equal(1L, Count("CrItem"));
        Assert.Equal(1L, Count("CrNote"));
    }

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task APreopenedBorrowerCanReadAfterTheRootReplacesItsConnection(bool linked, bool async)
    {
        var closedConnections = new List<bool>();
        using var factory = Factory(maxRetries: null, onDispose: closedConnections.Add);
        Warm(factory);
        closedConnections.Clear();
        await using var root = factory.CreateObjectSpace();
        await using var borrower = linked ? root.CreateNonPersistentObjectSpace() : root.CreateNestedObjectSpace();
        var rows = borrower.Query<CrNote>();
        Assert.Equal(0, async ? await rows.CountAsync() : rows.Count());

        var item = Item(root, "item");
        var note = root.CreateObject<CrNote>();
        note.Name = "note";
        FailAt("insert2");

        var failure = async
            ? await Assert.ThrowsAsync<SpoTransientException>(() => root.CommitChangesAsync())
            : Assert.Throws<SpoTransientException>(root.CommitChanges);
        Assert.Equal(SpoTransientPhase.AfterSend, failure.Phase);
        Assert.Equal(async, Assert.Single(closedConnections));
        Assert.Equal(SpoPendingIntent.Insert, root.GetPendingIntent(item));
        Assert.Equal(SpoPendingIntent.Insert, root.GetPendingIntent(note));

        Assert.Equal(0, async ? await rows.CountAsync() : rows.Count());
        var saved = async ? await root.CommitChangesAsync() : root.CommitChanges();
        Assert.Equal(2, saved.Inserted.Count);
        Assert.Equal(1, async ? await rows.CountAsync() : rows.Count());
        Assert.Equal(2, Attempts);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnObjectSpaceOpenedFromTheModelSavesOnANewConnectionAfterAConnectionLoss(bool async)
    {
        var closedConnections = new List<bool>();
        var provider = FaultProvider(onDispose: closedConnections.Add);
        var model = new SpoModelBuilder().UseTrace(trace).UseTimeProvider(clock).AddModule<CommitRetryModule>().Build(provider);
        ISpoObjectSpace Open() => provider.HasConnectionSource ? model.OpenObjectSpace() : model.OpenObjectSpace(Db.ConnectionString);
        using (var first = Open())
            _ = first.Query<CrItem>().Count();
        closedConnections.Clear();
        await using var space = Open();
        var item = Item(space, "item");
        FailAt("insert1");

        _ = async
            ? await Assert.ThrowsAsync<SpoTransientException>(() => space.CommitChangesAsync())
            : Assert.Throws<SpoTransientException>(space.CommitChanges);

        Assert.Equal(async, Assert.Single(closedConnections)); // the failed connection is given back
        Assert.Equal(SpoPendingIntent.Insert, space.GetPendingIntent(item));
        var saved = async ? await space.CommitChangesAsync() : space.CommitChanges();
        Assert.Single(saved.Inserted);
        Assert.Equal(1L, Count("CrItem"));
    }

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AnAuditCallOfABorrowerWorksAfterTheRootReplacesItsConnection(bool linked, bool async)
    {
        using var factory = Factory(maxRetries: null, audit: true);
        using (var seed = factory.CreateObjectSpace())
        {
            Item(seed, "seed");
            seed.CommitChanges();
        }
        await using var root = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(static b => b.UserId = "reader") });
        await using var borrower = linked ? root.CreateNonPersistentObjectSpace() : root.CreateNestedObjectSpace();
        var known = async ? await borrower.Query<CrItem>().SingleAsync() : borrower.Query<CrItem>().Single();
        Item(root, "item");
        FailAt("insert1");
        _ = async
            ? await Assert.ThrowsAsync<SpoTransientException>(() => root.CommitChangesAsync())
            : Assert.Throws<SpoTransientException>(root.CommitChanges);

        var history = async ? await borrower.Audit.ForObjectAsync(known) : borrower.Audit.ForObject(known);

        Assert.Single(history);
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

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AFailureAtTheCommitBoundaryOfUnknownOutcomeIsNeverRetried(bool afterCommit, bool async)
    {
        using var factory = Factory(faultAfterCommit: afterCommit);
        Warm(factory);
        await using var space = factory.CreateObjectSpace();
        var item = Item(space, "a");
        var key = SpoKeyValue.FromGuid(item.Id);
        var failure = LostConnection();
        // Either the transaction never commits, or it commits and the caller loses its acknowledgement.
        FailAt("commit", error: () => failure);

        var error = async
            ? await Assert.ThrowsAsync<SpoCommitUncertainException>(() => space.CommitChangesAsync())
            : Assert.Throws<SpoCommitUncertainException>(space.CommitChanges);

        Assert.Equal("SPO1014", error.Code);
        Assert.Same(failure, error.InnerException);
        var change = Assert.Single(error.Changes);
        Assert.Equal((key, SpoChangeOperation.Added), (change.Key, change.Operation));
        Assert.Same(item, Assert.Single(error.Result.Inserted));
        Assert.Empty(clock.Pauses);
        Assert.Empty(RetryEvents());
        Assert.Equal(SpoObjectSpaceException.Discarded, Assert.Throws<SpoObjectSpaceException>(() => space.ModifiedObjects).Code);
        var repeated = async
            ? await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync())
            : Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);
        Assert.Equal(SpoObjectSpaceException.Discarded, repeated.Code);
        Assert.Equal(1, Attempts);
        Assert.Equal(afterCommit ? 1L : 0L, Count("CrItem"));

        await using var check = factory.CreateObjectSpace();
        var stored = async ? await check.GetObjectByKeyAsync<CrItem>(key) : check.GetObjectByKey<CrItem>(key);
        if (afterCommit)
        {
            Assert.NotNull(stored);
            Assert.Equal(("a", 1L), (stored.Name, stored.Version));
        }
        else
        {
            Assert.Null(stored);
        }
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
    // the start of a transaction or interrupt its commit.
    internal class WriteFaultProvider(ISpoProvider inner, Action onBegin, Action<SpoQuery>? onQuery = null) : ISpoProvider
    {
        internal Action? BeforeCommit { get; set; }
        internal Action? AfterCommit { get; set; }
        internal Action? AfterWriteStatement { get; set; }
        internal Action<SchemaTable>? AfterAsyncInsert { get; set; }
        internal Func<IBulkConnection, ISpoTransaction, BulkCommand, CancellationToken, Task>? BeforeBulkAsync { get; set; }

        public string Name => inner.Name;

        public IReadOnlySet<SpoCapability> Capabilities => inner.Capabilities;

        public int MaxIdentifierLength => inner.MaxIdentifierLength;

        public int MaxParameters => inner.MaxParameters;

        public bool HasConnectionSource => inner.HasConnectionSource;

        public ISpoConnection Open() => new Connection(inner.Open(), onBegin, onQuery, BeforeCommit, AfterCommit, BeforeBulkAsync, AfterWriteStatement, AfterAsyncInsert);

        public ISpoConnection Open(string connectionString) => new Connection(inner.Open(connectionString), onBegin, onQuery, BeforeCommit, AfterCommit, BeforeBulkAsync, AfterWriteStatement, AfterAsyncInsert);
    }

    internal sealed class MicrosecondWriteFaultProvider(ISpoProvider inner, Action onBegin, Action<SpoQuery>? onQuery = null) : WriteFaultProvider(inner, onBegin, onQuery), IMicrosecondTimestamps;

    private sealed class Connection(ISpoConnection inner, Action onBegin, Action<SpoQuery>? onQuery, Action? beforeCommit, Action? afterCommit,
        Func<IBulkConnection, ISpoTransaction, BulkCommand, CancellationToken, Task>? beforeBulkAsync, Action? afterWriteStatement,
        Action<SchemaTable>? afterAsyncInsert)
        : ISpoConnection, IBulkConnection, IRawWriteConnection, ISqlDialectProvider, IRowLockConnection
    {
        public ISqlDialect Dialect => ((ISqlDialectProvider)inner).Dialect;

        private IRowLockConnection Locks => (IRowLockConnection)inner;
        bool IRowLockConnection.WriteTransactionSerializesWriters => Locks.WriteTransactionSerializesWriters;

        public IReadOnlyList<object?>? ReadRowLocked(SchemaTable table, SpoKeyValue key, SpoLockMode mode, SpoLockWait wait) =>
            Locks.ReadRowLocked(table, key, mode, wait);

        public Task<IReadOnlyList<object?>?> ReadRowLockedAsync(SchemaTable table, SpoKeyValue key, SpoLockMode mode, SpoLockWait wait,
            CancellationToken cancellationToken) => Locks.ReadRowLockedAsync(table, key, mode, wait, cancellationToken);

        public void EnsureSchema(SchemaModel model, SpoSchemaMode mode) => inner.EnsureSchema(model, mode);

        public Task EnsureSchemaAsync(SchemaModel model, SpoSchemaMode mode, CancellationToken cancellationToken) => inner.EnsureSchemaAsync(model, mode, cancellationToken);

        private ISpoTransaction Wrap(ISpoTransaction transaction) =>
            beforeCommit is null && afterCommit is null
                ? transaction
                : new CommitFaultProvider.Transaction(transaction, beforeCommit, afterCommit, onSavepoint: null);

        private static ISpoTransaction Unwrap(ISpoTransaction transaction) =>
            transaction is CommitFaultProvider.Transaction wrapped ? wrapped.Inner : transaction;

        public ISpoTransaction BeginTransaction()
        {
            onBegin();
            return Wrap(inner.BeginTransaction());
        }

        public async Task<ISpoTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
        {
            onBegin();
            return Wrap(await inner.BeginTransactionAsync(cancellationToken));
        }

        public ISpoTransaction BeginTransaction(SpoTransactionStart start)
        {
            onBegin();
            return Wrap(inner.BeginTransaction(start));
        }

        public async Task<ISpoTransaction> BeginTransactionAsync(SpoTransactionStart start, CancellationToken cancellationToken)
        {
            onBegin();
            return Wrap(await inner.BeginTransactionAsync(start, cancellationToken));
        }

        public IReadOnlyList<object?>? ReadRow(SchemaTable table, SpoKeyValue key) => inner.ReadRow(table, key);

        public Task<IReadOnlyList<object?>?> ReadRowAsync(SchemaTable table, SpoKeyValue key, CancellationToken cancellationToken) => inner.ReadRowAsync(table, key, cancellationToken);

        public IReadOnlyList<object?> Insert(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values) => inner.Insert(Unwrap(transaction), table, values);

        public async Task<IReadOnlyList<object?>> InsertAsync(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values, CancellationToken cancellationToken)
        {
            var inserted = await inner.InsertAsync(Unwrap(transaction), table, values, cancellationToken);
            afterAsyncInsert?.Invoke(table);
            return inserted;
        }

        public int Update(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion) =>
            inner.Update(Unwrap(transaction), table, key, changes, versionColumn, expectedVersion);

        public Task<int> UpdateAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn,
            long? expectedVersion, CancellationToken cancellationToken) => inner.UpdateAsync(Unwrap(transaction), table, key, changes, versionColumn, expectedVersion, cancellationToken);

        public int Delete(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn = null, long? expectedVersion = null) =>
            inner.Delete(Unwrap(transaction), table, key, versionColumn, expectedVersion);

        public Task<int> DeleteAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn, long? expectedVersion, CancellationToken cancellationToken) =>
            inner.DeleteAsync(Unwrap(transaction), table, key, versionColumn, expectedVersion, cancellationToken);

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

        public int ExecuteBulk(ISpoTransaction transaction, BulkCommand command) => ((IBulkConnection)inner).ExecuteBulk(Unwrap(transaction), command);

        public async Task<int> ExecuteBulkAsync(ISpoTransaction transaction, BulkCommand command, CancellationToken cancellationToken)
        {
            var bulk = (IBulkConnection)inner;
            var actual = Unwrap(transaction);
            if (beforeBulkAsync is not null)
                await beforeBulkAsync(bulk, actual, command, cancellationToken);
            var affected = await bulk.ExecuteBulkAsync(actual, command, cancellationToken);
            afterWriteStatement?.Invoke();
            return affected;
        }

        public BulkOutcome ExecuteBulkReturning(ISpoTransaction transaction, BulkCommand command, int keep) => ((IBulkConnection)inner).ExecuteBulkReturning(Unwrap(transaction), command, keep);

        public Task<BulkOutcome> ExecuteBulkReturningAsync(ISpoTransaction transaction, BulkCommand command, int keep, CancellationToken cancellationToken) =>
            ((IBulkConnection)inner).ExecuteBulkReturningAsync(Unwrap(transaction), command, keep, cancellationToken);

        public int ExecuteRaw(ISpoTransaction transaction, IReadOnlyList<RawPart> parts) => ((IRawWriteConnection)inner).ExecuteRaw(Unwrap(transaction), parts);

        public async Task<int> ExecuteRawAsync(ISpoTransaction transaction, IReadOnlyList<RawPart> parts, CancellationToken cancellationToken)
        {
            var affected = await ((IRawWriteConnection)inner).ExecuteRawAsync(Unwrap(transaction), parts, cancellationToken);
            afterWriteStatement?.Invoke();
            return affected;
        }

        public void Dispose() => inner.Dispose();

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [ConformanceTheory]
    [InlineData("update", false)]
    [InlineData("update", true)]
    [InlineData("delete", false)]
    [InlineData("delete", true)]
    [InlineData("raw", false)]
    [InlineData("raw", true)]
    public async Task CancellingASetBasedWriteBeforeCommitRollsItBackAndLeavesTheSpaceUsable(string operation, bool afterStatement)
    {
        using var cancel = new CancellationTokenSource();
        var inner = Db.CreateProvider();
        var provider = inner is IMicrosecondTimestamps
            ? new MicrosecondWriteFaultProvider(inner, () => { })
            : new WriteFaultProvider(inner, () => { });
        var statements = 0;
        provider.AfterWriteStatement = () =>
        {
            statements++;
            if (afterStatement)
                cancel.Cancel();
        };
        var definition = new SpoModelBuilder().AddModule<CommitRetryModule>().Define();
        using var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString));
        Guid id;
        using (var seed = factory.CreateObjectSpace())
        {
            var note = seed.CreateObject<CrNote>();
            note.Name = "initial";
            seed.CommitChanges();
            id = note.Id;
        }

        await using var space = factory.CreateObjectSpace();
        var pending = Item(space, "pending");
        if (!afterStatement)
            cancel.Cancel();
        var failure = await Record.ExceptionAsync(() => operation switch
        {
            "update" => space.Query<CrNote>().ExecuteUpdateAsync(set => set.Set(note => note.Name, "changed"), cancel.Token),
            "delete" => space.Query<CrNote>().ExecuteDeleteAsync(cancellationToken: cancel.Token),
            "raw" => space.ExecuteSqlAsync($"UPDATE {SpoSql.Table<CrNote>()} SET {SpoSql.Identifier("Name")} = {"changed"}",
                cancellationToken: cancel.Token),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        });

        await using var independent = factory.CreateObjectSpace();
        var stored = await independent.GetObjectByKeyAsync<CrNote>(id);
        Assert.Equal(afterStatement ? 1 : 0, statements);
        Assert.Equal((true, "initial", (long?)1), (failure is OperationCanceledException, stored?.Name, stored?.Version));
        Assert.Equal(SpoPendingIntent.Insert, space.GetPendingIntent(pending));
        Assert.Equal(1, await space.Query<CrNote>().CountAsync());
        Assert.Same(pending, Assert.Single((await space.CommitChangesAsync()).Inserted));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellingAnAuditedSetBasedWriteRollsBackOnlyItsSavepoint(bool raw)
    {
        using var cancel = new CancellationTokenSource();
        var inner = Db.CreateProvider();
        Action onBegin = static () => { };
        var provider = inner is IMicrosecondTimestamps
            ? new MicrosecondWriteFaultProvider(inner, onBegin)
            : new WriteFaultProvider(inner, onBegin);
        var definition = new SpoModelBuilder().AddModule<CommitRetryModule>()
            .UseAudit(SpoAuditLevel.Changes, options => options.NoSeals()).Define();
        using var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, options => options.AllowSystemObjectSpace = true));
        Guid id;
        using (var seed = factory.CreateObjectSpace())
        {
            var note = seed.CreateObject<CrNote>();
            note.Name = "initial";
            seed.CommitChanges();
            id = note.Id;
        }

        var cancelAfterAudit = false;
        var writtenAuditRows = 0;
        provider.AfterAsyncInsert = table =>
        {
            if (cancelAfterAudit && table.Name == "spo_audit")
            {
                writtenAuditRows++;
                cancel.Cancel();
            }
        };

        await using var space = factory.CreateObjectSpace();
        await space.ExecuteInTransactionAsync(async _ =>
        {
            space.CreateObject<CrNote>().Name = "before";
            await space.CommitChangesAsync();

            // Cancel after the statement and its audit insert have both reached the database.
            cancelAfterAudit = true;
            if (raw)
            {
                var options = new SpoSqlWriteOptions { Tables = [typeof(CrNote)], AcceptUnaudited = true, Reason = "update note" };
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.ExecuteSqlAsync(
                    $"UPDATE {SpoSql.Table<CrNote>()} SET {SpoSql.Identifier("Name")} = {"changed"} WHERE {SpoSql.Identifier("Id")} = {id}",
                    options, cancellationToken: cancel.Token));
            }
            else
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.Query<CrNote>().Where(note => note.Id == id)
                    .ExecuteUpdateAsync(set => set.Set(note => note.Name, "changed"), cancel.Token));
            }
            cancelAfterAudit = false;
            Assert.Equal(1, writtenAuditRows);

            space.CreateObject<CrNote>().Name = "after";
            await space.CommitChangesAsync();
        });

        await using var reader = factory.CreateSystemObjectSpace("verify the savepoint and its audit");
        Assert.Equal(["after", "before", "initial"], await reader.Query<CrNote>().OrderBy(note => note.Name).Select(note => note.Name).ToListAsync());
        Assert.Equal(1L, (await reader.GetObjectByKeyAsync<CrNote>(id))!.Version);
        Assert.Empty(reader.Audit.Query().ByKind(raw ? SpoAuditKind.RawWrite : SpoAuditKind.BulkUpdate).ToList());
        Assert.Equal(3, reader.Audit.Query().ByEntity<CrNote>().ByKind(SpoAuditKind.Create).ToList().Count);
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

    [ConformanceTheory]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    [InlineData(false, false, true, true)]
    [InlineData(false, true, false, true)]
    [InlineData(true, false, false, true)]
    [InlineData(true, true, true, true)]
    public async Task SetBasedWritesReportAnUncertainCommitAndKeepPendingChanges(bool raw, bool afterCommit, bool async, bool audit)
    {
        var inner = Db.CreateProvider();
        var attempts = 0;
        Action onBegin = () => attempts++;
        var provider = inner is IMicrosecondTimestamps
            ? new MicrosecondWriteFaultProvider(inner, onBegin)
            : new WriteFaultProvider(inner, onBegin);
        var builder = new SpoModelBuilder().AddModule<CommitRetryModule>().UseTrace(trace).UseTimeProvider(clock);
        if (audit)
            builder.UseAudit(SpoAuditLevel.Changes, options => options.NoSeals());
        using var factory = SpoDataLayers.Create(layers => layers.Default(builder.Define(), provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, options =>
            {
                options.RetryOnTransientError(3, TimeSpan.FromMilliseconds(100));
                options.AllowSystemObjectSpace = audit; // the audit entries are read by a system ObjectSpace
            }));

        Guid id;
        using (var seed = factory.CreateObjectSpace())
        {
            var note = seed.CreateObject<CrNote>();
            note.Name = "initial";
            seed.CommitChanges();
            id = note.Id;
        }
        attempts = 0;
        var interruptions = 0;
        var fault = LostConnection();
        Action interrupt = () =>
        {
            interruptions++;
            throw fault;
        };
        if (afterCommit)
            provider.AfterCommit = interrupt;
        else
            provider.BeforeCommit = interrupt;

        using var space = factory.CreateObjectSpace();
        var pending = Item(space, "pending");
        var rawOptions = audit ? new SpoSqlWriteOptions { Tables = [typeof(CrNote)], AcceptUnaudited = true, Reason = "update note" } : null;
        SpoCommitUncertainException error;
        if (async)
        {
            error = raw
                ? await Assert.ThrowsAsync<SpoCommitUncertainException>(() => space.ExecuteSqlAsync(
                    $"UPDATE {SpoSql.Table<CrNote>()} SET {SpoSql.Identifier("Name")} = {"changed"}", rawOptions))
                : await Assert.ThrowsAsync<SpoCommitUncertainException>(() => space.Query<CrNote>().ExecuteUpdateAsync(set => set.Set(note => note.Name, "changed")));
        }
        else
        {
            error = raw
                ? Assert.Throws<SpoCommitUncertainException>(() => space.ExecuteSql(
                    $"UPDATE {SpoSql.Table<CrNote>()} SET {SpoSql.Identifier("Name")} = {"changed"}", rawOptions))
                : Assert.Throws<SpoCommitUncertainException>(() => space.Query<CrNote>().ExecuteUpdate(set => set.Set(note => note.Name, "changed")));
        }

        Assert.Equal(SpoCommitUncertainException.ErrorCode, error.Code);
        Assert.Same(fault, error.InnerException);
        Assert.Empty(error.Changes);
        Assert.Equal(0, error.Result.Count);
        Assert.Equal(1, interruptions);
        Assert.Equal(1, attempts);
        Assert.Empty(clock.Pauses);
        Assert.Empty(RetryEvents());
        Assert.True(space.IsNewObject(pending));

        // The callbacks are captured at open. The old connection would still throw if the next commit reused it.
        provider.BeforeCommit = null;
        provider.AfterCommit = null;
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();
        Assert.False(space.IsNewObject(pending));

        using var independent = factory.CreateObjectSpace();
        Assert.Equal(afterCommit ? "changed" : "initial", independent.GetObjectByKey<CrNote>(id)!.Name);
        if (audit)
        {
            using var system = factory.CreateSystemObjectSpace("verify the write audit");
            var entries = system.Audit.Query().ByKind(raw ? SpoAuditKind.RawWrite : SpoAuditKind.BulkUpdate).ToList();
            Assert.Equal(afterCommit ? 1 : 0, entries.Count);
        }
    }

    [ConformanceFact]
    public void UncertainBulkCommitKeepsTheBorrowedConnectionOfAChildOfALinkedSpace()
    {
        var native = Db.CreateProvider();
        Action onBegin = static () => { };
        var provider = native is IMicrosecondTimestamps
            ? new MicrosecondWriteFaultProvider(native, onBegin)
            : new WriteFaultProvider(native, onBegin);
        var definition = new SpoModelBuilder().AddModule<CommitRetryModule>().Define();
        using var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString));
        using (var seed = factory.CreateObjectSpace())
        {
            seed.CreateObject<CrNote>().Name = "initial";
            seed.CommitChanges();
        }

        provider.BeforeCommit = () => throw LostConnection();
        using var space = factory.CreateObjectSpace();
        using var linked = space.CreateNonPersistentObjectSpace();
        using var child = linked.CreateNestedObjectSpace();
        Assert.Equal(1, child.Query<CrNote>().Count());

        Assert.Throws<SpoCommitUncertainException>(() => space.Query<CrNote>().ExecuteUpdate(set => set.Set(note => note.Name, "changed")));
        var refused = Assert.Throws<SpoObjectSpaceException>(() => space.Query<CrNote>().Count());
        Assert.Equal(SpoObjectSpaceException.Discarded, refused.Code);
    }

    [ConformanceFact]
    public void StandaloneCommitRefusedBeforeSendingKeepsItsError()
    {
        var inner = Db.CreateProvider();
        var certainty = new SpoTransientException(LostConnection(), SpoTransientPhase.BeforeSend);
        var provider = inner is IMicrosecondTimestamps
            ? new MicrosecondWriteFaultProvider(inner, static () => { })
            : new WriteFaultProvider(inner, static () => { });
        var definition = new SpoModelBuilder().AddModule<CommitRetryModule>().Define();
        using var factory = SpoDataLayers.Create(layers =>
            layers.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
        using (var seed = factory.CreateObjectSpace())
        {
            seed.CreateObject<CrNote>().Name = "initial";
            seed.CommitChanges();
        }

        provider.BeforeCommit = () => throw certainty;
        using var space = factory.CreateObjectSpace();
        var fault = Assert.Throws<SpoTransientException>(() =>
            space.Query<CrNote>().ExecuteUpdate(set => set.Set(note => note.Name, "changed")));
        Assert.Same(certainty, fault);
        Assert.Equal("initial", Assert.Single(space.Query<CrNote>()).Name);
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
