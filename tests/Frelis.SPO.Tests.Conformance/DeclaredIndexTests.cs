using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A document number that is unique per company, series and year: a four-column unique index with a name of its own.</summary>
/// <remarks>
/// The indexed columns are numbers: SQL Server indexes a text column only when it has a length (SPO1122), and a length can be
/// declared from card P1.F8.8 on. <see cref="DxTagged"/> has the index on text.
/// </remarks>
[SpoIndex(nameof(Company), nameof(Series), nameof(Year), nameof(Number), Unique = true, Name = "ux_dx_invoice_number")]
[SpoIndex(nameof(Year), nameof(Company))]
[SpoEntity("6c1e2f30-1a2b-4c3d-8e4f-5a6b7c8d9e01")]
public partial class DxInvoice : SPOBaseObject
{
    [SpoField(1)] public int Company { get => field; set => SetPropertyValue(nameof(Company), ref field, value); }
    [SpoField(2)] public int Series { get => field; set => SetPropertyValue(nameof(Series), ref field, value); }
    [SpoField(3)] public int Year { get => field; set => SetPropertyValue(nameof(Year), ref field, value); }
    [SpoField(4)] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
    [SpoField(5)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";
}

/// <summary>A code that a soft-deleted row gives back: unique over rows that are not soft-deleted.</summary>
[SpoIndex(nameof(Code), Unique = true, Condition = SpoIndexCondition.NotDeleted)]
[SpoEntity("6c1e2f30-1a2b-4c3d-8e4f-5a6b7c8d9e02")]
public partial class DxCoupon : SPOBaseObject
{
    [SpoField(1)] public int Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }
}

/// <summary>A code that stays taken: the unique index covers soft-deleted rows too.</summary>
[SpoIndex(nameof(Code), Unique = true)]
[SpoEntity("6c1e2f30-1a2b-4c3d-8e4f-5a6b7c8d9e03")]
public partial class DxVoucher : SPOBaseObject
{
    [SpoField(1)] public int Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }
}

/// <summary>An optional tag that is unique where it is set; the index has a name that follows no convention.</summary>
[SpoIndex(nameof(Tag), nameof(Shelf), Unique = true, Condition = SpoIndexCondition.NotNull, Name = "dx_label_tag")]
[SpoEntity("6c1e2f30-1a2b-4c3d-8e4f-5a6b7c8d9e04")]
public partial class DxLabel : SPOLiteObject<Guid>
{
    [SpoField(1)] public int? Tag { get => field; set => SetPropertyValue(nameof(Tag), ref field, value); }
    [SpoField(2)] public int Shelf { get => field; set => SetPropertyValue(nameof(Shelf), ref field, value); }
}

public sealed class DeclaredIndexModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DxInvoice.SpoMetadata, DxCoupon.SpoMetadata, DxVoucher.SpoMetadata, DxLabel.SpoMetadata];
}

/// <summary>An index on a system property of soft delete: it has a column only while soft delete is on.</summary>
[SpoIndex(nameof(IsDeleted), nameof(Kind))]
[SpoEntity("6c1e2f30-1a2b-4c3d-8e4f-5a6b7c8d9e05")]
public partial class DxArchive : SPOBaseObject
{
    [SpoField(1)] public int Kind { get => field; set => SetPropertyValue(nameof(Kind), ref field, value); }
}

/// <summary>An index on a text column without a declared length.</summary>
#pragma warning disable SPO0092 // on purpose: SQL Server refuses this index, and the test proves its own check (SPO1122)
[SpoIndex(nameof(Label))]
#pragma warning restore SPO0092
[SpoEntity("6c1e2f30-1a2b-4c3d-8e4f-5a6b7c8d9e10")]
public partial class DxTagged : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

public sealed class DxTaggedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DxTagged.SpoMetadata];
}

public sealed class DxArchiveModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DxArchive.SpoMetadata];
}

[SpoIndex(nameof(Rank), Name = "dx_shared_name")]
[SpoEntity("6c1e2f30-1a2b-4c3d-8e4f-5a6b7c8d9e06")]
public partial class DxFirst : SPOLiteObject<Guid>
{
    [SpoField(1)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
}

[SpoIndex(nameof(Rank), Name = "dx_shared_name")]
[SpoEntity("6c1e2f30-1a2b-4c3d-8e4f-5a6b7c8d9e07")]
public partial class DxSecond : SPOLiteObject<Guid>
{
    [SpoField(1)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
}

public sealed class DxSharedNameModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DxFirst.SpoMetadata, DxSecond.SpoMetadata];
}

