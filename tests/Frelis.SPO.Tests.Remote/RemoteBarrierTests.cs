using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Core.Query;
using Frelis.SPO.MiddleTier.Client;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

/// <summary>
/// The barrier test of card P1.F26.12b (D-164 (4)): a commit is held at one point of the server's commit while the client asks <c>outcome</c> for its
/// request id, on the real database. Whatever the order, the answers and the database agree: <c>outcome</c> says committed and the row is there and
/// the commit answered with it, or <c>outcome</c> voided the id (or found it void) and the row is absent and the commit failed with <c>SPO1223</c>;
/// never both, never one answer against the data.
/// </summary>
/// <remarks>
/// <para>The hold points of the commit request (no other request is held there): the start of the commit's transaction, the insert of the
/// row, the insert of the marker, the database commit (after the marker, before <c>COMMIT</c>), and after <c>COMMIT</c> (before the answer); and on
/// the other side, <c>outcome</c> itself after it read no marker and before it writes its void one, while the commit runs. The
/// provider of the server is wrapped (<see cref="CommitFaultProvider"/>) to hold there, so the test needs no hook in the entity.</para>
/// <para>The release orders: <c>outcome</c> runs while the commit is held and the commit is released when <c>outcome</c> has answered or has
/// waited 250 ms on a lock the commit holds; the commit is released first and <c>outcome</c> races the rest of it; or <c>outcome</c> starts and
/// the commit is released 0, 4, 8 or 12 ms later. Each combination runs <see cref="Iterations"/> times on a fresh database.</para>
/// </remarks>
public abstract class RemoteBarrierTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    /// <summary>Iterations per hold point and order.</summary>
    protected const int Iterations = 8;

    public enum HoldPoint
    {
        TransactionStart,
        RowInsert,
        MarkerInsert,
        BeforeDatabaseCommit,
        AfterDatabaseCommit,
        OutcomeBeforeVoidMarker,
    }

    public enum ReleaseOrder
    {
        OutcomeWhileHeld,
        ReleaseThenOutcome,
        OutcomeThenRelease,
    }

    [ConformanceFact]
    public async Task ServerRequestSpaceIsDisposedBeforeResponseCompletionCallbacks()
    {
        var definition = new SpoModelBuilder().AddModule<RemoteBarrierModule>().Define();
        var provider = Db.CreateProvider();
        var callbackStarted = new TaskCompletionSource<ISpoObjectSpace>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeout = TimeSpan.FromSeconds(30);
        using var server = RemoteServer.Start(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            pipeline: app => app.Use(async (http, next) =>
            {
                await next(http);
                if (http.Request.Path.Value != "/spo/v1/" + SpoWireProtocol.ScalarRoute)
                    return;
                var requestSpace = http.RequestServices.GetRequiredService<ISpoObjectSpace>();
                // The default request scope's disposal is registered earlier and runs after this callback.
                http.Response.OnCompleted(() =>
                {
                    callbackStarted.SetResult(requestSpace);
                    return releaseCallback.Task.WaitAsync(timeout);
                });
            }));
        await using var space = server.Open(context: null, options: null);
        try
        {
            Assert.Equal(0, await space.Query<RbItem>().CountAsync().WaitAsync(timeout));
            Assert.True((await callbackStarted.Task.WaitAsync(timeout)).IsDisposed);
        }
        finally
        {
            releaseCallback.TrySetResult();
        }
    }

    public static TheoryData<HoldPoint, ReleaseOrder> Combinations()
    {
        var data = new TheoryData<HoldPoint, ReleaseOrder>();
        foreach (var point in Enum.GetValues<HoldPoint>())
            foreach (var order in Enum.GetValues<ReleaseOrder>())
                data.Add(point, order);
        return data;
    }

    [ConformanceTheory]
    [MemberData(nameof(Combinations))]
    public async Task OutcomeAndTheCommitAgreeWithTheDatabaseInEveryOrder(HoldPoint point, ReleaseOrder order)
    {
        var definition = new SpoModelBuilder().AddModule<RemoteBarrierModule>().Define();
        var barrier = new CommitBarrier();
        var provider = CommitFaultProvider.Wrap(Db.CreateProvider(),
            beforeCommit: () => barrier.Reached(HoldPoint.BeforeDatabaseCommit),
            afterCommit: () => barrier.Reached(HoldPoint.AfterDatabaseCommit),
            onBegin: () => barrier.Reached(HoldPoint.TransactionStart),
            onWrite: write =>
            {
                if (write.StartsWith("insert ", StringComparison.Ordinal) && write.Contains("spo_requests", StringComparison.Ordinal))
                {
                    barrier.Reached(HoldPoint.MarkerInsert);
                    barrier.Reached(HoldPoint.OutcomeBeforeVoidMarker);
                }
            },
            onRows: (statement, _) =>
            {
                if (statement == "insert")
                    barrier.Reached(HoldPoint.RowInsert);
            });
        provider.SeesRequestLog = true; // the marker insert is a hold point
        using var server = RemoteServer.Start(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            pipeline: app => app.Use(async (http, next) =>
            {
                // A hold point belongs to one route: the commit's points to the commit request, the void marker's to the outcome request.
                var path = http.Request.Path.Value ?? "";
                CommitBarrier.Route.Value = path.EndsWith("/v1/commit", StringComparison.Ordinal) ? "commit"
                    : path.EndsWith("/v1/outcome", StringComparison.Ordinal) ? "outcome"
                    : null;
                if (CommitBarrier.Route.Value == "commit")
                    barrier.CommitSeen(Guid.Parse(http.Request.Headers[SpoWireProtocol.RequestHeader].ToString()));
                await next(http);
            }));
        var oracleProvider = Db.CreateProvider();
        using var oracle = SpoDataLayers.Create(d => d.Default(definition.WithRemoteRequestLog(), oracleProvider,
            oracleProvider.HasConnectionSource ? null : Db.ConnectionString));
        var outcomes = server.Client(context: null);

        for (var iteration = 0; iteration < Iterations; iteration++)
        {
            var name = $"{point}-{order}-{iteration}";
            using var space = server.Open(context: null, options: null);
            var item = space.CreateObject<RbItem>();
            item.Name = name;
            var hold = barrier.Arm(point);
            var delay = 4 * (iteration % 4);

            var commit = Task.Run(async () =>
            {
                try
                {
                    await space.CommitChangesAsync();
                    return (Exception?)null;
                }
                catch (Exception failure)
                {
                    return failure;
                }
            });
            var requestId = await hold.CommitId.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Task<SpoCommitOutcome> Ask() => Task.Run(async () => await outcomes.GetCommitOutcomeAsync(requestId));

            Task<SpoCommitOutcome> outcome;
            var commitEndedWhileOutcomeHeld = false;
            var outcomeAnsweredWhileCommitHeld = false;
            if (point == HoldPoint.OutcomeBeforeVoidMarker)
            {
                // Outcome is the one held, after it read no marker and before it writes its void one; the commit runs meanwhile. Outcome may also
                // find the commit's marker at once and never reach the hold.
                outcome = Ask();
                var asked = outcome;
                commitEndedWhileOutcomeHeld = await OnItsOwnThread(() =>
                {
                    try
                    {
                        var first = Task.WaitAny([hold.Entered.Task, asked], TimeSpan.FromSeconds(30));
                        if (first < 0)
                            throw new TimeoutException("The outcome request neither reached the hold nor ended.");
                        var held = first == 0;
                        var ended = false;
                        // On SQLite the held outcome owns the write lock of its void marker's transaction, so the commit waits for it: a bounded wait.
                        if (held && order == ReleaseOrder.OutcomeWhileHeld)
                            ended = Task.WaitAny([commit], 250) == 0;
                        else if (held && order == ReleaseOrder.OutcomeThenRelease && delay > 0)
                            Thread.Sleep(delay);
                        return ended;
                    }
                    finally
                    {
                        hold.Release.Set();
                    }
                });
            }
            else
            {
                await hold.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
                switch (order)
                {
                    case ReleaseOrder.OutcomeWhileHeld:
                        outcome = Ask();
                        // Outcome answers, or waits on a lock the held commit holds; either way the commit goes on after a bounded wait.
                        var waiting = outcome;
                        outcomeAnsweredWhileCommitHeld = await OnItsOwnThread(() =>
                        {
                            var answered = Task.WaitAny([waiting], 250) == 0;
                            hold.Release.Set();
                            return answered;
                        });
                        break;
                    case ReleaseOrder.ReleaseThenOutcome:
                        hold.Release.Set();
                        outcome = Ask();
                        break;
                    default:
                        outcome = Ask();
                        await OnItsOwnThread(() =>
                        {
                            Thread.Sleep(delay);
                            hold.Release.Set();
                            return true;
                        });
                        break;
                }
            }

            var answer = await outcome.WaitAsync(TimeSpan.FromSeconds(60));
            var failure = await commit.WaitAsync(TimeSpan.FromSeconds(60));
            barrier.Disarm();
            bool stored;
            using (var check = oracle.CreateObjectSpace())
                stored = check.GetObjectByKey<RbItem>(item.Id) is { } row && row.Name == name;
            var again = await outcomes.GetCommitOutcomeAsync(requestId);
            var where = $"{point}, {order}, iteration {iteration}: outcome {answer}, then {again}, stored {stored}, commit "
                + (failure is null ? "answered" : failure.GetType().Name + " " + (failure as SpoMiddleTierClientException)?.Code + " " + failure.Message);

            var committed = answer == SpoCommitOutcome.Committed;
            Assert.True(committed == stored, where);
            Assert.True(committed == (failure is null), where);
            if (failure is not null)
                Assert.True(failure is SpoMiddleTierClientException { Code: SpoMiddleTierClientException.NotCommitted }, where);
            Assert.True(again == (committed ? SpoCommitOutcome.Committed : SpoCommitOutcome.NotCommitted), where);
            // Where the order decides the answer, it is that answer.
            if (point == HoldPoint.AfterDatabaseCommit || commitEndedWhileOutcomeHeld)
                Assert.True(committed, where);
            // Only when outcome answered during the hold: on SQL Server it can wait on a lock of the held transaction, answer after the release
            // and then rightly see the commit.
            if (point == HoldPoint.TransactionStart && order == ReleaseOrder.OutcomeWhileHeld && outcomeAnsweredWhileCommitHeld)
                Assert.True(answer == SpoCommitOutcome.Voided, where);
        }
    }

    // A held request can own SQLite's write lock while the other side waits for it, so the release has a thread of its own. A continuation of the
    // test waits for a free thread of the test runner: on a busy machine that took longer than the lock wait (10 s), and the commit timed out.
    private static Task<bool> OnItsOwnThread(Func<bool> releases) =>
        Task.Factory.StartNew(releases, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>Holds the request that reaches the armed point, on the armed point's route, until the test releases it.</summary>
    private sealed class CommitBarrier
    {
        /// <summary>The route of the request this code runs for: <c>commit</c>, <c>outcome</c>, or null for any other.</summary>
        public static readonly AsyncLocal<string?> Route = new();

        private Hold? armed;

        public Hold Arm(HoldPoint point)
        {
            var hold = new Hold(point);
            Volatile.Write(ref armed, hold);
            return hold;
        }

        public void Disarm() => Volatile.Write(ref armed, null);

        public void CommitSeen(Guid requestId) => Volatile.Read(ref armed)?.CommitId.TrySetResult(requestId);

        public void Reached(HoldPoint point)
        {
            var route = point == HoldPoint.OutcomeBeforeVoidMarker ? "outcome" : "commit";
            if (Route.Value != route || Volatile.Read(ref armed) is not { } hold || hold.Point != point)
                return;
            if (Interlocked.CompareExchange(ref armed, null, hold) != hold)
                return;
            hold.Entered.TrySetResult();
            if (!hold.Release.Wait(TimeSpan.FromSeconds(30)))
                throw new TimeoutException("The barrier test did not release the held request.");
        }
    }

    private sealed class Hold(HoldPoint point)
    {
        public HoldPoint Point { get; } = point;

        public TaskCompletionSource<Guid> CommitId { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ManualResetEventSlim Release { get; } = new();
    }
}
