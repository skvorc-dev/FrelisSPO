#pragma warning disable SPO0090 // these tests commit once per pass on purpose: each pass is the commit they count, time or order
using System.Text.Json;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The administrative calls of sequential numbers (card P1.F8.4, D-87): start a series at a number, save supplied numbers, and
/// compare the counters with the stored numbers. A counter only moves upward.
/// </summary>
public abstract class SequentialAdminTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<SequentialModule>().Build(NewProvider());

    private static SaInvoice Invoice(ISpoObjectSpace space, string device = "DEV1", int year = 2026, long number = 0, SaKind kind = SaKind.Sale)
    {
        var invoice = space.CreateObject<SaInvoice>();
        (invoice.DeviceCode, invoice.Year, invoice.Status, invoice.Kind) = (device, year, 2, kind);
        if (number != 0)
            invoice.Number = number;
        return invoice;
    }

    private long Scalar(string sql) => Convert.ToInt64(Db.Scalar(sql), System.Globalization.CultureInfo.InvariantCulture);

    // The counter of the one series of Number the test uses.
    private long NextNumber() => Scalar("SELECT \"next_value\" FROM \"spo_sequence\" WHERE \"field_no\" = 4");

    private static string Code(Action call) => Assert.Throws<SpoObjectSpaceException>(call).Code;

    private ISpoObjectSpaceFactory AuditedFactory(bool tenant = false, ISpoTrace? trace = null)
    {
        var builder = new SpoModelBuilder().AddModule<SequentialModule>()
            .UseAudit(tenant ? SpoAuditLevel.Security : SpoAuditLevel.Changes, audit => audit.NoSeals());
        if (tenant)
            builder.UseTenantMode();
        if (trace is not null)
            builder.UseTrace(trace);
        return Db.CreateFactory(builder.Define(), options => options.AllowSystemObjectSpace = true);
    }

    [ConformanceFact]
    public async Task StartImportAndRepairWriteNumberAdministrationButACheckWritesNothing()
    {
        using var factory = AuditedFactory();
        using var space = factory.CreateSystemObjectSpace("administer invoice numbers");
        var series = SaInvoice.NumberSeries("DEV1", 2026);

        space.AuditReason = "start the invoice series";
        await space.SetNextNumberAsync(series, 1);
        Assert.Equal(1L, NextNumber());
        var start = Assert.Single(await space.Audit.Query().ByKind(SpoAuditKind.NumberAdministration).ToListAsync());
        Assert.Equal("system:administer invoice numbers", start.Actor);
        Assert.Equal(SaInvoice.SpoMetadata.Id.Value, start.EntityId);
        Assert.Contains("Number", start.Reason, StringComparison.Ordinal);
        Assert.Contains("DEV1", start.Reason, StringComparison.Ordinal);
        Assert.Contains("2026", start.Reason, StringComparison.Ordinal);
        Assert.Contains("old_next=1", start.Reason, StringComparison.Ordinal);
        Assert.Contains("new_next=1", start.Reason, StringComparison.Ordinal);
        Assert.Contains("start the invoice series", start.Reason, StringComparison.Ordinal);
        Assert.Equal("SPO1127", Code(() => space.SetNextNumber(series, 1)));

        using (space.AcceptSuppliedNumbers())
        {
            Invoice(space, number: 10);
            Invoice(space);
            await space.CommitChangesAsync();
        }
        Assert.Equal(12L, NextNumber());
        var afterImport = await space.Audit.Query().ByKind(SpoAuditKind.NumberAdministration).ToListAsync();
        Assert.Equal(2, afterImport.Count);
        var import = Assert.Single(afterImport, entry => entry.Id != start.Id);
        Assert.Contains("old_next=1", import.Reason, StringComparison.Ordinal);
        Assert.Contains("new_next=12", import.Reason, StringComparison.Ordinal);

        using (space.AcceptSuppliedNumbers())
        {
            Invoice(space, number: 9);
            await space.CommitChangesAsync();
        }
        Assert.Equal(2, (await space.Audit.Query().ByKind(SpoAuditKind.NumberAdministration).ToListAsync()).Count);
        Assert.Equal(12L, NextNumber());

        Db.Execute("""UPDATE "spo_sequence" SET "next_value" = 2 WHERE "field_no" = 4""");
        Assert.True((await space.CheckNumbersAsync<SaInvoice>(invoice => invoice.Number)).HasCountersBehind);
        Assert.Equal(2, (await space.Audit.Query().ByKind(SpoAuditKind.NumberAdministration).ToListAsync()).Count);
        await space.CheckNumbersAsync<SaInvoice>(invoice => invoice.Number, repair: true);
        var repair = Assert.Single(await space.Audit.Query().ByKind(SpoAuditKind.NumberAdministration).ToListAsync(),
            entry => entry.Id != start.Id && entry.Id != import.Id);
        Assert.Contains("old_next=2", repair.Reason, StringComparison.Ordinal);
        Assert.Contains("new_next=12", repair.Reason, StringComparison.Ordinal);
        Assert.Equal(12L, NextNumber());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APublicNumberProviderAdministersAndAuditsInTheSameTransaction(bool useAsync)
    {
        var provider = CommitFaultProvider.Wrap(NewProvider());
        provider.ForwardsRowLocks = false;
        var definition = new SpoModelBuilder().AddModule<SequentialModule>()
            .UseAudit(SpoAuditLevel.Changes, audit => audit.NoSeals()).Define();
        using var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, options => options.AllowSystemObjectSpace = true));
        using var space = factory.CreateSystemObjectSpace("administer number series");
        var series = SaInvoice.NumberSeries("DEV1", 2026);

        if (useAsync)
            await space.SetNextNumberAsync(series, 1);
        else
            space.SetNextNumber(series, 1);

        Assert.Equal(1, NextNumber());
        var start = Assert.Single(await space.Audit.Query().ByKind(SpoAuditKind.NumberAdministration).ToListAsync());
        Assert.Contains("new_next=1", start.Reason, StringComparison.Ordinal);

        using (space.AcceptSuppliedNumbers())
        {
            Invoice(space, number: 9);
            await space.CommitChangesAsync();
        }

        Assert.Equal(10, NextNumber());
        var imported = Assert.Single(await space.Audit.Query().ByKind(SpoAuditKind.NumberAdministration).ToListAsync(),
            entry => entry.Id != start.Id);
        Assert.Contains("old_next=1", imported.Reason, StringComparison.Ordinal);
        Assert.Contains("new_next=10", imported.Reason, StringComparison.Ordinal);

        Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
        {
            space.SetNextNumber(series, 100);
            throw new InvalidOperationException("discard transaction");
        }));
        Assert.Equal(10, NextNumber());
        Assert.Equal(2, (await space.Audit.Query().ByKind(SpoAuditKind.NumberAdministration).ToListAsync()).Count);
    }

    [ConformanceFact]
    public void ASeriesAlreadyAtTheLargestStoredNumberRefusesAnExactSet()
    {
        using var factory = AuditedFactory();
        using var space = factory.CreateSystemObjectSpace("administer number series");
        Invoice(space);
        space.CommitChanges();
        Db.Execute($"UPDATE \"SaInvoice\" SET \"Number\" = {long.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        Db.Execute("""DELETE FROM "spo_sequence" WHERE "field_no" = 4""");

        Assert.Equal(SpoObjectSpaceException.SequentialSeriesPast, Code(() => space.SetNextNumber(SaInvoice.NumberSeries("DEV1", 2026), 1)));
        Assert.Empty(space.Audit.Query().ByKind(SpoAuditKind.NumberAdministration).ToList());
        Assert.Equal(0L, Scalar("""SELECT COUNT(*) FROM "spo_sequence" WHERE "field_no" = 4"""));
    }

    [ConformanceFact]
    public void ADiscardedNumberChangeDoesNotLeaveAnAuditEntry()
    {
        using var factory = AuditedFactory();
        using var space = factory.CreateSystemObjectSpace("change a number and roll back");
        var series = SaInvoice.NumberSeries("DEV1", 2026);

        Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
        {
            space.SetNextNumber(series, 100);
            throw new InvalidOperationException("discard transaction");
        }));

        Assert.Empty(space.Audit.Query().ByKind(SpoAuditKind.NumberAdministration).ToList());
        Assert.Equal(0L, Scalar("""SELECT COUNT(*) FROM "spo_sequence" WHERE "field_no" = 4"""));
    }

    [ConformanceFact]
    public async Task DeniedNumberAdministrationRecordsTheRefusalWithoutSeriesValues()
    {
        using var factory = AuditedFactory(tenant: true);
        var tenant = Guid.CreateVersion7();
        using var user = factory.CreateObjectSpace(new SpoObjectSpaceOptions
        {
            Context = SpoExecutionContext.Create(context =>
            {
                context.TenantId = tenant;
                context.UserId = "invoice reader";
            }),
        });
        var series = SaInvoice.NumberSeries("SERIES", 2026);

        var denied = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => user.SetNextNumberAsync(series, 100));

        Assert.Equal(SpoObjectSpaceException.NumberAdministrationDenied, denied.Code);
        using var system = factory.CreateSystemObjectSpace("verify refusal", SpoTenantScope.ForTenant(tenant));
        Assert.Empty(await system.Audit.Query().ByKind(SpoAuditKind.NumberAdministration).ToListAsync());
        var audit = Assert.Single(await system.Audit.Query().ByKind(SpoAuditKind.Denied).ToListAsync());
        Assert.Equal("invoice reader", audit.Actor);
        Assert.Contains("SPO1176", audit.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("SERIES", audit.Reason, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void CommittingAnAdministrativeBlockKeepsTheCounterAndQuotesTheSeries()
    {
        using var factory = AuditedFactory();
        using var space = factory.CreateSystemObjectSpace("administer number series");
        const string device = "X\" reason=approved";
        var series = SaInvoice.NumberSeries(device, 2026);
        space.AuditReason = "changed by an administrator";

        space.ExecuteInTransaction(_ =>
        {
            space.SetNextNumber(series, 100);
        });

        Assert.Equal(100L, NextNumber());
        var entry = Assert.Single(space.Audit.Query().ByKind(SpoAuditKind.NumberAdministration).ToList());
        Assert.Contains($"DeviceCode=\"{JsonEncodedText.Encode(device)}\", Year=\"2026\"", entry.Reason, StringComparison.Ordinal);
        Assert.Contains("reason=changed by an administrator", entry.Reason, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void RefusingAnAlreadyUsedNumberDoesNotCreateAMissingCounterOrAuditEntry()
    {
        using var factory = AuditedFactory();
        using var space = factory.CreateSystemObjectSpace("start an existing series");
        Invoice(space);
        Invoice(space);
        space.CommitChanges();
        Db.Execute("""DELETE FROM "spo_sequence" WHERE "field_no" = 4""");

        Assert.Equal("SPO1127", Code(() => space.SetNextNumber(SaInvoice.NumberSeries("DEV1", 2026), 2)));

        Assert.Equal(0L, Scalar("""SELECT COUNT(*) FROM "spo_sequence" WHERE "field_no" = 4"""));
        Assert.Empty(space.Audit.Query().ByKind(SpoAuditKind.NumberAdministration).ToList());
    }

    [ConformanceFact]
    public void UnauditedNumberAdministrationSendsOnlyTheOriginalCounterStatement()
    {
        var trace = new RecordingTrace();
        var definition = new SpoModelBuilder().AddModule<SequentialModule>().UseTrace(trace).Define();
        using var factory = Db.CreateFactory(definition);
        factory.Activate();
        using var space = factory.CreateObjectSpace();
        trace.Clear();

        space.SetNextNumber(SaInvoice.NumberSeries("DEV1", 2026), 100);

        Assert.Single(trace.Entries, entry => entry.Id == SpoTraceEvent.CommandFinish
            && entry.Command?.Sql.Contains("spo_sequence", StringComparison.OrdinalIgnoreCase) == true);
        Assert.DoesNotContain(trace.Entries, entry => entry.Command?.Sql.Contains("spo_audit", StringComparison.OrdinalIgnoreCase) == true);
    }

    private sealed class FirstUseTrace : ISpoTrace, IDisposable
    {
        private readonly ManualResetEventSlim release = new();
        private int counterReads;
        public bool IsActive => true;
        public TaskCompletionSource Missing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int CounterReads => Volatile.Read(ref counterReads);
        public void CommandStart(SpoTraceCommand command) { }
        public void FirstRow(SpoTraceCommand command) { }
        public void CommandFinish(SpoTraceCommand command)
        {
            if (!command.Sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
                || !command.Sql.Contains("spo_sequence", StringComparison.OrdinalIgnoreCase))
                return;
            Interlocked.Increment(ref counterReads);
            if (command.Rows == 0 && Missing.TrySetResult() && !release.Wait(TimeSpan.FromSeconds(15)))
                throw new TimeoutException("The concurrent allocation did not finish in time.");
        }
        public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception) { }
        public void Message(SpoTraceEvent id, string message) { }
        public void Release() => release.Set();
        public void Dispose() => release.Dispose();
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdministeringTheFirstNumberReportsTheCounterCreatedByAConcurrentSave(bool useAsync)
    {
        // SQLite holds its database write lock before the read; only the row-lock providers can both see an absent counter.
        var sqlite = string.Equals(NewProvider().Name, "SQLite", StringComparison.OrdinalIgnoreCase);
        using var pause = new FirstUseTrace();
        using var factory = AuditedFactory(trace: sqlite ? null : pause);
        await factory.ActivateAsync();
        using var admin = factory.CreateSystemObjectSpace("start a series");
        using var save = factory.CreateSystemObjectSpace("allocate the first invoice");
        var series = SaInvoice.NumberSeries("DEV1", 2026);

        var starting = Task.Run(() =>
        {
            if (useAsync)
                return admin.SetNextNumberAsync(series, 100);
            admin.SetNextNumber(series, 100);
            return Task.CompletedTask;
        });
        SaInvoice first;
        try
        {
            if (!sqlite)
                await pause.Missing.Task.WaitAsync(TimeSpan.FromSeconds(12));
            first = Invoice(save);
            if (useAsync)
                await save.CommitChangesAsync();
            else
                save.CommitChanges();
        }
        finally
        {
            pause.Release();
            await starting;
        }

        var audit = Assert.Single(await admin.Audit.Query().ByKind(SpoAuditKind.NumberAdministration).ToListAsync());
        if (sqlite)
            Assert.Contains(first.Number, new[] { 1L, 100L });
        else
        {
            Assert.Equal(1L, first.Number);
            Assert.True(pause.CounterReads >= 2);
        }
        Assert.Contains(first.Number == 1L ? "old_next=2" : "old_next=1", audit.Reason, StringComparison.Ordinal);
        Assert.Contains("new_next=100", audit.Reason, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void SetNextNumberStartsAnEmptySeriesAndOnlyMovesUpward()
    {
        var model = Model();
        using var space = Open(model);
        var series = SaInvoice.NumberSeries("DEV1", 2026);

        space.SetNextNumber(series, 1235);
        var first = Invoice(space);
        space.CommitChanges();
        Assert.Equal(1235L, first.Number);
        Assert.Equal(1236L, NextNumber());

        // Lower than the counter, the stored number itself, and the place the counter already is: nothing changes.
        var past = Assert.Throws<SpoObjectSpaceException>(() => space.SetNextNumber(series, 1000));
        Assert.Equal((SpoObjectSpaceException.SequentialSeriesPast, "SPO1127"), (past.Code, past.Code));
        Assert.Contains("SaInvoice", past.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("DEV1", past.Message, StringComparison.Ordinal);
        Assert.Equal("SPO1127", Code(() => space.SetNextNumber(series, 1235)));
        Assert.Equal("SPO1127", Code(() => space.SetNextNumber(series, 1236)));
        Assert.Equal(1236L, NextNumber());

        space.SetNextNumber(series, 2000);
        var second = Invoice(space);
        // Another series is not touched.
        var other = Invoice(space, "DEV2");
        space.CommitChanges();
        Assert.Equal((2000L, 1L), (second.Number, other.Number));
    }

    [ConformanceFact]
    public void SetNextNumberLooksAtTheStoredNumbersWhenThereIsNoCounter()
    {
        var model = Model();
        using var space = Open(model);
        Invoice(space);
        Invoice(space);
        space.CommitChanges();
        // Numbers 1 and 2, and no counter: as in a table that had numbers before the attribute.
        Db.Execute("DELETE FROM \"spo_sequence\" WHERE \"field_no\" = 4");
        var series = SaInvoice.NumberSeries("DEV1", 2026);

        Assert.Equal("SPO1127", Code(() => space.SetNextNumber(series, 1)));
        Assert.Equal("SPO1127", Code(() => space.SetNextNumber(series, 2)));
        Assert.Equal(0L, Scalar("SELECT count(*) FROM \"spo_sequence\" WHERE \"field_no\" = 4"));

        space.SetNextNumber(series, 3);
        Assert.Equal(3L, NextNumber());
    }

    [ConformanceFact]
    public async Task SetNextNumberAsyncAndTheSeriesWithoutFieldsAndTheEnumSeries()
    {
        var model = Model();
        using var space = Open(model);

        await space.SetNextNumberAsync(SaInvoice.TicketSeries(), 50);
        await space.SetNextNumberAsync(SaInvoice.SlipSeries(SaKind.Credit), 70);
        var (sale, credit) = (Invoice(space), Invoice(space, kind: SaKind.Credit));
        await space.CommitChangesAsync();

        Assert.Equal((50, 51), (sale.Ticket, credit.Ticket));
        Assert.Equal((1L, 70L), (sale.Slip, credit.Slip));
        await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.SetNextNumberAsync(SaInvoice.TicketSeries(), 50));
    }

    [ConformanceFact]
    public void SetNextNumberRefusesWhatIsNotASeriesOfTheModel()
    {
        var model = Model();
        using var space = Open(model);
        var id = SaInvoice.SpoMetadata.Id;

        Assert.Throws<ArgumentOutOfRangeException>(() => space.SetNextNumber(SaInvoice.NumberSeries("DEV1", 2026), 0));
        // An int number cannot go past what an int holds.
        Assert.Throws<ArgumentOutOfRangeException>(() => space.SetNextNumber(SaInvoice.TicketSeries(), (long)int.MaxValue + 1));
        Assert.Throws<ArgumentException>(() => space.SetNextNumber(new SpoSeries(id, 4, ["DEV1"]), 5)); // one value short
        Assert.Throws<ArgumentException>(() => space.SetNextNumber(new SpoSeries(id, 4, ["DEV1", 2026L]), 5)); // a long for an int field
        Assert.Throws<ArgumentException>(() => space.SetNextNumber(new SpoSeries(id, 1, []), 5)); // not a sequential property
        Assert.Throws<ArgumentException>(() => space.SetNextNumber(new SpoSeries(new EntityId(Guid.NewGuid()), 4, []), 5));
        Assert.Equal(0L, Scalar("SELECT count(*) FROM \"spo_sequence\""));
    }

    [ConformanceFact]
    public void SetNextNumberInsideABlockStandsOrFallsWithTheBlock()
    {
        var model = Model();
        using var space = Open(model);
        var series = SaInvoice.NumberSeries("DEV1", 2026);

        Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
        {
            space.SetNextNumber(series, 500);
            throw new InvalidOperationException("the block fails");
        }));
        Assert.Equal(0L, Scalar("SELECT count(*) FROM \"spo_sequence\""));

        SaInvoice? invoice = null;
        space.ExecuteInTransaction(_ =>
        {
            space.SetNextNumber(series, 500);
            invoice = Invoice(space);
            space.CommitChanges();
        });
        Assert.Equal(500L, invoice!.Number);
        Assert.Equal(501L, NextNumber());
    }

    [ConformanceTheory]
    [InlineData("a'; DROP TABLE \"spo_sequence\"; --")]
    [InlineData("x\" OR 1=1 --")]
    [InlineData("/* c */;")]
    public void SeriesValuesOfTheAdministrativeCallsAreData(string hostile)
    {
        var model = Model();
        using var space = Open(model);

        space.SetNextNumber(SaInvoice.NumberSeries(hostile, 2026), 7);
        var (mine, plain) = (Invoice(space, hostile), Invoice(space, "plain"));
        space.CommitChanges();
        Assert.Equal((7L, 1L), (mine.Number, plain.Number));

        Db.Execute("UPDATE \"spo_sequence\" SET \"next_value\" = 1 WHERE \"field_no\" = 4");
        var check = space.CheckNumbers<SaInvoice>(i => i.Number, repair: true);
        Assert.Equal(2, check.Entries.Count);
        Assert.Contains(check.Entries, e => (string)e.SeriesValues[0] == hostile && e.HighestNumber == 7 && e.State == SpoNumberCheckState.Repaired);
        Assert.Contains("spo_sequence", Db.TableNames());
        Assert.Equal(2L, Scalar("SELECT count(*) FROM \"spo_sequence\" WHERE \"field_no\" = 4 AND \"next_value\" > 1"));
    }

    [ConformanceFact]
    public void ASaverAndSetNextNumberOnTwoConnectionsNeverGiveANumberBelowTheNewStart()
    {
        var model = Model();
        // The schema exists before the two connections start: this test is about the counter, not about two first opens at once.
        Open(model).Dispose();
        const long start = 1000;
        var returned = 0;
        var saved = new List<(bool StartedAfter, long Number)>();

        var saver = Task.Run(() =>
        {
            using var space = Open(model);
            for (var i = 0; i < 20; i++)
            {
                var after = Volatile.Read(ref returned) == 1;
                var invoice = Invoice(space);
                space.CommitChanges();
                saved.Add((after, invoice.Number));
            }
        });
        using (var admin = Open(model))
        {
            admin.SetNextNumber(SaInvoice.NumberSeries("DEV1", 2026), start);
            Volatile.Write(ref returned, 1);
        }
        saver.GetAwaiter().GetResult();

        // Whichever came first: every save that started after the call returned is at or past the start, and no number is used twice.
        Assert.All(saved.Where(s => s.StartedAfter), s => Assert.True(s.Number >= start));
        Assert.Equal(saved.Count, saved.Select(s => s.Number).Distinct().Count());
        // At the start, not past it: when every save finished before the call, nothing has taken the start yet.
        Assert.True(NextNumber() >= start);
    }

    [ConformanceFact]
    public void InsideTheScopeSuppliedNumbersAreStoredAndTheOthersGoOnBehindThem()
    {
        var model = Model();
        using var space = Open(model);

        SaInvoice[] supplied, numbered;
        using (space.AcceptSuppliedNumbers())
        {
            supplied = [Invoice(space, number: 10), Invoice(space, number: 11), Invoice(space, number: 12)];
            numbered = [Invoice(space), Invoice(space)];
            space.CommitChanges();
        }

        Assert.Equal([10L, 11L, 12L], supplied.Select(i => i.Number));
        Assert.Equal([13L, 14L], numbered.Select(i => i.Number));
        Assert.Equal(15L, NextNumber());
        Assert.Equal(5L, Scalar("SELECT count(*) FROM \"SaInvoice\" WHERE \"Number\" BETWEEN 10 AND 14"));
        // The other numbers of the same objects were not supplied and are assigned as always.
        Assert.Equal([1, 2, 3, 4, 5], supplied.Concat(numbered).Select(i => i.Ticket).Order());

        // Outside the scope a supplied number is refused again.
        Invoice(space, number: 20);
        Assert.Equal("SPO1124", Code(() => space.CommitChanges()));
    }

    [ConformanceFact]
    public void ASuppliedNumberAloneRaisesTheCounterAndOneBelowItFillsAHole()
    {
        var model = Model();
        using var space = Open(model);
        using var scope = space.AcceptSuppliedNumbers();

        Invoice(space, number: 40);
        space.CommitChanges();
        Assert.Equal(41L, NextNumber());

        // Below the counter: stored as given, the counter stays. Only the unique index guards it.
        var hole = Invoice(space, number: 5);
        space.CommitChanges();
        Assert.Equal((5L, 41L), (hole.Number, NextNumber()));

        var twice = Invoice(space, number: 40);
        var violation = Assert.Throws<SpoUniqueViolationException>(space.CommitChanges);
        Assert.Equal("ux_SaInvoice_DeviceCode_Year_Number", violation.Constraint);
        // A supplied number is the application's: the failed commit leaves it on the object.
        Assert.Equal(40L, twice.Number);
        Assert.Equal(2L, Scalar("SELECT count(*) FROM \"SaInvoice\""));

        // A stored number still never changes, also inside the scope.
        twice.Number = 0;
        space.CommitChanges();
        Assert.Equal(41L, twice.Number);
        twice.Number = 99;
        Assert.Equal("SPO1124", Code(() => space.CommitChanges()));
    }

    [ConformanceFact]
    public void TheScopeEndsWhenItIsDisposedAndScopesNest()
    {
        var model = Model();
        using var space = Open(model);
        var outer = space.AcceptSuppliedNumbers();
        var inner = space.AcceptSuppliedNumbers();
        inner.Dispose();
        inner.Dispose(); // once is enough; twice does not end the outer scope

        Invoice(space, number: 3);
        space.CommitChanges();
        outer.Dispose();

        var late = Invoice(space, number: 9);
        Assert.Equal("SPO1124", Code(() => space.CommitChanges()));
        late.Number = 0;
        space.CommitChanges();
        Assert.Equal(4L, late.Number);
    }

    [ConformanceFact]
    public void CheckNumbersReportsACounterBehindAndASeriesWithoutOneAndRepairRaisesOnlyWhatIsBehind()
    {
        var model = Model();
        using var space = Open(model);
        var last = Invoice(space);
        Invoice(space);
        Invoice(space);
        Invoice(space, "DEV2");
        Invoice(space, "DEV3", kind: SaKind.Credit);
        space.CommitChanges();
        // The highest number of DEV1 belongs to a soft-deleted row: it still counts.
        last = space.Query<SaInvoice>().Single(i => i.DeviceCode == "DEV1" && i.Number == 3);
        space.Delete(last);
        space.CommitChanges();

        var clean = space.CheckNumbers<SaInvoice>(i => i.Number);
        Assert.Empty(clean.Entries);
        Assert.Equal(3, clean.SeriesChecked);
        Assert.False(clean.HasCountersBehind);

        // DEV1: a counter set back by hand. DEV2: no counter. DEV3: a counter far ahead, which is in order.
        Db.Execute("UPDATE \"spo_sequence\" SET \"next_value\" = 2 WHERE \"field_no\" = 4 AND \"series_key\" LIKE '%DEV1%'");
        Db.Execute("DELETE FROM \"spo_sequence\" WHERE \"field_no\" = 4 AND \"series_key\" LIKE '%DEV2%'");
        Db.Execute("UPDATE \"spo_sequence\" SET \"next_value\" = 50 WHERE \"field_no\" = 4 AND \"series_key\" LIKE '%DEV3%'");

        var found = space.CheckNumbers<SaInvoice>(i => i.Number);
        Assert.True(found.HasCountersBehind);
        Assert.Equal(2, found.Entries.Count);
        var (behind, unused) = (found.Entries[0], found.Entries[1]);
        Assert.Equal(["DEV1", 2026], behind.SeriesValues);
        Assert.Equal((3L, 2L, SpoNumberCheckState.Behind), (behind.HighestNumber, behind.NextNumber, behind.State));
        Assert.Equal(["DEV2", 2026], unused.SeriesValues);
        Assert.Equal((1L, null, SpoNumberCheckState.StartsOnFirstUse), (unused.HighestNumber, unused.NextNumber, unused.State));
        // A check alone changes nothing.
        Assert.Equal(2L, Scalar("SELECT \"next_value\" FROM \"spo_sequence\" WHERE \"field_no\" = 4 AND \"series_key\" LIKE '%DEV1%'"));

        var repaired = space.CheckNumbers<SaInvoice>(i => i.Number, repair: true);
        Assert.False(repaired.HasCountersBehind);
        Assert.Equal([SpoNumberCheckState.Repaired, SpoNumberCheckState.StartsOnFirstUse], repaired.Entries.Select(e => e.State));
        Assert.Equal(4L, Scalar("SELECT \"next_value\" FROM \"spo_sequence\" WHERE \"field_no\" = 4 AND \"series_key\" LIKE '%DEV1%'"));
        // Never lowered, and no counter is made for a series that has none.
        Assert.Equal(50L, Scalar("SELECT \"next_value\" FROM \"spo_sequence\" WHERE \"field_no\" = 4 AND \"series_key\" LIKE '%DEV3%'"));
        Assert.Equal(0L, Scalar("SELECT count(*) FROM \"spo_sequence\" WHERE \"field_no\" = 4 AND \"series_key\" LIKE '%DEV2%'"));

        var next = Invoice(space);
        space.CommitChanges();
        Assert.Equal(4L, next.Number);
    }

    [ConformanceFact]
    public async Task CheckNumbersTakesEveryNumberTypeAndTheSeriesOfAnEnum()
    {
        var model = Model();
        using var space = Open(model);
        Invoice(space);
        Invoice(space, kind: SaKind.Credit);
        Invoice(space, kind: SaKind.Credit);
        await space.CommitChangesAsync();
        Db.Execute("UPDATE \"spo_sequence\" SET \"next_value\" = 1 WHERE \"field_no\" IN (5, 7)");

        // int? with one series for the class.
        var ticket = await space.CheckNumbersAsync<SaInvoice>(i => i.Ticket, repair: true);
        var only = Assert.Single(ticket.Entries);
        Assert.Empty(only.SeriesValues);
        Assert.Equal((3L, 1L, SpoNumberCheckState.Repaired), (only.HighestNumber, only.NextNumber, only.State));
        Assert.Equal(1, ticket.SeriesChecked);

        // long? by an enum: the series value comes back as the enum.
        var slip = await space.CheckNumbersAsync<SaInvoice>(i => i.Slip);
        Assert.Equal([SaKind.Sale, SaKind.Credit], slip.Entries.Select(e => e.SeriesValues[0]));
        Assert.Equal([1L, 2L], slip.Entries.Select(e => e.HighestNumber));
        Assert.Equal(4L, Scalar("SELECT \"next_value\" FROM \"spo_sequence\" WHERE \"field_no\" = 5"));

        // Not a sequential property.
        Assert.Throws<ArgumentException>(() => space.CheckNumbers<SaInvoice>(i => i.Year));
        Assert.Throws<ArgumentException>(() => space.CheckNumbers<SaInvoice>(i => i.Year + 1));
    }
}
