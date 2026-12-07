using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The migrations of a numbered property (card P1.F8.3b, D-87): adding the attribute creates the unique index and fails closed
/// on duplicate numbers, changing the series fields rebuilds the index and deletes the counters, removing it drops both, and a
/// replay equals a created schema.
/// </summary>
public abstract class SequentialMigrationTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private const string NumberIndex = "ux_SqInvoice_DeviceCode_Year_Number";
    private static readonly Guid Entity = SqInvoice.SpoMetadata.Id.Value;
    private static readonly SchemaIndexCondition NumberSet = SchemaIndexCondition.NotEqual("Number", 0);
    private static readonly SchemaIndexCondition TicketSet = SchemaIndexCondition.NotNull("Ticket").And(SchemaIndexCondition.NotEqual("Ticket", 0));

    private SpoModelBuilder Builder() => new SpoModelBuilder().AddModule<SequenceModule>();

    private void Apply(Action<SpoMigrationBuilder> up) => Db.ApplyOperations(new Ops(up).GetOperations());

    private long Scalar(string sql) => Convert.ToInt64(Db.Scalar(sql), System.Globalization.CultureInfo.InvariantCulture);

    private long Counters(int field) => Scalar($"SELECT count(*) FROM \"spo_sequence\" WHERE \"field_no\" = {field}");

    private static void Invoice(ISpoObjectSpace space, string device, int year)
    {
        var invoice = space.CreateObject<SqInvoice>();
        (invoice.DeviceCode, invoice.Year) = (device, year);
    }

    // A created database with numbers in three series: DEV1/2026 has 1 and 2, DEV1/2027 has 1, DEV2/2026 has 1. Tickets 1 to 4.
    private void Numbered()
    {
        using var space = Open(Builder().Build(NewProvider()));
        Invoice(space, "DEV1", 2026);
        Invoice(space, "DEV1", 2026);
        Invoice(space, "DEV1", 2027);
        Invoice(space, "DEV2", 2026);
        space.CommitChanges();
        Assert.Equal((3L, 1L), (Counters(4), Counters(5)));
    }

    [ConformanceFact]
    public void AddingTheIndexOverDuplicateNumbersFailsClosedAndNamesTheIndex()
    {
        Numbered();
        // The table as it is before the attribute is added: numbers, no index, and one number twice in a series.
        Apply(m => m.DropIndex("SqInvoice", NumberIndex));
        Db.Execute("UPDATE \"SqInvoice\" SET \"Number\" = 1 WHERE \"DeviceCode\" = 'DEV1' AND \"Year\" = 2026");

        var error = Assert.Throws<SpoMigrationOperationException>(() => Apply(m => m
            .CreateUniqueIndex("SqInvoice", NumberIndex, ["DeviceCode", "Year", "Number"], NumberSet)));

        Assert.Equal(SpoMigrationOperationException.DuplicateRowsCode, error.Code);
        Assert.Equal(("SqInvoice", NumberIndex), (error.Table, error.Index));
        Assert.Contains(NumberIndex, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("DEV1", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(NumberIndex, Db.SchemaFingerprint());

        // Made unique first, the same migration goes through.
        Db.Execute("UPDATE \"SqInvoice\" SET \"Number\" = \"Ticket\" WHERE \"DeviceCode\" = 'DEV1' AND \"Year\" = 2026");
        Apply(m => m.CreateUniqueIndex("SqInvoice", NumberIndex, ["DeviceCode", "Year", "Number"], NumberSet));
        Assert.Contains(NumberIndex, Db.SchemaFingerprint());
    }

    [ConformanceFact]
    public void ChangingTheSeriesRebuildsTheIndexAndDeletesTheCountersOfThatPropertyOnly()
    {
        Numbered();

        // By device alone, the numbers 1 of the two years are one number twice: fail closed, and nothing changed.
        var error = Assert.Throws<SpoMigrationOperationException>(() => Apply(m => m
            .DropIndex("SqInvoice", NumberIndex)
            .CreateUniqueIndex("SqInvoice", "ux_SqInvoice_DeviceCode_Number", ["DeviceCode", "Number"], NumberSet)
            .ResetSequence(Entity, 4)));
        Assert.Equal(("SPO1126", "ux_SqInvoice_DeviceCode_Number"), (error.Code, error.Index));
        Assert.Contains(NumberIndex, Db.SchemaFingerprint());
        Assert.Equal(3L, Counters(4));

        // By year alone the same; by device, year and nothing less it was unique. A series per year and device, the other way round:
        Apply(m => m
            .DropIndex("SqInvoice", NumberIndex)
            .CreateUniqueIndex("SqInvoice", "ux_SqInvoice_Year_DeviceCode_Number", ["Year", "DeviceCode", "Number"], NumberSet)
            .ResetSequence(Entity, 4));

        var fingerprint = Db.SchemaFingerprint();
        Assert.DoesNotContain(NumberIndex, fingerprint);
        Assert.Contains("ux_SqInvoice_Year_DeviceCode_Number", fingerprint);
        // The counters of the changed property are gone, so its series start again behind the stored numbers; the ticket's stay.
        Assert.Equal((0L, 1L), (Counters(4), Counters(5)));
        Assert.Equal(4L, Scalar("SELECT count(*) FROM \"SqInvoice\""));
    }

    [ConformanceFact]
    public void RemovingTheAttributeDropsTheIndexAndTheCounters()
    {
        Numbered();

        Apply(m => m.DropIndex("SqInvoice", "ux_SqInvoice_Ticket").ResetSequence(Entity, 5));

        Assert.DoesNotContain("ux_SqInvoice_Ticket", Db.SchemaFingerprint());
        Assert.Equal((3L, 0L), (Counters(4), Counters(5)));
        // The numbers themselves are data and stay.
        Assert.Equal(4L, Scalar("SELECT count(*) FROM \"SqInvoice\" WHERE \"Ticket\" IS NOT NULL"));
    }

    [ConformanceFact]
    public void AResetWithoutACounterTableDoesNothing()
    {
        Apply(m => m.ResetSequence(Entity, 4));

        Assert.DoesNotContain("spo_sequence", Db.TableNames());
    }

    private static Action<SpoMigrationBuilder> CreateInvoice(SpoModel model) => m =>
    {
        var table = model.Schema.Tables.Single(t => t.Name == "SqInvoice");
        m.CreateTable(table.Name, table.Columns.Select(c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable)
        {
            MaxLength = c.MaxLength,
            Format = c.StorageType switch { SpoStorageType.Guid => c.GuidFormat.ToString(), SpoStorageType.DateTime => c.DateTimeFormat.ToString(), _ => null },
        }), table.PrimaryKey);
        m.CreateUniqueIndex("SqInvoice", NumberIndex, ["DeviceCode", "Year", "Number"], NumberSet)
            .CreateUniqueIndex("SqInvoice", "ux_SqInvoice_Ticket", ["Ticket"], TicketSet);
    };

    private string? Source => NewProvider().HasConnectionSource ? null : Db.ConnectionString;

    private SpoModel Migrated(params Action<SpoMigrationBuilder>[] steps) => Builder().UseSchemaMode(SpoSchemaMode.Migrate)
        .UseMigrations(steps.Select((up, i) => new SpoMigrationRegistration("app", i + 1, $"M{i + 1}", new Ops(up), null, false))).Build(NewProvider());

    // A later migration that rebuilds the index of Number as it is and deletes its counters: what a change of SeriesBy and back leaves.
    private static void Rebuild(SpoMigrationBuilder m) => m
        .DropIndex("SqInvoice", NumberIndex)
        .CreateUniqueIndex("SqInvoice", NumberIndex, ["DeviceCode", "Year", "Number"], NumberSet)
        .ResetSequence(Entity, 4);

    [ConformanceFact]
    public void AReplayWithARebuiltIndexAndAResetEqualsCreate()
    {
        var plain = Builder().Build(NewProvider());

        SpoMigrationVerifier.ReplayMatchesModel(Migrated(CreateInvoice(plain), Rebuild), Source);
    }

    [ConformanceFact]
    public void AMigrationThatResetsDeletesTheCountersInTheModelsGuidFormatAndTheSeriesGoOnBehindTheStoredNumbers()
    {
        var plain = Builder().Build(NewProvider());
        using (var space = Open(Migrated(CreateInvoice(plain))))
        {
            Invoice(space, "DEV1", 2026);
            Invoice(space, "DEV1", 2026);
            space.CommitChanges();
        }
        Assert.Equal((1L, 1L), (Counters(4), Counters(5)));
        // A counter that ran ahead of the table, as an old series definition leaves it.
        Db.Execute("UPDATE \"spo_sequence\" SET \"next_value\" = 50 WHERE \"field_no\" = 4");

        using var next = Open(Migrated(CreateInvoice(plain), Rebuild));
        Assert.Equal((0L, 1L), (Counters(4), Counters(5)));
        var invoice = next.CreateObject<SqInvoice>();
        (invoice.DeviceCode, invoice.Year) = ("DEV1", 2026);
        next.CommitChanges();

        Assert.Equal((3L, 3), (invoice.Number, invoice.Ticket));
    }

    [ConformanceFact]
    public void TheSnapshotRecordsTheNumberItsSeriesFieldsAndItsIndex()
    {
        var snapshot = Builder().Build(NewProvider()).ExportSchemaSnapshot();

        Assert.Contains("\"sequentials\":[{\"number\":4,\"seriesBy\":[1,2],\"index\":\"ux_SqInvoice_DeviceCode_Year_Number\"},{\"number\":5,\"seriesBy\":[],\"index\":\"ux_SqInvoice_Ticket\"}]",
            snapshot, StringComparison.Ordinal);
        // A model without a numbered property has no such entry, so its snapshot and hash are what they were.
        Assert.DoesNotContain("sequentials", new SpoModelBuilder().AddModule<NoSequenceModule>().Build(NewProvider()).ExportSchemaSnapshot(), StringComparison.Ordinal);
    }
}
