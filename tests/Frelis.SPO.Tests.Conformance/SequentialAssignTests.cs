using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum SaKind
{
    Sale,
    Credit,
}

/// <summary>
/// A document with three numbers: one per device and year, assigned when the document is finalized; a ticket for every row, one
/// series for the class, assigned at insert; and a slip per kind.
/// </summary>
[SpoEntity("9f4b5c63-4d5e-4f70-b182-8c9d0e1f2a01")]
public partial class SaInvoice : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string DeviceCode { get => field; set => SetPropertyValue(nameof(DeviceCode), ref field, value); } = "";
    [SpoField(2)] public int Year { get => field; set => SetPropertyValue(nameof(Year), ref field, value); }
    [SpoField(3)] public int Status { get => field; set => SetPropertyValue(nameof(Status), ref field, value); }
    [SpoField(4), SpoSequential(SeriesBy = new[] { nameof(DeviceCode), nameof(Year) }, AssignWhen = nameof(IsFinalized))] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
    [SpoField(5), SpoSequential] public int? Ticket { get => field; set => SetPropertyValue(nameof(Ticket), ref field, value); }
    [SpoField(6)] public SaKind Kind { get => field; set => SetPropertyValue(nameof(Kind), ref field, value); }
    [SpoField(7), SpoSequential(SeriesBy = new[] { nameof(Kind) })] public long? Slip { get => field; set => SetPropertyValue(nameof(Slip), ref field, value); }
    [SpoField(8)] public string Formatted { get => field; set => SetPropertyValue(nameof(Formatted), ref field, value); } = "";

    /// <summary>Read in memory when the commit assigns numbers.</summary>
    public bool IsFinalized => Status == 2;

    // Per test, not per process: two test classes use this entity and run in parallel, so a plain static would let the hook of
    // one test run inside the commit of another.
    private static readonly AsyncLocal<Action<SaInvoice, SpoSavingContext>?> ServerHook = new();

    /// <summary>What the server hook of the running test does with the number it sees. It belongs to the test that set it.</summary>
    public static Action<SaInvoice, SpoSavingContext>? Server
    {
        get => ServerHook.Value;
        set => ServerHook.Value = value;
    }

    protected override void OnSavingServer(SpoSavingContext save) => Server?.Invoke(this, save);
}

public sealed class SequentialModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SaInvoice.SpoMetadata];
}

/// <summary>
/// The assignment of sequential numbers inside the save (card P1.F8.3a, D-87): which objects get one, in which order, with one
/// statement per counter, continuing behind stored numbers, and in front of the server hooks.
/// </summary>
public abstract class SequentialAssignTests : ConformanceTests
{
    private readonly RecordingTrace _trace = new();

    protected SequentialAssignTests(ProviderFixture fixture) : base(fixture) => SaInvoice.Server = null;

    private SpoModel Model() => new SpoModelBuilder().AddModule<SequentialModule>().UseTrace(_trace).Build(NewProvider());

    private static SaInvoice Invoice(ISpoObjectSpace space, string device, int year, int status = 1, SaKind kind = SaKind.Sale)
    {
        var invoice = space.CreateObject<SaInvoice>();
        (invoice.DeviceCode, invoice.Year, invoice.Status, invoice.Kind) = (device, year, status, kind);
        return invoice;
    }

    // The statements of the counter table this commit ran.
    private int CounterStatements() =>
        _trace.Entries.Count(e => e.Id == SpoTraceEvent.CommandStart && e.Command!.Sql.Contains("spo_sequence", StringComparison.Ordinal));

    private long Scalar(string sql) => Convert.ToInt64(Db.Scalar(sql), System.Globalization.CultureInfo.InvariantCulture);

    [ConformanceFact]
    public void NumbersAreOneTwoThreeInTheOrderOfTheCommitAndTheNextCommitContinues()
    {
        var model = Model();
        using var space = Open(model);
        var (a, b, c) = (Invoice(space, "DEV1", 2026), Invoice(space, "DEV1", 2026), Invoice(space, "DEV1", 2026));
        Assert.Null(a.Ticket);

        space.CommitChanges();

        // The ticket has no AssignWhen: every inserted object gets one. Nullable int and nullable long both work.
        Assert.Equal((1, 2, 3), (a.Ticket, b.Ticket, c.Ticket));
        Assert.Equal((1L, 2L, 3L), (a.Slip, b.Slip, c.Slip));
        Assert.Equal(6L, Scalar("SELECT sum(\"Ticket\") FROM \"SaInvoice\""));

        var d = Invoice(space, "DEV1", 2026);
        space.CommitChanges();
        Assert.Equal((4, 4L), (d.Ticket, d.Slip));
        Assert.Equal(5L, Scalar("SELECT max(\"next_value\") FROM \"spo_sequence\""));

        // Another ObjectSpace reads the numbers as stored and goes on from the same counter.
        using var other = Open(model);
        Assert.Equal([1, 2, 3, 4], other.Query<SaInvoice>().OrderBy(i => i.Ticket).ToList().Select(i => i.Ticket!.Value));
        var e = Invoice(other, "DEV1", 2026);
        other.CommitChanges();
        Assert.Equal(5, e.Ticket);
    }