[SpoIndex(nameof(Rank), Name = "dx bad; DROP TABLE \"DxBadName\"; --")]
[SpoEntity("6c1e2f30-1a2b-4c3d-8e4f-5a6b7c8d9e08")]
public partial class DxBadName : SPOLiteObject<Guid>
{
    [SpoField(1)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
}

public sealed class DxBadNameModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DxBadName.SpoMetadata];
}

/// <summary>An index on bytes: no provider compares them, so none can index them.</summary>
[SpoIndex(nameof(Hash))]
[SpoEntity("6c1e2f30-1a2b-4c3d-8e4f-5a6b7c8d9e09")]
public partial class DxBlob : SPOLiteObject<Guid>
{
    [SpoField(1)] public byte[]? Hash { get => field; set => SetPropertyValue(nameof(Hash), ref field, value); }
}

public sealed class DxBlobModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DxBlob.SpoMetadata];
}

/// <summary>Declared indexes (<c>[SpoIndex]</c>, card P1.F8.7, D-130) on a real database: created, enforced, checked and migrated.</summary>
public abstract class DeclaredIndexTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Hostile = "x'; DROP TABLE \"DxInvoice\"; --";

    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private SpoModelBuilder Builder() => new SpoModelBuilder().AddModule<DeclaredIndexModule>();

    private SpoModel Model(SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) => Builder().UseSchemaMode(mode).Build(NewProvider());

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), System.Globalization.CultureInfo.InvariantCulture);

    private static DxInvoice Invoice(Frelis.SPO.Abstractions.ObjectSpace.ISpoObjectSpace space, int company, int series, int year, long number, string note = "")
    {
        var invoice = space.CreateObject<DxInvoice>();
        (invoice.Company, invoice.Series, invoice.Year, invoice.Number, invoice.Note) = (company, series, year, number, note);
        return invoice;
    }

    [ConformanceFact]
    public void TheDeclaredIndexesAreInTheSchemaWithTheirNamesColumnsAndConditions()
    {
        var schema = Model().Schema;

        var invoice = schema.Tables.Single(t => t.Name == "DxInvoice").Indexes;
        Assert.Equal(2, invoice.Count);
        Assert.Equal(("ux_dx_invoice_number", true, null), (invoice[0].Name, invoice[0].IsUnique, invoice[0].Condition));
        Assert.Equal(["Company", "Series", "Year", "Number"], invoice[0].Columns);
        Assert.Equal(("ix_DxInvoice_Year_Company", false, null), (invoice[1].Name, invoice[1].IsUnique, invoice[1].Condition));
        Assert.Equal(["Year", "Company"], invoice[1].Columns);

        var coupon = Assert.Single(schema.Tables.Single(t => t.Name == "DxCoupon").Indexes);
        Assert.Equal(("ux_DxCoupon_Code", true, SchemaIndexCondition.Equal("IsDeleted", false)), (coupon.Name, coupon.IsUnique, coupon.Condition));
        Assert.Null(Assert.Single(schema.Tables.Single(t => t.Name == "DxVoucher").Indexes).Condition);

        // NotNull: one term per column that can be null; a column that cannot needs none.
        var label = Assert.Single(schema.Tables.Single(t => t.Name == "DxLabel").Indexes);
        Assert.Equal(("dx_label_tag", SchemaIndexCondition.NotNull("Tag")), (label.Name, label.Condition));
    }

    [ConformanceFact]
    public void ASecondRowWithTheSameFourValuesIsTheTypedViolationNamingTheIndexAndItsColumns()
    {
        var model = Model();
        using (var seed = Open(model))
        {
            Invoice(seed, 1, 7, 2026, 123);
            Invoice(seed, 1, 7, 2026, 124);
            Invoice(seed, 2, 7, 2026, 123); // another company
            Invoice(seed, 1, 8, 2026, 123); // another series
            Invoice(seed, 1, 7, 2027, 123); // another year
            seed.CommitChanges();
        }

        using var space = Open(model);
        var clash = Invoice(space, 1, 7, 2026, 123, Hostile);
        var error = Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());

        Assert.Equal(("SPO1028", "DxInvoice", "ux_dx_invoice_number"), (error.Code, error.Table, error.Constraint));
        Assert.Equal(["Company", "Series", "Year", "Number"], error.Columns);
        Assert.Equal(typeof(DxInvoice).FullName, error.Entity);
        // Names only: no value of the row is in the message or in a property.
        foreach (var text in new[] { error.Message, error.Constraint, error.Table, error.Entity }.Concat(error.Columns))
        {
            Assert.DoesNotContain("DROP TABLE", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotMatch(@"(?<![0-9A-Za-z_])2026(?![0-9A-Za-z_])", text); // a whole number, not a digit run inside a generated name
        }

        // The save rolled back, and the tracking state is as before: the object is still new, with its values and its changes.
        Assert.Equal(5L, Count("DxInvoice"));
        Assert.True(space.IsNewObject(clash));
        Assert.Equal((1, 7, 2026, 123L, Hostile), (clash.Company, clash.Series, clash.Year, clash.Number, clash.Note));

        // With a free number the same object saves.
        clash.Number = 125;
        space.CommitChanges();
        Assert.Equal(6L, Count("DxInvoice"));
    }

    [ConformanceFact]
    public void AnUpdateIntoTakenValuesIsTheSameViolation()
    {
        var model = Model();
        using var space = Open(model);
        Invoice(space, 1, 3, 2026, 1);
        var second = Invoice(space, 1, 3, 2026, 2);
        space.CommitChanges();

        second.Number = 1;
        var error = Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());

        Assert.Equal("ux_dx_invoice_number", error.Constraint);
        Assert.Equal(["Company", "Series", "Year", "Number"], error.Columns);
        Assert.Equal(1L, second.Number);
        Assert.Equal(2L, Convert.ToInt64(Db.Scalar("SELECT max(\"Number\") FROM \"DxInvoice\""), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void WithNotDeletedASoftDeletedRowDoesNotBlockANewOneAndWithoutItItDoes()
    {
        var model = Model();
        using (var space = Open(model))
        {
            var coupon = space.CreateObject<DxCoupon>();
            coupon.Code = 2026;
            var voucher = space.CreateObject<DxVoucher>();
            voucher.Code = 2026;
            space.CommitChanges();
            space.Delete(coupon);
            space.Delete(voucher);
            space.CommitChanges();
        }

        using (var space = Open(model))
        {
            space.CreateObject<DxCoupon>().Code = 2026;
            space.CommitChanges();
            // Two live rows still collide.
            space.CreateObject<DxCoupon>().Code = 2026;
            var live = Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());
            Assert.Equal(("ux_DxCoupon_Code", "DxCoupon"), (live.Constraint, live.Table));
            Assert.Equal(["Code"], live.Columns);
        }
        Assert.Equal(2L, Count("DxCoupon"));

        using (var space = Open(model))
        {
            // The voucher's index covers the soft-deleted row: the code stays taken.
            space.CreateObject<DxVoucher>().Code = 2026;
            var taken = Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());
            Assert.Equal("ux_DxVoucher_Code", taken.Constraint);
        }
        Assert.Equal(1L, Count("DxVoucher"));
    }

    [ConformanceFact]
    public void WithNotNullRowsWithoutAValueNeverCollideAndRowsWithOneDo()
    {
        var model = Model();
        using var space = Open(model);
        foreach (var tag in new int?[] { null, null, 5 })
        {
            var label = space.CreateObject<DxLabel>();
            (label.Tag, label.Shelf) = (tag, 1);
        }
        space.CommitChanges();

        var same = space.CreateObject<DxLabel>();
        (same.Tag, same.Shelf) = (5, 1);
        var error = Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());

        Assert.Equal("dx_label_tag", error.Constraint);
        Assert.Equal(["Tag", "Shelf"], error.Columns);
        same.Shelf = 2;
        space.CommitChanges();
        Assert.Equal(4L, Count("DxLabel"));
    }

    // ---- CheckOnly and migrations ----

    [ConformanceFact]
    public void CheckOnlyAcceptsTheCreatedSchemaAndReportsAMissingOrChangedDeclaredIndexByName()
    {
        Open(Model()).Dispose();
        Open(Model(SpoSchemaMode.CheckOnly)).Dispose();

        Db.ApplyOperations(new Ops(m => m
            .DropIndex("DxInvoice", "ux_dx_invoice_number")
            .DropIndex("DxCoupon", "ux_DxCoupon_Code")
            .CreateUniqueIndex("DxCoupon", "ux_DxCoupon_Code", ["Code"])).GetOperations());

        var error = Assert.Throws<SpoSchemaMismatchException>(() => Open(Model(SpoSchemaMode.CheckOnly)).Dispose());
        Assert.Equal(
            [
                new SpoSchemaDifference(SpoSchemaMismatchKind.MissingIndex, "DxInvoice") { Index = "ux_dx_invoice_number" },
                new SpoSchemaDifference(SpoSchemaMismatchKind.IndexDiffers, "DxCoupon") { Index = "ux_DxCoupon_Code" },
            ],
            error.Differences);
    }

    private static Action<SpoMigrationBuilder> CreateTable(SpoModel model, string name) => m =>
    {
        var table = model.Schema.Tables.Single(t => t.Name == name);
        m.CreateTable(table.Name, table.Columns.Select(c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable)
        {
            MaxLength = c.MaxLength,
            Format = c.StorageType switch
            {
                SpoStorageType.Guid => c.GuidFormat.ToString(),
                SpoStorageType.DateTime => c.DateTimeFormat.ToString(),
                SpoStorageType.DateTimeOffset => c.DateTimeOffsetFormat.ToString(),
                _ => null,
            },
        }), table.PrimaryKey);
    };

    private string? Source => NewProvider().HasConnectionSource ? null : Db.ConnectionString;

    private SpoModel Migrated(params Action<SpoMigrationBuilder>[] releases) => Builder().UseSchemaMode(SpoSchemaMode.Migrate)
        .UseMigrations(releases.Select((up, i) => new SpoMigrationRegistration("app", i + 1, $"M{i + 1}", new Ops(up), null, false))).Build(NewProvider());

    // Release 1: the tables, with the indexes as an older model had them (the invoice index without Year, a plain coupon index).
    private Action<SpoMigrationBuilder> ReleaseOne(SpoModel plain) => m =>
    {
        foreach (var table in new[] { "DxInvoice", "DxCoupon", "DxVoucher", "DxLabel" })
            CreateTable(plain, table)(m);
        m.CreateUniqueIndex("DxInvoice", "ux_dx_invoice_number", ["Company", "Series", "Number"])
            .CreateIndex("DxCoupon", "ix_DxCoupon_Code", ["Code"])
            .CreateUniqueIndex("DxVoucher", "ux_DxVoucher_Code", ["Code"])
            .CreateUniqueIndex("DxLabel", "dx_label_tag", ["Tag", "Shelf"], SchemaIndexCondition.NotNull("Tag"));
    };

    // Release 2: a changed index (drop and create), an added one, a removed one and a new conditional one.
    private static void ReleaseTwo(SpoMigrationBuilder m) => m
        .DropIndex("DxInvoice", "ux_dx_invoice_number")
        .CreateUniqueIndex("DxInvoice", "ux_dx_invoice_number", ["Company", "Series", "Year", "Number"])
        .CreateIndex("DxInvoice", "ix_DxInvoice_Year_Company", ["Year", "Company"])
        .DropIndex("DxCoupon", "ix_DxCoupon_Code")
        .CreateUniqueIndex("DxCoupon", "ux_DxCoupon_Code", ["Code"], SchemaIndexCondition.Equal("IsDeleted", false));

    [ConformanceFact]
    public void MigrationsThatAddRemoveAndChangeDeclaredIndexesReplayToTheModel()
    {
        var plain = Model();

        SpoMigrationVerifier.ReplayMatchesModel(Migrated(ReleaseOne(plain), ReleaseTwo), Source);
    }

    [ConformanceFact]
    public void AReplayThatStopsAtTheOlderIndexesNamesEachDifference()
    {
        var plain = Model();

        var error = Assert.Throws<SpoSchemaMismatchException>(() => SpoMigrationVerifier.ReplayMatchesModel(Migrated(ReleaseOne(plain)), Source));

        Assert.Equal(
            [
                new SpoSchemaDifference(SpoSchemaMismatchKind.IndexDiffers, "DxInvoice") { Index = "ux_dx_invoice_number" },
                new SpoSchemaDifference(SpoSchemaMismatchKind.MissingIndex, "DxInvoice") { Index = "ix_DxInvoice_Year_Company" },
                new SpoSchemaDifference(SpoSchemaMismatchKind.MissingIndex, "DxCoupon") { Index = "ux_DxCoupon_Code" },
            ],
            error.Differences);
    }

    [ConformanceFact]
    public void TheIndexOperationsTakeADatabaseFromTheOlderIndexesToTheModelAndTheNewIndexIsEnforced()
    {
        var plain = Model();
        // A database as release 1 left it: the check names what differs, and data that release 1 allowed is in it.
        Db.ApplyOperations(new Ops(ReleaseOne(plain)).GetOperations());
        Assert.Equal(3, Assert.Throws<SpoSchemaMismatchException>(() => Open(Model(SpoSchemaMode.CheckOnly)).Dispose()).Differences.Count);

        Db.ApplyOperations(new Ops(ReleaseTwo).GetOperations());

        using var space = Open(Model(SpoSchemaMode.CheckOnly));
        Invoice(space, 1, 3, 2026, 1);
        Invoice(space, 1, 3, 2027, 1); // allowed by the changed index: another year
        space.CreateObject<DxCoupon>().Code = 5;
        space.CommitChanges();
        space.CreateObject<DxCoupon>().Code = 5;
        Assert.Equal("ux_DxCoupon_Code", Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges()).Constraint);
        Assert.Equal(2L, Count("DxInvoice"));
    }

    [ConformanceFact]
    public void TheSnapshotRecordsADeclaredNameAndLeavesAConventionNameOut()
    {
        var invoice = Model().Snapshot.Entities.Single(e => e.Table == "DxInvoice");

        // The named unique index has a shape of its own; the plain index with the convention's name is a list of fields, as before.
        var named = Assert.Single(invoice.IndexDefinitions);
        Assert.Equal(("ux_dx_invoice_number", true), (named.Name, named.Unique));
        Assert.Equal([1, 2, 3, 4], named.Fields);
        Assert.Empty(named.Condition);
        Assert.Equal([3, 1], Assert.Single(invoice.Indexes));
    }

    [ConformanceFact]
    public void UnderATablePrefixAConventionNameFollowsTheTableAndADeclaredNameIsUsedAsWritten()
    {
        var model = Builder().UseTablePrefix("app_").Build(NewProvider());

        Assert.Equal(["ux_dx_invoice_number", "ix_app_DxInvoice_Year_Company"], model.Schema.Tables.Single(t => t.Name == "app_DxInvoice").Indexes.Select(i => i.Name));
        Open(model).Dispose();
        Open(Builder().UseTablePrefix("app_").UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider())).Dispose();
    }

    // ---- the index is used ----

    [ConformanceFact]
    public void AQueryFilteredOnTheIndexedColumnsUsesTheIndex()
    {
        var model = Model();
        using (var space = Open(model))
        {
            for (var i = 1; i <= 200; i++)
                Invoice(space, i % 4, i % 5, 2020 + (i % 7), i);
            space.CommitChanges();
        }

        // The statements a filter on these columns becomes, with literals so the plan can be asked for. Both declared indexes fit
        // the first filter, and which one a planner takes is its own choice, so the test asks only that the table is read through
        // one of them and not scanned; the second filter leaves out the leading columns of the unique index.
        string[] declared = ["ux_dx_invoice_number", "ix_DxInvoice_Year_Company"];
        var all = Db.QueryPlan("SELECT \"Id\" FROM \"DxInvoice\" WHERE \"Company\" = 1 AND \"Series\" = 1 AND \"Year\" = 2026 AND \"Number\" = 41");
        Assert.Contains(declared, name => all.Contains(name, StringComparison.Ordinal));
        var byYear = Db.QueryPlan("SELECT \"Id\" FROM \"DxInvoice\" WHERE \"Year\" = 2026");
        Assert.Contains(declared, name => byYear.Contains(name, StringComparison.Ordinal));

        // And the query itself returns the rows the index finds.
        using var check = Open(model);
        Assert.Equal(41L, check.Query<DxInvoice>().Single(x => x.Company == 1 && x.Series == 1 && x.Year == 2026 && x.Number == 41).Number);
    }

    [ConformanceFact]
    public void TheStatementsOfAFilterAreAnsweredFromTheIndex()
    {
        // A small table: SQL Server and PostgreSQL would scan it, so there are enough rows for the index to be the better way.
        var trace = new RecordingTrace();
        using var model = Builder().UseTrace(trace).Build(NewProvider());
        using (var space = Open(model))
        {
            for (var i = 1; i <= 3000; i++)
            {
                Invoice(space, i % 4, i % 5, 2020 + (i % 7), i);
                var label = space.CreateObject<DxLabel>();
                label.Shelf = i % 3;
                label.Tag = i % 2 == 0 ? i : null;
                space.CreateObject<DxCoupon>().Code = i;
            }
            space.CommitChanges();
        }

        using var read = Open(model);
        string PlanOf(Func<List<Guid>> query, int expected)
        {
            trace.Clear();
            Assert.Equal(expected, query().Count);
            var sql = trace.Entries.Select(static e => e.Command?.Sql).Last(static q => q?.StartsWith("SELECT", StringComparison.Ordinal) == true)!;
            return Db.QueryPlan(sql.Replace("@p0", "2998", StringComparison.Ordinal).Replace("$p0", "2998", StringComparison.Ordinal));
        }

        // The text the library sends, not one the test writes: an equality or a range on a column that can be NULL must still seek.
        Assert.Contains("dx_label_tag", PlanOf(() => read.Query<DxLabel>().Where(x => x.Tag == 2998).Select(static x => x.Id).ToList(), 1), StringComparison.Ordinal);
        Assert.Contains("dx_label_tag", PlanOf(() => read.Query<DxLabel>().Where(x => x.Tag >= 2998).Select(static x => x.Id).ToList(), 2), StringComparison.Ordinal);
        // An index over the rows that are not deleted: a database uses it only when the statement itself says "not deleted".
        Assert.Contains("ux_DxCoupon_Code", PlanOf(() => read.Query<DxCoupon>().Where(x => x.Code == 2998).Select(static x => x.Id).ToList(), 1), StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void DeletedAndLiveRowsStayApartWhenTheSameQueryRunsForBoth()
    {
        // The condition is part of the statement's text, so a statement kept for one of the two must not answer the other.
        using var model = Builder().Build(NewProvider());
        using (var space = Open(model))
        {
            var gone = space.CreateObject<DxCoupon>();
            gone.Code = 7;
            space.CommitChanges();
            space.Delete(gone);
            space.CreateObject<DxCoupon>().Code = 8;
            space.CommitChanges();
        }

        using var read = Open(model);
        for (var pass = 0; pass < 3; pass++)
        {
            Assert.Equal([8], read.Query<DxCoupon>().Where(static x => x.Code > 0).Select(static x => x.Code).ToList());
            Assert.Equal([7], read.Query<DxCoupon>().OnlyDeleted().Where(static x => x.Code > 0).Select(static x => x.Code).ToList());
            Assert.Equal([7, 8], read.Query<DxCoupon>().IncludeDeleted().Where(static x => x.Code > 0).OrderBy(static x => x.Code).Select(static x => x.Code).ToList());
        }
    }

    [ConformanceFact]
    public void ANegatedComparisonOfANullableColumnKeepsTheRowsWithoutAValue()
    {
        using var model = Builder().Build(NewProvider());
        using (var space = Open(model))
        {
            foreach (var tag in new int?[] { null, 1, 2, 3 })
            {
                var label = space.CreateObject<DxLabel>();
                label.Tag = tag;
            }
            space.CommitChanges();
        }

        using var read = Open(model);
        int Count(System.Linq.Expressions.Expression<Func<DxLabel, bool>> where) => read.Query<DxLabel>().Where(where).Count();
        // As in C#: a comparison with null is false, so its negation is true.
        Assert.Equal((1, 3), (Count(x => x.Tag == 2), Count(x => !(x.Tag == 2))));
        Assert.Equal((2, 2), (Count(x => x.Tag >= 2), Count(x => !(x.Tag >= 2))));
        Assert.Equal((1, 3), (Count(x => x.Tag < 2), Count(x => !(x.Tag < 2))));
        Assert.Equal(3, Count(x => !(x.Tag == 2 && x.Shelf == 0)));
        Assert.Equal(2, Count(x => !(x.Tag == 2 || x.Tag > 2)));
    }

    // ---- model errors: refused before anything is created ----

    [ConformanceFact]
    public void NotDeletedInAModelWithoutSoftDeleteIsSpo1119()
    {
        var error = Assert.Throws<SpoModelException>(() => Builder().UseSoftDelete(false).Build(NewProvider()));

        Assert.Equal(("SPO1119", SpoModelException.IndexNotDeletedWithoutSoftDelete), (error.Code, error.Code));
        Assert.Contains(typeof(DxCoupon).FullName!, error.Message, StringComparison.Ordinal);
        Assert.Contains("ux_DxCoupon_Code", error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AnIndexOnAPropertyWithoutAColumnIsSpo1118()
    {
        // With soft delete on, the index on IsDeleted is an ordinary index.
        var on = new SpoModelBuilder().AddModule<DxArchiveModule>().Build(NewProvider());
        Assert.Equal(["IsDeleted", "Kind"], Assert.Single(on.Schema.Tables.Single().Indexes).Columns);

        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<DxArchiveModule>().UseSoftDelete(false).Build(NewProvider()));
        Assert.Equal(("SPO1118", SpoModelException.IndexPropertyWithoutColumn), (error.Code, error.Code));
        Assert.Contains(typeof(DxArchive).FullName!, error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void TheSameIndexNameOnTwoTablesIsSpo1120()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<DxSharedNameModule>().Build(NewProvider()));

        Assert.Equal(("SPO1120", SpoModelException.DuplicateIndexName), (error.Code, error.Code));
        Assert.Contains("dx_shared_name", error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void ADeclaredNameThatIsNotAnIdentifierIsRefusedAtBuild()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<DxBadNameModule>().Build(NewProvider()));

        Assert.Equal(SpoModelException.InvalidName, error.Code);
        Assert.Empty(Db.TableNames());
    }

    [ConformanceFact]
    public void AnIndexOnATextColumnWithoutALengthWorksWhereTheProviderIndexesUnboundedTextAndIsRefusedWhereItCannot()
    {
        var model = new SpoModelBuilder().AddModule<DxTaggedModule>().Build(NewProvider());

        if (NewProvider().Name == "SQL Server")
        {
            // SQL Server cannot index nvarchar(max): the model is refused when its schema is first used, and nothing is created.
            var error = Assert.ThrowsAny<Exception>(() => Open(model).Dispose());
            Assert.Equal("SPO1122", error.GetType().GetProperty("Code")?.GetValue(error));
            Assert.Contains("ix_DxTagged_Label", error.Message, StringComparison.Ordinal);
            Assert.Contains("'Label'", error.Message, StringComparison.Ordinal);
            Assert.Empty(Db.TableNames());
            return;
        }

        using (var space = Open(model))
        {
            space.CreateObject<DxTagged>().Label = "blue";
            space.CommitChanges();
        }
        Open(new SpoModelBuilder().AddModule<DxTaggedModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider())).Dispose();
        Assert.Contains("ix_DxTagged_Label", Db.QueryPlan("SELECT \"Id\" FROM \"DxTagged\" WHERE \"Label\" = 'blue'"), StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AnIndexOnAColumnTheProviderCannotCompareIsSpo1121AndCreatesNothing()
    {
        var model = new SpoModelBuilder().AddModule<DxBlobModule>().Build(NewProvider());

        var error = Assert.Throws<SpoModelException>(() => Open(model).Dispose());

        Assert.Equal(("SPO1121", SpoModelException.IndexNotSupported), (error.Code, error.Code));
        Assert.Contains("ix_DxBlob_Hash", error.Message, StringComparison.Ordinal);
        Assert.Contains("'Hash'", error.Message, StringComparison.Ordinal);
        Assert.Contains(NewProvider().Name, error.Message, StringComparison.Ordinal);
        Assert.Empty(Db.TableNames());
    }
}
