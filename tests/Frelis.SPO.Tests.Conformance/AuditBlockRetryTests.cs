using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public abstract class AuditBlockRetryTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class AuditClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 21, 8, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class AuditOutageException : Exception { }
    private sealed class RollBackTestBlockException : Exception { }

    private sealed class Faults
    {
        public string? FailingTable { get; set; }
        public bool LoseAck { get; set; }
        private bool auditWrite;
        public void BeforeWrite(string statement)
        {
            if (statement == "insert " + AuditTables.ReadName)
                auditWrite = true;
            if (FailingTable is { } table && statement == "insert " + table)
                throw new AuditOutageException();
        }
        public void AfterCommit()
        {
            var wasAudit = auditWrite;
            auditWrite = false;
            if (wasAudit && LoseAck)
            {
                LoseAck = false;
                throw new AuditOutageException();
            }
        }
    }

    private static ISpoExecutionContext Context() => SpoExecutionContext.Create(b => b.UserId = "audit-retry-user");

    private ISpoObjectSpaceFactory Factory(Faults faults, AuditClock clock, SpoAuditFailure failure = SpoAuditFailure.Block, Action<SpoQuery>? onQuery = null)
    {
        var provider = CommitFaultProvider.Wrap(NewProvider(), onWrite: faults.BeforeWrite, afterCommit: faults.AfterCommit, onQuery: onQuery);
        var definition = new SpoModelBuilder().AddModule<AuditReadsModule>().UseTimeProvider(clock)
            .UseAudit(SpoAuditLevel.Basic, o => o.NoSeals().ReadKeyCap(2).ReadAuditFailure(failure)).Define();
        return SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o => o.AllowSystemObjectSpace = true));
    }

    private static ISpoObjectSpace Open(ISpoObjectSpaceFactory factory) =>
        factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = Context() });

    private static (Guid First, Guid Second) Seed(ISpoObjectSpaceFactory factory)
    {
        using var space = Open(factory);
        var first = space.CreateObject<AuditPatient>();
        first.Code = "audit-filter-value";
        var second = space.CreateObject<AuditPatient>();
        second.Code = "audit-filter-value";
        space.CommitChanges();
        return (first.Id, second.Id);
    }

    private int ReadCount() => Convert.ToInt32(Db.Scalar($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\""), System.Globalization.CultureInfo.InvariantCulture);

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task OriginalReadRemainsOwedAcrossIdentityHitsAndAnAuditOutage(bool async, bool list)
    {
        var faults = new Faults();
        var clock = new AuditClock();
        using var factory = Factory(faults, clock);
        var (key, second) = Seed(factory);
        using var space = Open(factory);
        var pending = space.CreateObject<AuditNonReadItem>();
        pending.Title = "unsaved";
        faults.FailingTable = AuditTables.ReadName;
        var query = space.Query<AuditPatient>().Where(p => p.Code == "audit-filter-value");
        var firstTime = clock.Now.UtcDateTime;
        if (async)
        {
            if (list)
                await Assert.ThrowsAsync<AuditOutageException>(() => query.ToListAsync());
            else
                await Assert.ThrowsAsync<AuditOutageException>(() => space.GetObjectByKeyAsync<AuditPatient>(key));
            await Assert.ThrowsAsync<AuditOutageException>(() => space.GetObjectByKeyAsync<AuditPatient>(key));
            await Assert.ThrowsAsync<AuditOutageException>(() => space.CommitChangesAsync());
        }
        else
        {
            if (list)
                Assert.Throws<AuditOutageException>(() => query.ToList());
            else
                Assert.Throws<AuditOutageException>(() => space.GetObjectByKey<AuditPatient>(key));
            Assert.Throws<AuditOutageException>(() => space.GetObjectByKey<AuditPatient>(key));
            Assert.Throws<AuditOutageException>(() => space.CommitChanges());
        }
        Assert.Equal(0, ReadCount());
        Assert.Equal("unsaved", pending.Title);
        Assert.True(space.IsModified);
        Assert.True(space.IsNewObject(pending));
        Assert.True(space.IsModifiedObject(pending));
        Assert.False(space.IsObjectToDelete(pending));
        Assert.Equal(SpoPendingIntent.Insert, space.GetPendingIntent(pending));
        Assert.True(space.IsGranted(pending, nameof(AuditNonReadItem.Title)));
        Assert.False(space.IsErased(pending));
        Assert.Throws<AuditOutageException>(() => _ = space.ModifiedObjects);
        Assert.Throws<AuditOutageException>(() => space.GetOriginalValue(pending, nameof(AuditNonReadItem.Title)));
        faults.FailingTable = null;
        clock.Now = clock.Now.AddHours(1);
        var read = async ? (await space.GetObjectByKeyAsync<AuditPatient>(key))! : space.GetObjectByKey<AuditPatient>(key)!;
        Assert.Equal(key, read.Id);
        Assert.Equal(1, ReadCount());
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();
        using var sys = factory.CreateSystemObjectSpace("read-retry-check");
        var entry = Assert.Single(await sys.Audit.ReadsOfAsync<AuditPatient>(key));
        Assert.Equal(firstTime, entry.OccurredAtUtc);
        Assert.Equal("audit-retry-user", entry.Actor);
        Assert.Equal(list ? 2 : 1, entry.RowCount);
        if (list)
        {
            Assert.StartsWith("query", entry.FilterText, StringComparison.Ordinal);
            Assert.DoesNotContain("audit-filter-value", entry.FilterText, StringComparison.Ordinal);
            Assert.Equal(entry.Id, Assert.Single(await sys.Audit.ReadsOfAsync<AuditPatient>(second)).Id);
        }
        else
            Assert.Equal("get-by-key", entry.FilterText);
        Assert.Equal("unsaved", sys.GetObjectByKey<AuditNonReadItem>(pending.Id)!.Title);
    }

    [ConformanceFact]
    public void ReadAuditCommitAcknowledgementLostDoesNotDuplicateTheOriginalRecord()
    {
        var faults = new Faults();
        var clock = new AuditClock();
        using var factory = Factory(faults, clock);
        var (key, _) = Seed(factory);
        using var space = Open(factory);
        faults.LoseAck = true;
        Assert.Throws<AuditOutageException>(() => space.GetObjectByKey<AuditPatient>(key));
        Assert.Equal(1, ReadCount());
        Assert.Equal(key, space.GetObjectByKey<AuditPatient>(key)!.Id);
        Assert.Equal(1, ReadCount());
    }

    [ConformanceFact]
    public void AuditKeyInsertFailureAndBlockRollbackRetainExactlyTheOriginalOwedRead()
    {
        var faults = new Faults();
        var clock = new AuditClock();
        using var factory = Factory(faults, clock);
        var (key, _) = Seed(factory);
        using var space = Open(factory);
        var originalTime = clock.Now.UtcDateTime;
        Assert.Throws<RollBackTestBlockException>(() => space.ExecuteInTransaction(_ =>
        {
            // The read header was written before the key insert failed. A retry in this same transaction must be atomic.
            faults.FailingTable = AuditTables.ReadKeyName;
            Assert.Throws<AuditOutageException>(() => space.GetObjectByKey<AuditPatient>(key));
            faults.FailingTable = null;
            clock.Now = clock.Now.AddMinutes(1);
            Assert.Equal(key, space.GetObjectByKey<AuditPatient>(key)!.Id);
            Assert.Equal(key, space.GetObjectByKey<AuditPatient>(key)!.Id);
            throw new RollBackTestBlockException();
        }));
        Assert.Equal(0, ReadCount());
        Assert.Equal(key, space.GetObjectByKey<AuditPatient>(key)!.Id);
        Assert.Equal(1, ReadCount());
        using var sys = factory.CreateSystemObjectSpace("read-retry-check");
        Assert.Equal(originalTime, Assert.Single(sys.Audit.ReadsOf<AuditPatient>(key)).OccurredAtUtc);
    }

    [ConformanceFact]
    public void AnExistingNestedSpaceAndAStreamCannotReturnDataWhileTheRootOwesARead()
    {
        var faults = new Faults();
        var clock = new AuditClock();
        using var factory = Factory(faults, clock);
        var (key, _) = Seed(factory);
        using var space = Open(factory);
        using var child = space.CreateNestedObjectSpace();
        faults.FailingTable = AuditTables.ReadName;
        Assert.Throws<AuditOutageException>(() => space.GetObjectByKey<AuditPatient>(key));
        Assert.Throws<AuditOutageException>(() => child.GetObjectByKey<AuditPatient>(key));
        Assert.Throws<AuditOutageException>(() => space.Query<AuditPatient>().AsEnumerable().First());
        // Disposing while the audit store stays away must not throw.
    }


    [ConformanceFact]
    public async Task AlreadyLoadedGeneratedReferenceAndCollectionCheckTheOwedRead()
    {
        var faults = new Faults();
        var provider = CommitFaultProvider.Wrap(NewProvider(), onWrite: faults.BeforeWrite);
        var definition = new SpoModelBuilder().AddModule<CompanyModeModule>().UseCompanyMode()
            .UseAudit(SpoAuditLevel.Reads, a => a.NoSeals()).Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
        var company = new Guid("0195f3a0-0000-7000-8000-000000000c01");
        var context = SpoExecutionContext.Create(b => { b.CurrentCompanyId = company; b.UserId = "navigation-reader"; });
        using (var seed = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context }))
        {
            var invoice = seed.CreateObject<CmInvoice>(1);
            invoice.Customer = seed.CreateObject<CmCustomer>(1);
            invoice.Lines.Add(seed.CreateObject<CmLine>(1));
            seed.CreateObject<CmInvoice>(2);
            seed.CommitChanges();
        }
        using var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });
        var owner = (await space.GetObjectByKeyAsync<CmInvoice>(1))!;
        space.Load(owner, i => i.Customer);
        space.Load(owner, i => i.Lines);
        Assert.True(owner.Lines.IsLoaded);
        faults.FailingTable = AuditTables.ReadName;
        await Assert.ThrowsAsync<AuditOutageException>(() => space.GetObjectByKeyAsync<CmInvoice>(2));
        Assert.Throws<AuditOutageException>(() => _ = owner.Customer);
        Assert.Throws<AuditOutageException>(() => _ = owner.Lines.Count);
        await Assert.ThrowsAsync<AuditOutageException>(() => owner.Lines.LoadAsync());
        faults.FailingTable = null;
        Assert.Equal(1, owner.Customer!.Id);
        Assert.Single(owner.Lines);

        // Closing the Space while another entry is owed discards its pending records, while navigation remains guarded.
        faults.FailingTable = AuditTables.ReadName;
        await Assert.ThrowsAsync<AuditOutageException>(() => space.Query<CmInvoice>().ToListAsync());
        space.Dispose();
        Assert.Throws<ObjectDisposedException>(() => _ = owner.Customer);
        Assert.Throws<ObjectDisposedException>(() => _ = owner.Lines.Count);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => owner.Lines.LoadAsync());
    }

    [ConformanceFact]
    public void LogModeRetainsItsBestEffortSemanticsDuringAnOutage()
    {
        var faults = new Faults();
        var clock = new AuditClock();
        using var factory = Factory(faults, clock, SpoAuditFailure.Log);
        var (key, _) = Seed(factory);
        faults.FailingTable = AuditTables.ReadName;
        using var space = Open(factory);
        var patient = space.GetObjectByKey<AuditPatient>(key)!;
        Assert.Same(patient, space.GetObjectByKey<AuditPatient>(key));
        Assert.Equal(2, space.Query<AuditPatient>().ToList().Count);
        space.CreateObject<AuditNonReadItem>().Title = "saved during logging outage";
        space.CommitChanges();
    }

    [ConformanceFact]
    public void OneHundredFailedReadsBoundTheDebtInAnOpenBlock()
    {
        var faults = new Faults();
        var clock = new AuditClock();
        using var factory = Factory(faults, clock);
        var (key, _) = Seed(factory);
        using var space = Open(factory);
        space.ExecuteInTransaction(_ =>
        {
            for (var i = 0; i < 100; i++)
            {
                faults.FailingTable = AuditTables.ReadName;
                Assert.Throws<AuditOutageException>(() => space.Query<AuditPatient>().ToList());
                faults.FailingTable = null;
                if (i < 99)
                    Assert.Equal(key, space.GetObjectByKey<AuditPatient>(key)!.Id);
            }
            // Even with the store back, no further read may escape the limit until the transaction has ended.
            Assert.Throws<AuditOutageException>(() => space.GetObjectByKey<AuditPatient>(key));
            Assert.Throws<AuditOutageException>(() => space.Query<AuditPatient>().ToList());
        });
        Assert.Equal(100, ReadCount());
        Assert.Equal(key, space.GetObjectByKey<AuditPatient>(key)!.Id);
        Assert.Equal(100, ReadCount());
    }

    [ConformanceTheory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task HookReadDebtParticipatesInNormalCommitAndSurvivesItsRollback(bool async, bool recoverInside, bool rollBackAfterPayment)
    {
        var faults = new Faults();
        var clock = new AuditClock();
        var provider = CommitFaultProvider.Wrap(NewProvider(), onWrite: faults.BeforeWrite, afterCommit: faults.AfterCommit);
        var definition = new SpoModelBuilder().AddModule<AuditReadsModule>().AddModule<AuditHookModule>().UseTimeProvider(clock)
            .UseAudit(SpoAuditLevel.Basic, o => o.NoSeals().ReadKeyCap(2)).Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o => o.AllowSystemObjectSpace = true));
        var (key, _) = Seed(factory);
        using var space = Open(factory);
        var trigger = space.CreateObject<AuditHookTrigger>();
        trigger.Name = "unsaved";
        var originalTime = clock.Now.UtcDateTime;
        AuditHookTrigger.ReadInHook = async (phase, asyncForm) =>
        {
            if (phase != "inside") return;
            faults.FailingTable = AuditTables.ReadKeyName;
            if (asyncForm)
                await Assert.ThrowsAsync<AuditOutageException>(() => space.Query<AuditPatient>().ToListAsync());
            else
                Assert.Throws<AuditOutageException>(() => space.Query<AuditPatient>().ToList());
            if (recoverInside)
            {
                faults.FailingTable = null;
                clock.Now = clock.Now.AddHours(1);
                var recovered = asyncForm ? await space.GetObjectByKeyAsync<AuditPatient>(key) : space.GetObjectByKey<AuditPatient>(key);
                Assert.Equal(key, recovered!.Id);
                if (rollBackAfterPayment)
                    throw new RollBackTestBlockException();
            }
        };
        try
        {
            if (recoverInside && !rollBackAfterPayment)
            {
                if (async) await space.CommitChangesAsync();
                else space.CommitChanges();
                Assert.Equal(1, ReadCount());
            }
            else
            {
                // The hook swallows the original outage, but a commit with the still unpaid read cannot succeed.
                if (rollBackAfterPayment)
                {
                    if (async) await Assert.ThrowsAsync<RollBackTestBlockException>(() => space.CommitChangesAsync());
                    else Assert.Throws<RollBackTestBlockException>(() => space.CommitChanges());
                }
                else
                {
                    if (async) await Assert.ThrowsAsync<AuditOutageException>(() => space.CommitChangesAsync());
                    else Assert.Throws<AuditOutageException>(() => space.CommitChanges());
                }
                Assert.Equal(0, ReadCount());
                Assert.Equal("unsaved", trigger.Name);
                faults.FailingTable = null;
                clock.Now = clock.Now.AddHours(1);
                Assert.Equal(key, (async ? await space.GetObjectByKeyAsync<AuditPatient>(key) : space.GetObjectByKey<AuditPatient>(key))!.Id);
                Assert.Equal(1, ReadCount());
            }
        }
        finally
        {
            AuditHookTrigger.ReadInHook = null;
        }
        Assert.Equal(key, space.GetObjectByKey<AuditPatient>(key)!.Id);
        Assert.Equal(1, ReadCount());
        using var sys = factory.CreateSystemObjectSpace("hook-debt-check");
        var entry = Assert.Single(await sys.Audit.ReadsOfAsync<AuditPatient>(key));
        Assert.Equal(originalTime, entry.OccurredAtUtc);
        Assert.Equal(2, entry.RowCount);
    }

    [ConformanceFact]
    public void RollbackOfInnerSavepointMakesItsPaidReadOwedAgain()
    {
        var faults = new Faults();
        var clock = new AuditClock();
        using var factory = Factory(faults, clock);
        var (key, _) = Seed(factory);
        using var space = Open(factory);
        space.ExecuteInTransaction(_ =>
        {
            Assert.Throws<RollBackTestBlockException>(() => space.ExecuteInTransaction(_ =>
            {
                faults.FailingTable = AuditTables.ReadKeyName;
                Assert.Throws<AuditOutageException>(() => space.GetObjectByKey<AuditPatient>(key));
                faults.FailingTable = null;
                Assert.Equal(key, space.GetObjectByKey<AuditPatient>(key)!.Id);
                throw new RollBackTestBlockException();
            }));
            faults.FailingTable = AuditTables.ReadName;
            Assert.Throws<AuditOutageException>(() => space.GetObjectByKey<AuditPatient>(key));
            faults.FailingTable = null;
            Assert.Equal(key, space.GetObjectByKey<AuditPatient>(key)!.Id);
        });
        Assert.Equal(1, ReadCount());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommitPaysTheOwedReadWithoutRequiringAnotherRead(bool async)
    {
        var faults = new Faults();
        var clock = new AuditClock();
        using var factory = Factory(faults, clock);
        var (key, _) = Seed(factory);
        using var space = Open(factory);
        var pending = space.CreateObject<AuditNonReadItem>();
        pending.Title = "unsaved";
        faults.FailingTable = AuditTables.ReadName;
        if (async) await Assert.ThrowsAsync<AuditOutageException>(() => space.GetObjectByKeyAsync<AuditPatient>(key));
        else Assert.Throws<AuditOutageException>(() => space.GetObjectByKey<AuditPatient>(key));
        faults.FailingTable = null;
        if (async) await space.CommitChangesAsync();
        else space.CommitChanges();
        Assert.Equal(1, ReadCount());
        using var check = Open(factory);
        Assert.Equal("unsaved", check.GetObjectByKey<AuditNonReadItem>(pending.Id)!.Title);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReadOfSeveralAuditedClassesKeepsEveryUnwrittenEntry(bool raw)
    {
        var faults = new Faults();
        var provider = CommitFaultProvider.Wrap(NewProvider(), onWrite: faults.BeforeWrite, afterCommit: faults.AfterCommit);
        var definition = new SpoModelBuilder().AddModule<AuditHookModule>()
            .UseAudit(SpoAuditLevel.Basic, o => o.NoSeals()).Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
        using (var seed = Open(factory))
        {
            var parent = seed.CreateObject<AuditHookParent>();
            parent.Name = "parent";
            var child = seed.CreateObject<AuditHookChild>();
            child.Parent = parent;
            child.Name = parent.Name;
            seed.CommitChanges();
        }
        using var space = Open(factory);
        faults.FailingTable = AuditTables.ReadName;
        if (raw)
            Assert.Throws<AuditOutageException>(() => space.SqlQuery<int>($"SELECT COUNT(*) FROM {SpoSql.Table<AuditHookParent>()} CROSS JOIN {SpoSql.Table<AuditHookChild>()}",
                new SpoSqlOptions { Tables = [typeof(AuditHookParent), typeof(AuditHookChild)], AcceptNotEnforcedReadOnly = true }).ToList());
        else
            Assert.Throws<AuditOutageException>(() => space.Query<AuditHookChild>().Join(space.Query<AuditHookParent>(), c => c.Name, p => p.Name, (c, p) => new { ChildName = c.Name, ParentName = p.Name }).ToList());
        faults.FailingTable = null;
        space.CommitChanges();
        Assert.Equal(2, ReadCount());
    }

    [ConformanceFact]
    public void TheDebtPrecedesNewDataStatementsAsWellAsIdentityHits()
    {
        var faults = new Faults();
        var clock = new AuditClock();
        var dataQueries = 0;
        using var factory = Factory(faults, clock, onQuery: _ => dataQueries++);
        var (key, _) = Seed(factory);
        using var space = Open(factory);
        faults.FailingTable = AuditTables.ReadName;
        Assert.Throws<AuditOutageException>(() => space.GetObjectByKey<AuditPatient>(key));
        var priorQueries = dataQueries;
        var query = space.Query<AuditPatient>();
        Assert.Throws<AuditOutageException>(() => query.ToList());
        Assert.Throws<AuditOutageException>(() => query.Select(p => p.Code).ToList());
        Assert.Throws<AuditOutageException>(() => query.Count());
        Assert.Throws<AuditOutageException>(() => space.Refresh());
        Assert.Equal(priorQueries, dataQueries);
        Assert.Throws<AuditOutageException>(() => space.GetObjectByKey<AuditPatient>(key));
    }
}