    [ConformanceFact]
    public void ObjectsOfTwoSeriesInOneCommitGetTheirNumbersWithOneStatementPerSeries()
    {
        var model = Model();
        using var space = Open(model);
        Open(model).Dispose();
        var first = Invoice(space, "DEV1", 2026, status: 2);
        var other = Invoice(space, "DEV2", 2026, status: 2, kind: SaKind.Credit);
        var second = Invoice(space, "DEV1", 2026, status: 2);
        _trace.Clear();

        space.CommitChanges();

        // Each series counts on its own, in the order of the commit.
        Assert.Equal((1L, 2L, 1L), (first.Number, second.Number, other.Number));
        Assert.Equal((1L, 2L, 1L), (first.Slip, second.Slip, other.Slip));
        Assert.Equal((1, 2, 3), (first.Ticket, other.Ticket, second.Ticket));
        // Five counters: two series of Number, one of Ticket, two of Slip. One statement each, whatever the number of objects.
        Assert.Equal(5, CounterStatements());
        Assert.Equal(5L, Scalar("SELECT count(*) FROM \"spo_sequence\""));

        // A third series, and one more object of the first.
        Invoice(space, "DEV1", 2027, status: 2);
        var third = Invoice(space, "DEV1", 2026, status: 2);
        space.CommitChanges();
        Assert.Equal(3L, third.Number);
        Assert.Equal(6L, Scalar("SELECT count(*) FROM \"spo_sequence\""));
    }

    [ConformanceFact]
    public void WithAssignWhenANumberComesInTheCommitInWhichTheConditionTurnsTrueAndStaysAfterwards()
    {
        var model = Model();
        Guid id;
        using (var space = Open(model))
        {
            var draft = Invoice(space, "DEV1", 2026, status: 1);
            space.CommitChanges();
            // No number while the condition is false, neither in memory nor stored.
            Assert.Equal(0L, draft.Number);
            Assert.Equal(0L, Scalar("SELECT \"Number\" FROM \"SaInvoice\""));
            id = draft.Id;

            draft.Formatted = "still a draft";
            space.CommitChanges();
            Assert.Equal(0L, draft.Number);
        }

        using (var space = Open(model))
        {
            var loaded = space.GetObjectByKey<SaInvoice>(id)!;
            loaded.Status = 2;
            _trace.Clear();
            space.CommitChanges();

            // The update of the loaded row carries the number.
            Assert.Equal(1L, loaded.Number);
            Assert.Equal(1L, Scalar("SELECT \"Number\" FROM \"SaInvoice\""));
            Assert.Equal(1, CounterStatements());

            // A later false does not take the number away, and no new one is given.
            loaded.Status = 1;
            space.CommitChanges();
            loaded.Status = 2;
            space.CommitChanges();
            Assert.Equal(1L, loaded.Number);
        }
        Assert.Equal(1L, Scalar("SELECT \"Number\" FROM \"SaInvoice\""));
        Assert.Equal(2L, Scalar("SELECT \"next_value\" FROM \"spo_sequence\" WHERE \"field_no\" = 4"));
    }

    [ConformanceFact]
    public void TheFirstUseOfASeriesContinuesBehindTheHighestStoredNumber()
    {
        var model = Model();
        using var space = Open(model);
        // Rows that already carry numbers and have no counter, as in a table that had numbers before the attribute: written past
        // the ObjectSpace, which gives a number only itself.
        Invoice(space, "DEV1", 2026, status: 1);
        Invoice(space, "DEV9", 2026, status: 1); // another series
        space.CommitChanges();
        Db.Execute("UPDATE \"SaInvoice\" SET \"Number\" = 7 WHERE \"DeviceCode\" = 'DEV1'");
        Db.Execute("UPDATE \"SaInvoice\" SET \"Number\" = 500 WHERE \"DeviceCode\" = 'DEV9'");
        Assert.Equal(0L, Scalar("SELECT count(*) FROM \"spo_sequence\" WHERE \"field_no\" = 4"));

        var next = Invoice(space, "DEV1", 2026, status: 2);
        space.CommitChanges();

        Assert.Equal(8L, next.Number);
        Assert.Equal(9L, Scalar("SELECT \"next_value\" FROM \"spo_sequence\" WHERE \"field_no\" = 4"));
    }

