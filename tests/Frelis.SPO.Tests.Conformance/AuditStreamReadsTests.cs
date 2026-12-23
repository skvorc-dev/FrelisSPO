using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public abstract class AuditStreamReadsTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class OutageException : Exception { }
    private sealed class ConsumerException : Exception { }
    private sealed class ReaderException : Exception { }

    private sealed class AuditFault
    {
        private volatile bool active;
        private bool auditWrite;
        public bool Active { get => active; set => active = value; }
        public bool LoseAck { get; set; }
        public void BeforeWrite(string statement)
        {
            if (statement != "insert " + AuditTables.ReadName)
                return;
            auditWrite = true;
            if (Active)
                throw new OutageException();
        }

        public void AfterCommit()
        {
            var wasAudit = auditWrite;
            auditWrite = false;
            if (wasAudit && LoseAck)
            {
                LoseAck = false;
                throw new OutageException();
            }
        }
    }

    private ISpoObjectSpaceFactory Factory(AuditFault faults, Action? onQuery = null, SpoAuditFailure mode = SpoAuditFailure.Block, Action? onStreamRow = null,
        Action? onAuditWrite = null)
    {
        var provider = CommitFaultProvider.Wrap(NewProvider(), onWrite: statement =>
        {
            faults.BeforeWrite(statement);
            if (statement == "insert " + AuditTables.ReadName)
                onAuditWrite?.Invoke();
        }, afterCommit: faults.AfterCommit, onQuery: _ => onQuery?.Invoke());
        provider.RefuseOverlappingReads = true;
        provider.OnStreamRow = onStreamRow;
        var definition = new SpoModelBuilder().AddModule<AuditReadsModule>().AddModule<AuditHookModule>()
            .UseAudit(SpoAuditLevel.Basic, o => o.NoSeals().ReadKeyCap(1).ReadAuditFailure(mode)).Define();
        return SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o => o.AllowSystemObjectSpace = true));
    }

    private static ISpoObjectSpace Open(ISpoObjectSpaceFactory factory) => factory.CreateObjectSpace(new SpoObjectSpaceOptions
    {
        Context = SpoExecutionContext.Create(b => b.UserId = "stream-reader"),
    });

    private static Guid Seed(ISpoObjectSpaceFactory factory)
    {
        using var space = Open(factory);
        var first = space.CreateObject<AuditPatient>();
        first.Code = "sample-a";
        space.CreateObject<AuditPatient>().Code = "sample-b";
        space.CreateObject<AuditPatient>().Code = "sample-c";
        var parent = space.CreateObject<AuditHookParent>();
        parent.Name = "joined";
        var child = space.CreateObject<AuditHookChild>();
        child.Name = "joined";
        child.Parent = parent;
        space.CommitChanges();
        return first.Id;
    }

    private int Count(string condition = "1 = 1") => Convert.ToInt32(Db.Scalar($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\" WHERE {condition}"), CultureInfo.InvariantCulture);
    private int KeyCount() => Convert.ToInt32(Db.Scalar($"SELECT COUNT(*) FROM \"{AuditTables.ReadKeyName}\""), CultureInfo.InvariantCulture);
    private int Starts() => Count("\"filter_text\" LIKE 'stream-start%' AND \"row_count\" = 0");
    private int Ends(int rows) => Count($"(\"filter_text\" = 'stream' OR \"filter_text\" LIKE 'stream: %') AND \"row_count\" = {rows}");

    // Fires the newest timer when advanced: the deadline of the end entry's write is created last.
    private sealed class EndClock : TimeProvider
    {
        private TimerCallback? callback;
        private object? state;
        private TimeSpan due;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            (this.callback, this.state, due) = (callback, state, dueTime);
            return new NoTimer();
        }

        public void Advance(TimeSpan span)
        {
            if (span >= due)
                callback?.Invoke(state);
        }

        private sealed class NoTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => false;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    [ConformanceTheory]
    [InlineData(null, 30)]
    [InlineData(5, 5)]
    public async Task ABlockedEndEntryIsGivenUpAfterItsOwnDeadlineAndStaysOwed(int? timeoutSeconds, int boundSeconds)
    {
        var faults = new AuditFault();
        var clock = new EndClock();
        var ending = false;
        using var factory = Factory(faults, onAuditWrite: () =>
        {
            if (ending)
                clock.Advance(TimeSpan.FromSeconds(boundSeconds));
        });
        Seed(factory);
        using var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions
        {
            Context = SpoExecutionContext.Create(b => b.UserId = "stream-reader"),
            Timeout = timeoutSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null,
        });
        ((SpoObjectSpace)space).CallTimeoutClock = clock;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in space.Query<AuditPatient>().AsAsyncEnumerable())
                ending = true;
        });
        Assert.Equal(0, Ends(3));

        ending = false;
        Assert.Equal(3, space.Query<AuditPatient>().ToList().Count);
        Assert.Equal(1, Ends(3));
        Assert.Equal(1, Count("\"row_count\" = 3 AND \"filter_text\" NOT LIKE 'query%' AND \"truncated\" = TRUE"));
    }

    [ConformanceTheory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 3)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 3)]
    public async Task StreamAuditsBeforeTheStatementAndAtEveryNormalOrEarlyEnd(bool async, int expectedRows)
    {
        var faults = new AuditFault();
        var observing = false;
        var observedStarts = new List<int>();
        using var factory = Factory(faults, () => { if (observing) observedStarts.Add(Starts()); });
        var first = Seed(factory);
        using var space = Open(factory);
        var prefix = expectedRows == 0 ? "absent" : "sample-";
        var query = space.Query<AuditPatient>().Where(p => p.Code.StartsWith(prefix)).OrderBy(p => p.Code);
        var delivered = 0;
        observing = true;
        if (async)
        {
            await foreach (var _ in query.AsAsyncEnumerable())
            {
                delivered++;
                if (expectedRows == 1) break;
            }
        }
        else
        {
            foreach (var _ in query.AsEnumerable())
            {
                delivered++;
                if (expectedRows == 1) break;
            }
        }
        observing = false;
        Assert.Equal(expectedRows, delivered);
        Assert.Equal([1], observedStarts);
        Assert.Equal(1, Starts());
        Assert.Equal(1, Ends(expectedRows));
        Assert.Equal(2, Count());
        Assert.Equal(expectedRows == 0 ? 0 : 1, KeyCount());
        Assert.Equal(0, Count("\"filter_text\" LIKE '%sample-%' OR \"filter_text\" LIKE '%absent%'"));
        if (expectedRows > 0)
        {
            using var sys = factory.CreateSystemObjectSpace("stream-audit-check");
            var end = Assert.Single(await sys.Audit.ReadsOfAsync<AuditPatient>(first));
            Assert.StartsWith("stream:", end.FilterText, StringComparison.Ordinal);
            Assert.Equal("stream-reader", end.Actor);
            Assert.Equal(expectedRows, end.RowCount);
            Assert.Equal(expectedRows > 1, end.KeysTruncated);
        }
    }

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task StartFailureStopsTheStatementAndOwesAZeroRowPair(bool async, bool ackLost)
    {
        var faults = new AuditFault();
        var queries = 0;
        using var factory = Factory(faults, () => queries++);
        Seed(factory);
        using var space = Open(factory);
        var before = queries;
        faults.Active = !ackLost;
        faults.LoseAck = ackLost;
        var delivered = 0;
        if (async)
        {
            await Assert.ThrowsAsync<OutageException>(async () =>
            {
                await foreach (var _ in space.Query<AuditPatient>().AsAsyncEnumerable()) delivered++;
            });
        }
        else
        {
            Assert.Throws<OutageException>(() =>
            {
                foreach (var _ in space.Query<AuditPatient>().AsEnumerable()) delivered++;
            });
        }
        Assert.Equal(before, queries);
        Assert.Equal(0, delivered);
        Assert.Equal(ackLost ? 1 : 0, Count());
        faults.Active = false;
        if (async) await space.CommitChangesAsync();
        else space.CommitChanges();
        Assert.Equal(1, Starts());
        Assert.Equal(1, Ends(0));
        Assert.Equal(2, Count());
        Assert.Equal(0, KeyCount());
        if (async) await space.CommitChangesAsync();
        else space.CommitChanges();
        Assert.Equal(2, Count());
    }

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task EndFailureIsOwedAndOnlyNormalCompletionThrows(bool async, bool early)
    {
        var faults = new AuditFault();
        using var factory = Factory(faults);
        var first = Seed(factory);
        using var space = Open(factory);
        var delivered = 0;
        var query = space.Query<AuditPatient>().OrderBy(p => p.Code);
        async Task Consume()
        {
            if (async)
            {
                await foreach (var _ in query.AsAsyncEnumerable())
                {
                    delivered++;
                    faults.Active = true;
                    if (early) break;
                }
            }
            else
            {
                foreach (var _ in query.AsEnumerable())
                {
                    delivered++;
                    faults.Active = true;
                    if (early) break;
                }
            }
        }
        if (early) await Consume();
        else await Assert.ThrowsAsync<OutageException>(Consume);
        Assert.Equal(early ? 1 : 3, delivered);
        Assert.Equal(1, Starts());
        Assert.Equal(1, Count());
        Assert.Throws<OutageException>(() => space.GetObjectByKey<AuditPatient>(first));
        faults.Active = false;
        if (async) await space.CommitChangesAsync();
        else space.CommitChanges();
        Assert.Equal(1, Ends(delivered));
        Assert.Equal(2, Count());
        Assert.Equal(1, KeyCount());
    }

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CancellationRecordsTheRowsAlreadyYieldedAndPreservesCancellation(bool async, bool failEnd)
    {
        var faults = new AuditFault();
        using var factory = Factory(faults);
        Seed(factory);
        using var space = Open(factory);
        var query = space.Query<AuditPatient>().OrderBy(p => p.Code);
        if (async)
        {
            using var cancellation = new CancellationTokenSource();
            await using var rows = query.AsAsyncEnumerable(cancellation.Token).GetAsyncEnumerator();
            Assert.True(await rows.MoveNextAsync());
            faults.Active = failEnd;
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rows.MoveNextAsync().AsTask());
        }
        else
        {
            using var rows = query.AsEnumerable().GetEnumerator();
            Assert.True(rows.MoveNext());
            faults.Active = failEnd;
            space.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => rows.MoveNext());
        }
        Assert.Equal(1, Starts());
        Assert.Equal(failEnd ? 1 : 2, Count());
        faults.Active = false;
        if (async) await space.CommitChangesAsync();
        else space.CommitChanges();
        Assert.Equal(1, Ends(1));
        Assert.Equal(2, Count());
        Assert.Equal(1, KeyCount());
    }

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ConsumerExceptionDoesNotLoseTheStreamEnd(bool async, bool failEnd)
    {
        var faults = new AuditFault();
        using var factory = Factory(faults);
        Seed(factory);
        using var space = Open(factory);
        if (async)
        {
            await Assert.ThrowsAsync<ConsumerException>(async () =>
            {
                await foreach (var _ in space.Query<AuditPatient>().AsAsyncEnumerable())
                {
                    faults.Active = failEnd;
                    throw new ConsumerException();
                }
            });
        }
        else
        {
            Assert.Throws<ConsumerException>(() =>
            {
                foreach (var _ in space.Query<AuditPatient>().AsEnumerable())
                {
                    faults.Active = failEnd;
                    throw new ConsumerException();
                }
            });
        }
        Assert.Equal(1, Starts());
        Assert.Equal(failEnd ? 1 : 2, Count());
        faults.Active = false;
        if (async) await space.CommitChangesAsync();
        else space.CommitChanges();
        Assert.Equal(1, Ends(1));
        Assert.Equal(2, Count());
    }

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ReaderExceptionAfterOneRowRecordsItsEndAndPreservesTheException(bool async, bool failEnd)
    {
        var faults = new AuditFault();
        var rows = 0;
        using var factory = Factory(faults, onStreamRow: () =>
        {
            if (++rows == 2)
            {
                faults.Active = failEnd;
                throw new ReaderException();
            }
        });
        Seed(factory);
        using var space = Open(factory);
        var delivered = 0;
        if (async)
        {
            await Assert.ThrowsAsync<ReaderException>(async () =>
            {
                await foreach (var _ in space.Query<AuditPatient>().AsAsyncEnumerable()) delivered++;
            });
        }
        else
        {
            Assert.Throws<ReaderException>(() =>
            {
                foreach (var _ in space.Query<AuditPatient>().AsEnumerable()) delivered++;
            });
        }
        Assert.Equal(1, delivered);
        Assert.Equal(1, Starts());
        Assert.Equal(failEnd ? 1 : 2, Count());
        faults.Active = false;
        if (async) await space.CommitChangesAsync();
        else space.CommitChanges();
        Assert.Equal(1, Ends(1));
        Assert.Equal(2, Count());
        Assert.Equal(1, KeyCount());
    }

    [ConformanceFact]
    public void RefusedStartPairCountsAsOneFailureInsideATransaction()
    {
        var faults = new AuditFault();
        using var factory = Factory(faults);
        var key = Seed(factory);
        using var space = Open(factory);
        var held = space.GetObjectByKey<AuditPatient>(key);
        Assert.NotNull(held);
        space.ExecuteInTransaction(_ =>
        {
            for (var i = 0; i < 51; i++)
            {
                faults.Active = true;
                Assert.Throws<OutageException>(() => space.Query<AuditPatient>().AsEnumerable().ToList());
                faults.Active = false;
                Assert.Same(held, space.GetObjectByKey<AuditPatient>(key));
            }
            // Counting both records independently would already have crossed the transaction's 100 failed-read limit.
            Assert.Equal(3, space.Query<AuditPatient>().Count());
        });
        Assert.Equal(51, Starts());
        Assert.Equal(51, Ends(0));
        Assert.Equal(104, Count());
    }

    [ConformanceFact]
    public void JoinedStreamRecordsBothAuditedClassesAtBothEnds()
    {
        var faults = new AuditFault();
        using var factory = Factory(faults);
        Seed(factory);
        using var space = Open(factory);
        var query = space.Query<AuditHookChild>().Join(space.Query<AuditHookParent>(), c => c.Name, p => p.Name,
            (c, p) => new { ChildName = c.Name, ParentName = p.Name });
        Assert.Single(query.AsEnumerable());
        Assert.Equal(2, Starts());
        Assert.Equal(2, Ends(1));
        Assert.Equal(4, Count());
        Assert.Equal(0, KeyCount());
    }

    [ConformanceFact]
    public void LogModeFlushesBothEntriesAndAnOutageDoesNotInterruptAStream()
    {
        var faults = new AuditFault();
        using (var factory = Factory(faults, mode: SpoAuditFailure.Log))
        {
            Seed(factory);
            using var space = Open(factory);
            foreach (var _ in space.Query<AuditPatient>().AsEnumerable()) break;
        }
        Assert.Equal(1, Starts());
        Assert.Equal(1, Ends(1));
        using (var factory = Factory(faults, mode: SpoAuditFailure.Log))
        {
            using var space = Open(factory);
            faults.Active = true;
            Assert.Equal(3, space.Query<AuditPatient>().AsEnumerable().Count());
        }
    }
}
