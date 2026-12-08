using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Two sequential properties: a document number per device and year, and an optional ticket with one series for the class.</summary>
[SpoEntity("8e3a4b52-3c4d-4e6f-a071-7b8c9d0e1f01")]
public partial class SqInvoice : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(20)] public string DeviceCode { get => field; set => SetPropertyValue(nameof(DeviceCode), ref field, value); } = "";
    [SpoField(2)] public int Year { get => field; set => SetPropertyValue(nameof(Year), ref field, value); }
    [SpoField(4), SpoSequential(SeriesBy = new[] { nameof(DeviceCode), nameof(Year) })] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
    [SpoField(5), SpoSequential] public int? Ticket { get => field; set => SetPropertyValue(nameof(Ticket), ref field, value); }
}

public sealed class SequenceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SqInvoice.SpoMetadata];
}

[SpoEntity("8e3a4b52-3c4d-4e6f-a071-7b8c9d0e1f02")]
public partial class SqPlain : SPOLiteObject<Guid>
{
    [SpoField(1)] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

public sealed class NoSequenceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SqPlain.SpoMetadata];
}

/// <summary>
/// The schema of sequential numbers (card P1.F8.2b, D-87): the counter table, created by FrankenSPO's own stream, and the unique
/// index of each numbered property. What the index guards is shown with a counter set back by hand; the assignment is tested
/// in <see cref="SequentialAssignTests"/>.
/// </summary>
public abstract class SequenceSchemaTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static readonly SchemaIndexCondition NumberSet = SchemaIndexCondition.NotEqual("Number", 0);
    private static readonly SchemaIndexCondition TicketSet = SchemaIndexCondition.NotNull("Ticket").And(SchemaIndexCondition.NotEqual("Ticket", 0));

    private SpoModelBuilder Builder() => new SpoModelBuilder().AddModule<SequenceModule>();

    private SpoModel Model(SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) => Builder().UseSchemaMode(mode).Build(NewProvider());

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), System.Globalization.CultureInfo.InvariantCulture);

    [ConformanceFact]
    public void AModelWithASequentialPropertyHasTheCounterTableAndTheIndexOfEachNumber()
    {
        var schema = Model().Schema;

        var counters = schema.Tables.Single(t => t.Name == "spo_sequence");
        Assert.Equal(["entity_id", "field_no", "series_key", "next_value"], counters.Columns.Select(c => c.Name));
        Assert.Equal([SpoStorageType.Guid, SpoStorageType.Int32, SpoStorageType.String, SpoStorageType.Int64], counters.Columns.Select(c => c.StorageType));
        Assert.All(counters.Columns, c => Assert.False(c.IsNullable));
        Assert.Equal(["entity_id", "field_no", "series_key"], counters.PrimaryKey);
        Assert.Equal(440, counters.Columns[2].MaxLength);
        Assert.Same(counters, schema.Tables[^1]);

        var indexes = schema.Tables.Single(t => t.Name == "SqInvoice").Indexes;
        Assert.Equal(["ux_SqInvoice_DeviceCode_Year_Number", "ux_SqInvoice_Ticket"], indexes.Select(i => i.Name));
        Assert.All(indexes, i => Assert.True(i.IsUnique));
        Assert.Equal(["DeviceCode", "Year", "Number"], indexes[0].Columns);
        Assert.Equal(["Ticket"], indexes[1].Columns);
        // "The number is set": not 0, and for a nullable number not null either. Soft-deleted rows stay in the index.
        Assert.Equal(NumberSet, indexes[0].Condition);
        Assert.Equal(TicketSet, indexes[1].Condition);
    }

    [ConformanceFact]
    public void AModelWithoutASequentialPropertyHasNeitherTheTableNorTheStream()
    {
        var model = new SpoModelBuilder().AddModule<NoSequenceModule>().UseSchemaMode(SpoSchemaMode.Migrate).Build(NewProvider());

        Assert.DoesNotContain(model.Schema.Tables, t => t.Name == "spo_sequence");
        Open(model).Dispose();
        Assert.DoesNotContain("spo_sequence", Db.TableNames());
        Assert.DoesNotContain("frankenspo", Db.Rows("SELECT \"stream\" FROM \"spo_migrations\"").Select(r => (string)r[0]!));
    }

    [ConformanceFact]
    public void TheCounterTableHasTheApplicationsTablePrefix()
    {
        var model = Builder().UseTablePrefix("app_").Build(NewProvider());

        Assert.Contains(model.Schema.Tables, t => t.Name == "app_spo_sequence");
        Open(model).Dispose();
        Assert.Contains("app_spo_sequence", Db.TableNames());
        Open(Builder().UseTablePrefix("app_").UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider())).Dispose();
    }

    [ConformanceFact]
    public void ACreatedDatabaseHasTheTableAndTheIndexesAndCheckOnlyNamesAMissingOne()
    {
        Open(Model()).Dispose();
        Assert.Contains("spo_sequence", Db.TableNames());
        Assert.Equal(0L, Count("spo_sequence"));
        Open(Model(SpoSchemaMode.CheckOnly)).Dispose();

        Db.ApplyOperations(new Ops(m => m.DropIndex("SqInvoice", "ux_SqInvoice_DeviceCode_Year_Number")).GetOperations());
        var index = Assert.Throws<SpoSchemaMismatchException>(() => Open(Model(SpoSchemaMode.CheckOnly)).Dispose());
        Assert.Equal([new SpoSchemaDifference(SpoSchemaMismatchKind.MissingIndex, "SqInvoice") { Index = "ux_SqInvoice_DeviceCode_Year_Number" }], index.Differences);

        Db.ApplyOperations(new Ops(m => m
            .CreateUniqueIndex("SqInvoice", "ux_SqInvoice_DeviceCode_Year_Number", ["DeviceCode", "Year", "Number"], NumberSet)
            .DropTable("spo_sequence")).GetOperations());
        var table = Assert.Throws<SpoSchemaMismatchException>(() => Open(Model(SpoSchemaMode.CheckOnly)).Dispose());
        Assert.Equal([new SpoSchemaDifference(SpoSchemaMismatchKind.MissingTable, "spo_sequence")], table.Differences);
    }

    private static SqInvoice Invoice(Frelis.SPO.Abstractions.ObjectSpace.ISpoObjectSpace space, string device, int year)
    {
        var invoice = space.CreateObject<SqInvoice>();
        (invoice.DeviceCode, invoice.Year) = (device, year);
        return invoice;
    }

    // A counter someone edited by hand: the next save takes a number that is in use.
    private void SetCounterBack(int field) => Db.Execute($"UPDATE \"spo_sequence\" SET \"next_value\" = 1 WHERE \"field_no\" = {field}");

    [ConformanceFact]
    public void TheIndexGuardsANumberWithinItsSeries()
    {
        var model = Model();
        using var space = Open(model);
        // The same number in another series is fine: each of the three series starts at 1.
        var numbered = new[] { Invoice(space, "DEV1", 2026), Invoice(space, "DEV1", 2027), Invoice(space, "DEV2", 2026), Invoice(space, "DEV2", 2026) };
        space.CommitChanges();
        Assert.Equal([1L, 1L, 1L, 2L], numbered.Select(i => i.Number));
        Assert.Equal([1, 2, 3, 4], numbered.Select(i => i.Ticket));

        // A duplicate number is the typed unique violation that names the index, and nothing else.
        SetCounterBack(4);
        var same = Invoice(space, "DEV1", 2026);
        var series = Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());
        Assert.Equal(("SqInvoice", "ux_SqInvoice_DeviceCode_Year_Number"), (series.Table, series.Constraint));
        Assert.Equal(["DeviceCode", "Year", "Number"], series.Columns);
        // The failed commit took its numbers off the object again.
        Assert.Equal(0L, same.Number);
        Assert.Null(same.Ticket);

        Db.Execute("UPDATE \"spo_sequence\" SET \"next_value\" = 100 WHERE \"field_no\" = 4");
        SetCounterBack(5);
        var ticket = Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());
        Assert.Equal("ux_SqInvoice_Ticket", ticket.Constraint);
        Assert.Equal(4L, Count("SqInvoice"));
    }

    [ConformanceFact]
    public void ASoftDeletedRowKeepsItsNumber()
    {
        var model = Model();
        using var space = Open(model);
        var first = Invoice(space, "DEV1", 2026);
        space.CommitChanges();
        space.Delete(first);
        space.CommitChanges();

        // The index covers soft-deleted rows, so the number is not free again.
        SetCounterBack(4);
        Invoice(space, "DEV1", 2026);
        Assert.Equal("ux_SqInvoice_DeviceCode_Year_Number", Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges()).Constraint);
    }

    private static Action<SpoMigrationBuilder> CreateInvoice(SpoModel model) => m =>
    {
        var table = model.Schema.Tables.Single(t => t.Name == "SqInvoice");
        m.CreateTable(table.Name, table.Columns.Select(c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable)
        {
            MaxLength = c.MaxLength,
            Format = c.StorageType switch { SpoStorageType.Guid => c.GuidFormat.ToString(), SpoStorageType.DateTime => c.DateTimeFormat.ToString(), _ => null },
        }), table.PrimaryKey);
    };

    private string? Source => NewProvider().HasConnectionSource ? null : Db.ConnectionString;

    private SpoModel Migrated(params Action<SpoMigrationBuilder>[] steps) => Builder().UseSchemaMode(SpoSchemaMode.Migrate)
        .UseMigrations(steps.Select((up, i) => new SpoMigrationRegistration("app", i + 1, $"M{i + 1}", new Ops(up), null, false))).Build(NewProvider());

    [ConformanceFact]
    public void AReplayCreatesTheCounterTableItselfAndEqualsCreateWhenTheApplicationAddsItsIndexes()
    {
        var plain = Model();
        // The application's migration creates its own table and the two indexes; the counter table is FrankenSPO's.
        void Indexes(SpoMigrationBuilder m) => m
            .CreateUniqueIndex("SqInvoice", "ux_SqInvoice_DeviceCode_Year_Number", ["DeviceCode", "Year", "Number"], NumberSet)
            .CreateUniqueIndex("SqInvoice", "ux_SqInvoice_Ticket", ["Ticket"], TicketSet);

        // Without the index of the second number the replay names it, and leaves nothing behind.
        var error = Assert.Throws<SpoSchemaMismatchException>(() => SpoMigrationVerifier.ReplayMatchesModel(
            Migrated(CreateInvoice(plain), m => m.CreateUniqueIndex("SqInvoice", "ux_SqInvoice_DeviceCode_Year_Number", ["DeviceCode", "Year", "Number"], NumberSet)), Source));
        Assert.Equal([new SpoSchemaDifference(SpoSchemaMismatchKind.MissingIndex, "SqInvoice") { Index = "ux_SqInvoice_Ticket" }], error.Differences);
        Assert.Empty(Db.TableNames());

        SpoMigrationVerifier.ReplayMatchesModel(Migrated(CreateInvoice(plain), Indexes), Source);
    }

    [ConformanceFact]
    public void AFreshMigratedDatabaseIsStampedWithFrankenSposStreamAndAnOlderOneGetsTheTableByItsMigration()
    {
        // A database of a release without numbers, under migrations.
        Open(new SpoModelBuilder().AddModule<NoSequenceModule>().UseSchemaMode(SpoSchemaMode.Migrate).Build(NewProvider())).Dispose();
        Assert.DoesNotContain("spo_sequence", Db.TableNames());

        // The next release has a numbered class: its own migration adds the class, FrankenSPO's stream adds the counter table.
        var plain = Model();
        var next = new SpoModelBuilder().AddModule<NoSequenceModule>().AddModule<SequenceModule>().UseSchemaMode(SpoSchemaMode.Migrate)
            .UseMigrations([new SpoMigrationRegistration("app", 1, "M1", new Ops(m =>
            {
                CreateInvoice(plain)(m);
                m.CreateUniqueIndex("SqInvoice", "ux_SqInvoice_DeviceCode_Year_Number", ["DeviceCode", "Year", "Number"], NumberSet)
                    .CreateUniqueIndex("SqInvoice", "ux_SqInvoice_Ticket", ["Ticket"], TicketSet);
            }), null, false)]).Build(NewProvider());
        Open(next).Dispose();

        Assert.Contains("spo_sequence", Db.TableNames());
        var streams = Db.Rows("SELECT \"stream\", \"version\" FROM \"spo_migrations\"")
            .Select(r => ((string)r[0]!, Convert.ToInt64(r[1], System.Globalization.CultureInfo.InvariantCulture))).ToList();
        Assert.Contains(("frankenspo", 1L), streams);
        Assert.Contains(("app", 1L), streams);
        // And it is current: opening again applies nothing and changes nothing.
        var before = Db.SchemaFingerprint();
        Open(next).Dispose();
        Assert.Equal(before, Db.SchemaFingerprint());
    }
}