    [ConformanceFact]
    public void TheMaximumOfASeriesIsReadThroughTheUniqueIndexOfTheNumber()
    {
        var model = Model();
        using (var space = Open(model))
        {
            for (var i = 0; i < 300; i++)
                Invoice(space, "DEV" + (i % 3), 2020 + (i % 5), status: 2);
            space.CommitChanges();
        }

        // The start value of a series, as the counter statement asks for it, with literals so the plan can be read.
        var plan = Db.QueryPlan("SELECT MAX(\"Number\") FROM \"SaInvoice\" WHERE \"DeviceCode\" = 'DEV1' AND \"Year\" = 2026 AND \"Number\" IS NOT NULL AND \"Number\" <> 0");
        Assert.Contains("ux_SaInvoice_DeviceCode_Year_Number", plan, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AServerHookReadsTheAssignedNumber()
    {
        Db.ServerSharesTheTestFlow = true; // in remote mode the server's copies of the hooks run under this test's script
        var model = Model();
        using var space = Open(model);
        SaInvoice.Server = (invoice, _) => invoice.Formatted = $"{invoice.Number}/{invoice.DeviceCode}/{invoice.Year % 100}";
        var first = Invoice(space, "DEV1", 2026, status: 2);
        var second = Invoice(space, "DEV1", 2026, status: 2);

        space.CommitChanges();

        Assert.Equal(("1/DEV1/26", "2/DEV1/26"), (first.Formatted, second.Formatted));
        Assert.Equal("1/DEV1/26", Db.Scalar("SELECT \"Formatted\" FROM \"SaInvoice\" WHERE \"Number\" = 1"));
    }

    [ConformanceFact]
    public void AServerHookThatRejectsLeavesTheCounterWhereItWas()
    {
        Db.ServerSharesTheTestFlow = true; // in remote mode the server's copies of the hooks run under this test's script
        var model = Model();
        using (var space = Open(model))
        {
            Invoice(space, "DEV1", 2026, status: 2);
            space.CommitChanges();
        }
        Assert.Equal(2L, Scalar("SELECT \"next_value\" FROM \"spo_sequence\" WHERE \"field_no\" = 4"));

        using (var space = Open(model))
        {
            long seen = 0;
            SaInvoice.Server = (invoice, save) =>
            {
                seen = invoice.Number;
                save.Reject("NO", "Not today.");
            };
            Invoice(space, "DEV1", 2026, status: 2);
            Assert.ThrowsAny<Exception>(() => space.CommitChanges());
            // The hook saw the number the save would have had; the rollback took the counter back with everything else.
            Assert.Equal(2L, seen);
        }
        SaInvoice.Server = null;
        Assert.Equal(2L, Scalar("SELECT \"next_value\" FROM \"spo_sequence\" WHERE \"field_no\" = 4"));
        Assert.Equal(1L, Scalar("SELECT count(*) FROM \"SaInvoice\""));

        // The next save gets the number the refused one would have had: no gap.
        using var next = Open(model);
        var invoice = Invoice(next, "DEV1", 2026, status: 2);
        next.CommitChanges();
        Assert.Equal(2L, invoice.Number);
    }

    [ConformanceTheory]
    [InlineData("a'; DROP TABLE \"spo_sequence\"; --", "a")]
    [InlineData("x\" OR 1=1 --", "x")]
    [InlineData("s4:DEV1", "DEV1")] // a value that reads like a piece of a series key
    [InlineData("/* c */;", ";")]
    public void SeriesValuesAreDataAndFormDistinctSeries(string hostile, string plain)
    {
        var model = Model();
        using var space = Open(model);
        var (h1, p1, h2) = (Invoice(space, hostile, 2026, status: 2), Invoice(space, plain, 2026, status: 2), Invoice(space, hostile, 2026, status: 2));

        space.CommitChanges();

        Assert.Equal((1L, 2L, 1L), (h1.Number, h2.Number, p1.Number));
        Assert.Equal(2L, Scalar("SELECT count(*) FROM \"spo_sequence\" WHERE \"field_no\" = 4"));
        Assert.Contains("spo_sequence", Db.TableNames());
        // The key is stored as data, and no statement carries the value.
        Assert.DoesNotContain(_trace.Entries, e => e.Command is not null && e.Command.Sql.Contains(hostile, StringComparison.Ordinal));
    }

    [ConformanceFact]
    public async Task TheAsyncCommitAssignsTheSameWay()
    {
        var model = Model();
        using var space = Open(model);
        var (a, b) = (Invoice(space, "DEV1", 2026, status: 2), Invoice(space, "DEV1", 2026, status: 2));

        await space.CommitChangesAsync();

        Assert.Equal((1L, 2L), (a.Number, b.Number));
        Assert.Equal((1, 2), (a.Ticket, b.Ticket));
    }
}
