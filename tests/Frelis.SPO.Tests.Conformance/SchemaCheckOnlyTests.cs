using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("e4b1d2c3-5a6f-4b7e-8c9d-0f1a2b3c4d5e")]
public partial class Shipment : SPOBaseObject
{
    [SpoField(1)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(2)] public int? Weight { get => field; set => SetPropertyValue(nameof(Weight), ref field, value); }
}

public sealed class ShipmentModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Shipment.SpoMetadata];
}

[SpoEntity("cef5fa60-8ea4-401b-96df-e75be5b05aa5")]
public partial class Depot : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

// Depot comes first in the model, so its missing table is the first difference listed (CHK-01).
public sealed class DepotShipmentModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Depot.SpoMetadata, Shipment.SpoMetadata];
}

// The DDL below is written by hand, not generated, in neutral TEXT/INTEGER/BLOB vocabulary that the database translates (Db.Ddl), so these tests prove the check against an independent schema.
public abstract class SchemaCheckOnlyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string BaseColumns =
        "\"Id\" BLOB NOT NULL, \"CreatedAt\" TICKS NOT NULL, \"ModifiedAt\" TICKS NOT NULL, " +
        "\"IsDeleted\" BOOL NOT NULL, \"DeletedAt\" TICKS, \"Version\" INTEGER NOT NULL, \"CreatedBy\" TEXT250, \"ModifiedBy\" TEXT250, \"DeletedBy\" TEXT250";

    private const string KeyClause = ", PRIMARY KEY (\"Id\")";


    private static string Shipment(string columns = "\"Code\" TEXT NOT NULL, \"Weight\" INT32", string key = KeyClause) =>
        $"CREATE TABLE \"Shipment\" ({BaseColumns}, {columns}{key})";

    private static string Matching() => Shipment();

    private void Run(string sql) => Db.Execute(Db.Ddl(sql));

    private ISpoObjectSpace OpenCheckOnly() =>
        new SpoModelBuilder().AddModule<ShipmentModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider())
            .OpenObjectSpace(Db);

    private string Snapshot() => Db.SchemaFingerprint();

    [ConformanceFact]
    public void HandWrittenMatchingSchemaOpensAndWorks()
    {
        Run(Matching());
        var before = Snapshot();
        using (var space = OpenCheckOnly())
        {
            var shipment = space.CreateObject<Shipment>();
            shipment.Code = "A-1";
            shipment.Weight = 4;
            space.CommitChanges();
        }

        using var check = OpenCheckOnly();
        Assert.Equal(["A-1"], check.Query<Shipment>().ToList().Select(s => s.Code));
        Assert.Equal(before, Snapshot()); // the row was written; the schema was not touched
    }

    [ConformanceTheory]
    [InlineData("CREATE TABLE \"Other\" (\"X\" INTEGER)", SpoSchemaMismatchKind.MissingTable, null)]
    public void MissingTableIsReportedAndNothingIsWritten(string existing, SpoSchemaMismatchKind kind, string? column)
    {
        Run(existing);
        var before = Snapshot();
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => OpenCheckOnly());
        Assert.Equal((kind, "Shipment", column), (ex.Kind, ex.Table, ex.Column));
        Assert.Equal(before, Snapshot());
    }

    [ConformanceFact]
    public void MissingColumnIsReportedAndNothingIsWritten()
    {
        Run(Shipment("\"Code\" TEXT NOT NULL"));
        var before = Snapshot();
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => OpenCheckOnly());
        Assert.Equal((SpoSchemaMismatchKind.MissingColumn, "Shipment", "Weight"), (ex.Kind, ex.Table, ex.Column));
        Assert.Equal(before, Snapshot());
    }

    [ConformanceFact]
    public void ADevelopmentTableWithoutTheByColumnsNamesAllThree()
    {
        // The alpha break of P1.F2.11: a table created before CreatedBy, ModifiedBy and DeletedBy existed.
        Run("CREATE TABLE \"Shipment\" (\"Id\" BLOB NOT NULL, \"CreatedAt\" TICKS NOT NULL, \"ModifiedAt\" TICKS NOT NULL, " +
            "\"IsDeleted\" BOOL NOT NULL, \"DeletedAt\" TICKS, \"Version\" INTEGER NOT NULL, \"Code\" TEXT NOT NULL, \"Weight\" INT32" + KeyClause + ")");
        var before = Snapshot();
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => OpenCheckOnly());
        Assert.Equal(
            ["CreatedBy", "ModifiedBy", "DeletedBy"],
            ex.Differences.Where(d => d.Kind == SpoSchemaMismatchKind.MissingColumn && d.Table == "Shipment").Select(d => d.Column));
        Assert.Equal(before, Snapshot());
    }

    [ConformanceTheory]
    [InlineData("\"Code\" INTEGER NOT NULL, \"Weight\" INT32", "Code")]
    [InlineData("\"Code\" TEXT, \"Weight\" INT32", "Code")]
    public void ColumnTypeOrNullabilityDifferenceIsReported(string columns, string column)
    {
        Run(Shipment(columns));
        var before = Snapshot();
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => OpenCheckOnly());
        Assert.Equal((SpoSchemaMismatchKind.ColumnDiffers, "Shipment", column), (ex.Kind, ex.Table, ex.Column));
        Assert.Equal(before, Snapshot());
    }

    [ConformanceFact]
    public void DifferentPrimaryKeyIsReported()
    {
        Run(Shipment(key: string.Empty));
        var before = Snapshot();
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => OpenCheckOnly());
        // The difference names the key's columns (P1.F9.1c).
        Assert.Equal((SpoSchemaMismatchKind.KeyDiffers, "Shipment", "Id"), (ex.Kind, ex.Table, ex.Column));
        Assert.Equal(before, Snapshot());
    }

    [ConformanceFact]
    public void ExtraNotNullColumnWithoutDefaultIsRejected()
    {
        Run(Shipment("\"Code\" TEXT NOT NULL, \"Weight\" INT32, \"Note\" TEXT NOT NULL"));
        var before = Snapshot();
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => OpenCheckOnly());
        Assert.Equal((SpoSchemaMismatchKind.ExtraColumn, "Shipment", "Note"), (ex.Kind, ex.Table, ex.Column));
        Assert.Equal(before, Snapshot());
    }

    [ConformanceTheory]
    [InlineData("\"Code\" TEXT NOT NULL, \"Weight\" INT32, \"Note\" TEXT")]
    [InlineData("\"Code\" TEXT NOT NULL, \"Weight\" INT32, \"Region\" TEXT NOT NULL DEFAULT ''")]
    public void ExtraNullableOrDefaultedColumnIsAllowed(string columns)
    {
        Run(Shipment(columns));
        using (var space = OpenCheckOnly())
        {
            space.CreateObject<Shipment>().Code = "B-2";
            space.CommitChanges();
        }

        using var check = OpenCheckOnly();
        Assert.Equal(["B-2"], check.Query<Shipment>().ToList().Select(s => s.Code));
    }

    [ConformanceFact]
    public void ExtraTableIsIgnored()
    {
        Run(Matching());
        Run("CREATE TABLE \"Other\" (\"X\" INTEGER NOT NULL)");
        using var space = OpenCheckOnly();
        Assert.Empty(space.Query<Shipment>().ToList());
    }

    [ConformanceFact]
    public void EmptyDatabaseIsNotCreatedInCheckOnlyMode()
    {
        Assert.Equal(string.Empty, Snapshot());
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => OpenCheckOnly());
        Assert.Equal((SpoSchemaMismatchKind.MissingTable, "Shipment"), (ex.Kind, ex.Table));
        Assert.Equal(string.Empty, Snapshot());
    }

    [ConformanceFact]
    public void CreateOrCheckIsStillTheDefaultAndCreatesTheSchema()
    {
        using (var space = new SpoModelBuilder().AddModule<ShipmentModule>().Build(NewProvider()).OpenObjectSpace(Db))
            space.CreateObject<Shipment>().Code = "C-3";
        Assert.Contains("Shipment", Db.TableNames());
    }

    [ConformanceFact]
    [EnglishMessages]
    public void EveryDifferenceIsListedInModelOrderAndNothingIsWritten()
    {
        // No Depot table; Shipment.Code has the wrong type and Shipment.Weight is missing.
        Run(Shipment("\"Code\" INTEGER NOT NULL"));
        var before = Snapshot();
        var ex = Assert.Throws<SpoSchemaMismatchException>(() =>
            new SpoModelBuilder().AddModule<DepotShipmentModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider()).OpenObjectSpace(Db));
        Assert.Equal(
            new[]
            {
                new SpoSchemaDifference(SpoSchemaMismatchKind.MissingTable, "Depot"),
                new SpoSchemaDifference(SpoSchemaMismatchKind.ColumnDiffers, "Shipment", "Code"),
                new SpoSchemaDifference(SpoSchemaMismatchKind.MissingColumn, "Shipment", "Weight"),
            },
            ex.Differences.Select(d => new SpoSchemaDifference(d.Kind, d.Table, d.Column)).ToList());
        Assert.NotNull(ex.Differences[1].ActualType);
        Assert.Equal((SpoSchemaMismatchKind.MissingTable, "Depot", (string?)null), (ex.Kind, ex.Table, ex.Column));
        Assert.Contains("3 differences", ex.Message);
        Assert.Equal(before, Snapshot());
    }

    [ConformanceFact]
    public void KeyMismatchMessageIsLocalized()
    {
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("de");
            Assert.Contains("Primärschlüssel", new SpoSchemaMismatchException(SpoSchemaMismatchKind.KeyDiffers, "T").Message);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }

    [ConformanceFact]
    public void UnknownSchemaModeIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoModelBuilder().UseSchemaMode((SpoSchemaMode)99));
    }
}
