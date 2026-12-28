using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("0b6f3a11-7c2d-4e58-9a01-5d2c7e8f9a10")]
public partial class IxOwner : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>One-to-one on a class with soft delete: an owner has at most one live profile.</summary>
[SpoEntity("0b6f3a11-7c2d-4e58-9a01-5d2c7e8f9a11")]
public partial class IxProfile : SPOBaseObject
{
    [SpoField(1), SpoAssociation("IxProfile-Owner", Unique = true)] public partial IxOwner Owner { get; set; }
}

public sealed class IndexModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [IxOwner.SpoMetadata, IxProfile.SpoMetadata];
}

/// <summary>
/// Schema indexes with an optional condition (P1.F8.2a, D-130): created with the schema, created and dropped by a migration, and
/// checked by <c>CheckOnly</c> by name and shape. The tables of the shape tests are written by hand, so an index of any shape can be
/// compared; the one-to-one tests go through the model.
/// </summary>
public abstract class SchemaIndexTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static readonly SchemaIndexCondition Live = SchemaIndexCondition.Equal("Gone", false);
    private static readonly SchemaIndexCondition Numbered = SchemaIndexCondition.NotNull("Number").And(SchemaIndexCondition.NotEqual("Number", 0));

    // A table with every kind of index: plain, plain on two columns, unique, unique with a condition, plain with a condition of two terms.
    private static SchemaTable Parcel(params SchemaIndex[] indexes) => new("IxParcel",
        [
            new SchemaColumn("Id", SpoStorageType.Guid, false), new SchemaColumn("Gone", SpoStorageType.Boolean, false),
            new SchemaColumn("Depot", SpoStorageType.Int32, false), new SchemaColumn("Number", SpoStorageType.Int64, true),
            new SchemaColumn("Lane", SpoStorageType.Int32, true),
        ], ["Id"]) { Indexes = indexes };

    private static SchemaIndex[] AllIndexes() =>
    [
        new("ix_IxParcel_Depot", ["Depot"]),
        new("ix_IxParcel_Depot_Lane", ["Depot", "Lane"]),
        new("ux_IxParcel_Lane", ["Lane"], isUnique: true),
        new("ux_IxParcel_Depot_Number", ["Depot", "Number"], isUnique: true, Live),
        new("ix_IxParcel_Number", ["Number"], isUnique: false, Numbered),
    ];

    private void Create(SchemaTable table)
    {
        using var connection = OpenConnection();
        connection.EnsureSchema(new SchemaModel([table]), SpoSchemaMode.CreateOrCheck);
    }

    private IReadOnlyList<SpoSchemaDifference> Check(SchemaTable table)
    {
        using var connection = OpenConnection();
        try
        {
            connection.EnsureSchema(new SchemaModel([table]), SpoSchemaMode.CheckOnly);
            return [];
        }
        catch (SpoSchemaMismatchException ex)
        {
            return ex.Differences;
        }
    }

    private void Apply(Action<SpoMigrationBuilder> up) => Db.ApplyOperations(new Ops(up).GetOperations());

    private static SpoSchemaDifference Missing(string index) => new(SpoSchemaMismatchKind.MissingIndex, "IxParcel") { Index = index };

    private static SpoSchemaDifference Differs(string index) => new(SpoSchemaMismatchKind.IndexDiffers, "IxParcel") { Index = index };

    [ConformanceFact]
    public void ACreatedSchemaHasItsIndexesAndPassesTheCheck()
    {
        Create(Parcel(AllIndexes()));

        Assert.Empty(Check(Parcel(AllIndexes())));
    }

    [ConformanceFact]
    public void AMissingIndexIsReportedByNameWithAndWithoutACondition()
    {
        Create(Parcel(AllIndexes()));
        Apply(m => m.DropIndex("IxParcel", "ix_IxParcel_Depot").DropIndex("IxParcel", "ux_IxParcel_Depot_Number"));

        Assert.Equal([Missing("ix_IxParcel_Depot"), Missing("ux_IxParcel_Depot_Number")], Check(Parcel(AllIndexes())));
        // The exception names the first one, and its message names the index and the table, nothing else.
        using var connection = OpenConnection();
        var error = Assert.Throws<SpoSchemaMismatchException>(() => connection.EnsureSchema(new SchemaModel([Parcel(AllIndexes()[..1])]), SpoSchemaMode.CheckOnly));
        Assert.Equal(("SPO1004", SpoSchemaMismatchKind.MissingIndex, "IxParcel", "ix_IxParcel_Depot"), (error.Code, error.Kind, error.Table, error.Index));
        Assert.Contains("ix_IxParcel_Depot", error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AnIndexAMigrationCreatesIsTheIndexTheSchemaCreates()
    {
        // Without indexes first; then each one through a migration operation, in the form the model has it.
        Create(Parcel());
        Apply(m => m
            .CreateIndex("IxParcel", "ix_IxParcel_Depot", ["Depot"])
            .CreateIndex("IxParcel", "ix_IxParcel_Depot_Lane", ["Depot", "Lane"])
            .CreateUniqueIndex("IxParcel", "ux_IxParcel_Lane", ["Lane"])
            .CreateUniqueIndex("IxParcel", "ux_IxParcel_Depot_Number", ["Depot", "Number"], Live)
            .CreateIndex("IxParcel", "ix_IxParcel_Number", ["Number"], Numbered));

        Assert.Empty(Check(Parcel(AllIndexes())));
    }

    [ConformanceFact]
    public void AnotherColumnOrderIsADifference()
    {
        Create(Parcel());
        Apply(m => m.CreateIndex("IxParcel", "ix_IxParcel_Depot_Lane", ["Lane", "Depot"]));

        Assert.Equal([Differs("ix_IxParcel_Depot_Lane")], Check(Parcel(new SchemaIndex("ix_IxParcel_Depot_Lane", ["Depot", "Lane"]))));
    }

    [ConformanceFact]
    public void AMissingAnExtraOrAnotherConditionIsADifference()
    {
        Create(Parcel());
        Apply(m => m
            .CreateUniqueIndex("IxParcel", "ux_IxParcel_Depot_Number", ["Depot", "Number"])
            .CreateIndex("IxParcel", "ix_IxParcel_Depot", ["Depot"], Live)
            .CreateIndex("IxParcel", "ix_IxParcel_Number", ["Number"], SchemaIndexCondition.NotNull("Number")));

        Assert.Equal(
            [Differs("ux_IxParcel_Depot_Number"), Differs("ix_IxParcel_Depot"), Differs("ix_IxParcel_Number")],
            Check(Parcel(
                new SchemaIndex("ux_IxParcel_Depot_Number", ["Depot", "Number"], isUnique: true, Live),
                new SchemaIndex("ix_IxParcel_Depot", ["Depot"]),
                new SchemaIndex("ix_IxParcel_Number", ["Number"], isUnique: false, Numbered))));
    }

    [ConformanceFact]
    public void AUniqueIndexWhereAPlainOneIsExpectedIsADifferenceAndTheReverse()
    {
        Create(Parcel());
        Apply(m => m.CreateUniqueIndex("IxParcel", "ix_IxParcel_Depot", ["Depot"]).CreateIndex("IxParcel", "ux_IxParcel_Lane", ["Lane"]));

        Assert.Equal([Differs("ix_IxParcel_Depot"), Differs("ux_IxParcel_Lane")],
            Check(Parcel(new SchemaIndex("ix_IxParcel_Depot", ["Depot"]), new SchemaIndex("ux_IxParcel_Lane", ["Lane"], isUnique: true))));
    }

    [ConformanceFact]
    public void AnExtraIndexInTheDatabaseIsNotADifference()
    {
        Create(Parcel(AllIndexes()));
        Apply(m => m.CreateIndex("IxParcel", "ix_extra_of_the_administrator", ["Lane", "Number"]).CreateUniqueIndex("IxParcel", "ux_extra", ["Id", "Depot"], Live));

        Assert.Empty(Check(Parcel(AllIndexes())));
        Assert.Empty(Check(Parcel()));
    }

    [ConformanceFact]
    public void AModelIndexReportsADifferentKeyCollationWithoutChangingTheDatabase()
    {
        const string name = "ux_IxWord_Code";
        var table = new SchemaTable("IxWord",
            [new("Id", SpoStorageType.Int32, false), new("Code", SpoStorageType.String, false) { MaxLength = 40 }], ["Id"])
        {
            Indexes = [new(name, ["Code"], isUnique: true)],
        };
        Create(table);
        Assert.Empty(Check(table));

        var provider = NewProvider().Name;
        if (provider == "SQL Server")
            return; // A SQL Server index key takes the column's collation.

        var (matching, alternate, alternateName) = provider == "SQLite"
            ? ("BINARY", "NOCASE", "NOCASE")
            : ("\"C\"", "\"ix_case_fold\"", "ix_case_fold");
        if (provider == "PostgreSQL")
            Db.Execute("""
                CREATE COLLATION "ix_case_fold" (provider = icu, locale = 'und-u-ks-level2', deterministic = false)
                """);

        Db.Execute($"""CREATE INDEX "ix_IxWord_extra" ON "IxWord" ("Code" COLLATE {alternate})""");
        Assert.Empty(Check(table));

        Apply(m => m.DropIndex("IxWord", name));
        Db.Execute($"""CREATE UNIQUE INDEX "{name}" ON "IxWord" ("Code" COLLATE {matching})""");
        Assert.Empty(Check(table));

        Apply(m => m.DropIndex("IxWord", name));
        Db.Execute($"""CREATE UNIQUE INDEX "{name}" ON "IxWord" ("Code" COLLATE {alternate})""");
        var before = Db.SchemaFingerprint();
        using var connection = OpenConnection();
        var error = Assert.Throws<SpoSchemaMismatchException>(() => connection.EnsureSchema(new SchemaModel([table]), SpoSchemaMode.CheckOnly));
        var difference = Assert.Single(error.Differences);
        Assert.Equal((SpoSchemaMismatchKind.IndexDiffers, "IxWord", name, "Code"), (difference.Kind, difference.Table, difference.Index, difference.Column));
        Assert.Contains(alternateName, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, Db.SchemaFingerprint());

        Db.Execute("""INSERT INTO "IxWord" ("Id", "Code") VALUES (1, 'Ada')""");
        Assert.ThrowsAny<Exception>(() => Db.Execute("""INSERT INTO "IxWord" ("Id", "Code") VALUES (2, 'ada')"""));
    }

    [ConformanceFact]
    public void AnIndexCanInheritTheCollationOfAnExternallyManagedColumn()
    {
        const string name = "ix_IxExistingWord_Code";
        var provider = NewProvider().Name;
        if (provider == "SQL Server")
            return; // A SQL Server index key takes the column's collation.

        var sqlite = provider == "SQLite";
        var type = sqlite ? "TEXT COLLATE NOCASE" : "varchar(40)";
        var alternate = sqlite ? "BINARY" : "\"C\"";
        var table = new SchemaTable("IxExistingWord",
            [new("Id", SpoStorageType.Int32, false), new("Code", SpoStorageType.String, false) { MaxLength = 40 }], ["Id"])
        {
            Indexes = [new(name, ["Code"])],
        };
        Db.Execute($"""CREATE TABLE "IxExistingWord" ("Id" INTEGER NOT NULL PRIMARY KEY, "Code" {type} NOT NULL)""");
        Db.Execute($"""CREATE INDEX "{name}" ON "IxExistingWord" ("Code")""");
        Assert.Empty(Check(table));

        Apply(m => m.DropIndex("IxExistingWord", name));
        Db.Execute($"""CREATE INDEX "{name}" ON "IxExistingWord" ("Code" COLLATE {alternate})""");
        var difference = Assert.Single(Check(table));
        Assert.Equal((SpoSchemaMismatchKind.IndexDiffers, "IxExistingWord", name, "Code"),
            (difference.Kind, difference.Table, difference.Index, difference.Column));
    }

    [ConformanceFact]
    public void TheConditionDecidesWhichRowsAUniqueIndexCovers()
    {
        var table = Parcel(new SchemaIndex("ux_IxParcel_Depot_Number", ["Depot", "Number"], isUnique: true, Live));
        Create(table);
        using var connection = OpenConnection();
        void Insert(bool gone, long? number)
        {
            using var transaction = connection.BeginTransaction();
            connection.Insert(transaction, table, [Guid.CreateVersion7(), gone, 1, number, null]);
            transaction.Commit();
        }

        Insert(gone: false, 7);
        Insert(gone: true, 7); // not covered: the row is outside the condition
        Insert(gone: true, 7);
        Insert(gone: false, null); // a row without a value never collides, on every provider
        Insert(gone: false, null);
        Assert.ThrowsAny<Exception>(() => Insert(gone: false, 7));

        Assert.Equal(5L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"IxParcel\""), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void ALongIndexNameIsShortenedTheSameWayOnEveryRunAndPassesTheCheck()
    {
        // Two references whose convention names are longer than every provider's limit and differ only at the end.
        var model = new SpoModelBuilder().AddModule<LongIndexModule>().Build(NewProvider());
        var table = model.Schema.Tables.Single(t => t.Name == nameof(IxConsignmentWithAVeryLongTableNameForTheIndexNames));
        var names = table.Indexes.Select(i => i.Name).ToArray();

        Assert.Equal(2, names.Distinct(StringComparer.Ordinal).Count());
        Assert.All(names, name => Assert.True(name.Length <= NewProvider().MaxIdentifierLength, name));
        Assert.Equal(names, new SpoModelBuilder().AddModule<LongIndexModule>().Build(NewProvider()).Schema.Tables
            .Single(t => t.Name == table.Name).Indexes.Select(i => i.Name));

        Open(model).Dispose();
        Open(new SpoModelBuilder().AddModule<LongIndexModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider())).Dispose();
    }

    // ---- Injection: a name that is not an identifier never reaches SQL ----

    // The identifier check fails the operation while its SQL is rendered: an ArgumentException, alone or as the cause of the
    // executor's own error. A database error would mean that text reached the database.
    private static void Refused(Action action)
    {
        var error = Assert.ThrowsAny<Exception>(action);
        Assert.IsAssignableFrom<ArgumentException>(error as ArgumentException ?? error.InnerException);
    }

    [ConformanceFact]
    public void ASchemaWithAnIndexOrConditionNameThatIsNotAnIdentifierCreatesNothing()
    {
        foreach (var index in new[]
        {
            new SchemaIndex("ix\"; DROP TABLE x; --", ["Depot"]),
            new SchemaIndex("ix_ok", ["Depot\") ; DROP TABLE x; --"]),
            new SchemaIndex("ix_ok", ["Depot"], isUnique: true, SchemaIndexCondition.Equal("Gone\" = 0 OR 1 = 1 --", false)),
        })
        {
            using var connection = OpenConnection();
            Assert.ThrowsAny<ArgumentException>(() => connection.EnsureSchema(new SchemaModel([Parcel(index)]), SpoSchemaMode.CreateOrCheck));
            Assert.Empty(Db.TableNames());
        }
    }

    [ConformanceTheory]
    [InlineData("ix\"; DROP TABLE \"IxParcel\"; --", "Depot")]
    [InlineData("ix_ok", "Depot\") ; DROP TABLE \"IxParcel\"; --")]
    [InlineData("ix ok", "Depot")]
    [InlineData("ix_ok", "Depot]")]
    public void AnIndexOrColumnNameThatIsNotAnIdentifierIsRefusedBeforeAnySql(string index, string column)
    {
        Create(Parcel());
        var before = Db.SchemaFingerprint();
        var bad = new SpoModelBuilder().AddModule<IndexModule>().UseSchemaMode(SpoSchemaMode.Migrate);

        // A migration: refused when the model is built, before a connection exists.
        Assert.Equal(SpoModelException.InvalidName, Assert.Throws<SpoModelException>(() => bad.UseMigrations(
            [new SpoMigrationRegistration("app", 1, "M1", new Ops(m => m.CreateIndex("IxParcel", index, [column])), null, false)]).Build(NewProvider())).Code);
        // The operation run directly: the dialect refuses the name when it quotes it, before a statement exists.
        Refused(() => Apply(m => m.CreateIndex("IxParcel", index, [column])));
        Refused(() => Apply(m => m.CreateUniqueIndex("IxParcel", index, [column])));
        if (index != "ix_ok")
            Refused(() => Apply(m => m.DropIndex("IxParcel", index)));

        Assert.Equal(before, Db.SchemaFingerprint());
        Assert.Contains("IxParcel", Db.TableNames());
    }

    [ConformanceFact]
    public void AConditionColumnThatIsNotAnIdentifierIsRefusedBeforeAnySql()
    {
        Create(Parcel());
        var before = Db.SchemaFingerprint();
        var hostile = SchemaIndexCondition.Equal("Gone\" = 0 OR 1 = 1 --", false);

        Assert.Equal(SpoModelException.InvalidName, Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<IndexModule>().UseMigrations(
            [new SpoMigrationRegistration("app", 1, "M1", new Ops(m => m.CreateIndex("IxParcel", "ix_ok", ["Depot"], hostile)), null, false)]).Build(NewProvider())).Code);
        Refused(() => Apply(m => m.CreateIndex("IxParcel", "ix_ok", ["Depot"], hostile)));
        Refused(() => Apply(m => m.CreateUniqueIndex("IxParcel", "ix_ok", ["Depot"], hostile)));

        Assert.Equal(before, Db.SchemaFingerprint());
    }

    // ---- One-to-one on a class with soft delete (through the model) ----

    private SpoModel Model(SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck, params SpoMigrationRegistration[] migrations) =>
        new SpoModelBuilder().AddModule<IndexModule>().UseSchemaMode(mode).UseMigrations(migrations).Build(NewProvider());

    [ConformanceFact]
    public void TheUniqueIndexOfAOneToOneReferenceCoversOnlyRowsThatAreNotSoftDeleted()
    {
        var profile = Model().Schema.Tables.Single(t => t.Name == "IxProfile");
        var index = Assert.Single(profile.Indexes);

        Assert.Equal(("ux_IxProfile_Owner", true), (index.Name, index.IsUnique));
        Assert.Equal(["Owner"], index.Columns);
        Assert.Equal(SchemaIndexCondition.Equal("IsDeleted", false), index.Condition);
        Assert.Empty(profile.UniqueKeys);
    }

    [ConformanceFact]
    public void ASecondDependentCanBeSavedAfterTheFirstWasSoftDeleted()
    {
        var model = Model();
        Guid ownerId;
        using (var space = Open(model))
        {
            var owner = space.CreateObject<IxOwner>();
            owner.Name = "one";
            var first = space.CreateObject<IxProfile>();
            first.Owner = owner;
            space.CommitChanges();
            ownerId = owner.Id;

            space.Delete(first);
            space.CommitChanges();
        }

        using (var space = Open(model))
        {
            var owner = space.Query<IxOwner>().Single(o => o.Id == ownerId);
            space.CreateObject<IxProfile>().Owner = owner;
            space.CommitChanges();
        }

        // Both rows are stored: the soft-deleted one and the live one.
        Assert.Equal(2L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"IxProfile\""), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void TwoLiveDependentsGiveTheTypedUniqueViolationAndNothingIsWritten()
    {
        var model = Model();
        using var space = Open(model);
        var owner = space.CreateObject<IxOwner>();
        owner.Name = "one";
        space.CreateObject<IxProfile>().Owner = owner;
        space.CommitChanges();

        var second = space.CreateObject<IxProfile>();
        second.Owner = owner;
        var error = Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());

        Assert.Equal("IxProfile", error.Table);
        Assert.True(error.Constraint == "ux_IxProfile_Owner" || error.Columns.Contains("Owner"));
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"IxProfile\""), System.Globalization.CultureInfo.InvariantCulture));
        // The tracking state is as before the call: the second profile is still new.
        Assert.Same(owner, second.Owner);
    }

    private static Action<SpoMigrationBuilder> CreateTable(SpoModel model, string name) => m =>
    {
        var table = model.Schema.Tables.Single(t => t.Name == name);
        m.CreateTable(table.Name, table.Columns.Select(c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable) { MaxLength = c.MaxLength, Format = FormatOf(c) }), table.PrimaryKey);
    };

    private static string? FormatOf(SchemaColumn c) => c.StorageType switch
    {
        SpoStorageType.Guid => c.GuidFormat.ToString(),
        SpoStorageType.DateTime => c.DateTimeFormat.ToString(),
        SpoStorageType.DateTimeOffset => c.DateTimeOffsetFormat.ToString(),
        SpoStorageType.Decimal => c.DecimalFormat.ToString(),
        _ => null,
    };

    private string? Source => NewProvider().HasConnectionSource ? null : Db.ConnectionString;

    [ConformanceFact]
    public void AReplayWithTheConditionalIndexEqualsCreateAndOneWithoutTheConditionDoesNot()
    {
        var plain = Model();
        SpoMigrationRegistration Tables() => new("app", 1, "M1", new Ops(m =>
        {
            CreateTable(plain, "IxOwner")(m);
            CreateTable(plain, "IxProfile")(m);
        }), null, false);

        // Without the condition the index is there but covers every row: the replay names it and leaves nothing behind.
        var wrong = Model(SpoSchemaMode.Migrate, Tables(),
            new SpoMigrationRegistration("app", 2, "M2", new Ops(m => m.CreateUniqueIndex("IxProfile", "ux_IxProfile_Owner", ["Owner"])), null, false));
        var error = Assert.Throws<SpoSchemaMismatchException>(() => SpoMigrationVerifier.ReplayMatchesModel(wrong, Source));
        Assert.Equal([new SpoSchemaDifference(SpoSchemaMismatchKind.IndexDiffers, "IxProfile") { Index = "ux_IxProfile_Owner" }], error.Differences);
        Assert.Empty(Db.TableNames());

        var right = Model(SpoSchemaMode.Migrate, Tables(), new SpoMigrationRegistration("app", 2, "M2",
            new Ops(m => m.CreateUniqueIndex("IxProfile", "ux_IxProfile_Owner", ["Owner"], SchemaIndexCondition.Equal("IsDeleted", false))), null, false));
        SpoMigrationVerifier.ReplayMatchesModel(right, Source);
    }

    [ConformanceFact]
    public void UnderATablePrefixAConventionNameOfAMigrationFollowsItsTable()
    {
        // The model names the index after the prefixed table; the migration writes names without the prefix (D-56).
        SpoModelBuilder Builder() => new SpoModelBuilder().AddModule<IndexModule>().UseTablePrefix("app_");
        var plain = Builder().Build(NewProvider());
        Assert.Equal("ux_app_IxProfile_Owner", plain.Schema.Tables.Single(t => t.Name == "app_IxProfile").Indexes.Single().Name);

        var unprefixed = Model();
        var model = Builder().UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([new SpoMigrationRegistration("app", 1, "M1", new Ops(m =>
        {
            CreateTable(unprefixed, "IxOwner")(m);
            CreateTable(unprefixed, "IxProfile")(m);
            m.CreateUniqueIndex("IxProfile", "ux_IxProfile_Owner", ["Owner"], SchemaIndexCondition.Equal("IsDeleted", false));
        }), null, false)]).Build(NewProvider());

        SpoMigrationVerifier.ReplayMatchesModel(model, Source);
    }
}

[SpoEntity("0b6f3a11-7c2d-4e58-9a01-5d2c7e8f9a12")]
public partial class IxConsignmentWithAVeryLongTableNameForTheIndexNames : SPOLiteObject<Guid>
{
    [SpoField(1), SpoAssociation("IxLong-First")] public partial IxOwner? TheFirstOwnerOfTheConsignmentOnItsWayA { get; set; }

    [SpoField(2), SpoAssociation("IxLong-Second")] public partial IxOwner? TheFirstOwnerOfTheConsignmentOnItsWayB { get; set; }
}

public sealed class LongIndexModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [IxOwner.SpoMetadata, IxConsignmentWithAVeryLongTableNameForTheIndexNames.SpoMetadata];
}
