using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// A text key without a declared length (450 characters on SQL Server, 442 in tenant mode) and an indexed text declared as 442. (An
/// indexed text without a length is unbounded on SQL Server and cannot be indexed at all.)
/// </summary>
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5c20")]
[SpoIndex(nameof(Declared))]
public partial class TnLabel : SPOLiteObject<string>
{
    [SpoField(2), SpoMaxLength(442)] public string Declared { get => field; set => SetPropertyValue(nameof(Declared), ref field, value); } = "";
}

public sealed class TenantLabelModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [TnLabel.SpoMetadata];
}

/// <summary>
/// Migrations that switch tenant mode on and off (card P1.F10.3b-1, D-88): a database with rows gets tenant mode with every key, foreign
/// key and index rebuilt, a failed check rolls everything back, turning it off needs a single tenant, and replay equals create.
/// Rows are written by raw SQL; the ObjectSpace stamps and filters the column from card P1.F10.4.
/// </summary>
public abstract class TenantMigrationTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-00000000000a");
    private static readonly Guid TenantB = new("0195f3a0-0000-7000-8000-00000000000b");

    /// <summary>Replays scaffolded operations through the public builder, as the scaffolded class does, with the tenant filled in.</summary>
    private sealed class Replay(IReadOnlyList<SpoMigrationOperation> operations) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m)
        {
            foreach (var o in operations)
            {
                _ = o.Kind switch
                {
                    SpoMigrationOperationKind.CreateTable => m.CreateTable(o.Table, o.Columns, o.KeyColumns, o.ForeignKeys),
                    SpoMigrationOperationKind.CreateIndex when o.Condition is { } c => m.CreateIndex(o.Table, o.Name!, o.KeyColumns, c),
                    SpoMigrationOperationKind.CreateIndex => m.CreateIndex(o.Table, o.Name!, o.KeyColumns),
                    SpoMigrationOperationKind.CreateUniqueIndex when o.Condition is { } c => m.CreateUniqueIndex(o.Table, o.Name!, o.KeyColumns, c),
                    SpoMigrationOperationKind.CreateUniqueIndex => m.CreateUniqueIndex(o.Table, o.Name!, o.KeyColumns),
                    SpoMigrationOperationKind.DropIndex => m.DropIndex(o.Table, o.Name!),
                    SpoMigrationOperationKind.EnableTenantMode => m.EnableTenantMode(TenantA, o.Name!, o.Tables),
                    SpoMigrationOperationKind.DisableTenantMode => m.DisableTenantMode(o.Name!, o.Tables),
                    _ => throw new InvalidOperationException(o.Kind.ToString()),
                };
            }
        }
    }

    private static SpoModelBuilder Plain() => new SpoModelBuilder().AddModule<TenantSchemaModule>();

    private static SpoModelBuilder Tenant() => Plain().UseTenantMode();

    private SpoMigrationScaffoldResult Scaffold(SpoModelBuilder builder, string? previous, long version)
    {
        var result = SpoMigrationScaffolder.Scaffold(builder.Define(), NewProvider(), previous, new SpoMigrationScaffoldOptions { Version = version, Name = "M" + version });
        Assert.Empty(result.Refused);
        return result;
    }

    private static SpoMigrationRegistration Registration(SpoMigrationScaffoldResult result, long version) =>
        new("app", version, "M" + version, new Replay(result.Operations), null, result.LosesData);

    private SpoModel Migrating(SpoModelBuilder builder, params SpoMigrationRegistration[] migrations) =>
        builder.UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations(migrations).Build(NewProvider());

    // The structure only: an ObjectSpace of tenant mode needs a tenant in its context, which this card does not use.
    private void CheckOnly(SpoModelBuilder builder)
    {
        using var connection = OpenConnection();
        connection.EnsureSchema(builder.Build(NewProvider()).Schema, SpoSchemaMode.CheckOnly);
    }

    private string Literal(Guid tenant) => Db.GuidLiteral(tenant);

    private long Scalar(string sql) => Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture);

    // Release 1 (plain) installed and filled: two customers (one the parent of the other), a tag linked to a customer, an order with a
    // number and its counter, a passport.
    private SpoMigrationScaffoldResult InstallWithRows()
    {
        var first = Scaffold(Plain(), null, 1);
        Db.ApplyMigrations(Migrating(Plain(), Registration(first, 1)));
        var entity = Literal(new Guid("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5c03"));
        Db.Execute("""
            INSERT INTO "TnCustomer" ("Id", "Code", "Parent") VALUES (1, 'C-1', NULL);
            INSERT INTO "TnCustomer" ("Id", "Code", "Parent") VALUES (2, 'C-2', 1);
            INSERT INTO "TnTag" ("Id", "Name") VALUES ('t1', 'Tag');
            INSERT INTO "TnCustomerTags" ("TnCustomer", "TnTag") VALUES (1, 't1');
            INSERT INTO "TnOrder" ("Id", "Customer", "Number") VALUES (1, 2, 1);
            INSERT INTO "TnPassport" ("Id", "Customer") VALUES (1, 1);
            """ + $"INSERT INTO \"spo_sequence\" (\"entity_id\", \"field_no\", \"series_key\", \"next_value\") VALUES ({entity}, 2, '', 2);");
        return first;
    }

    private static readonly string[] Tables = ["TnCustomer", "TnTag", "TnOrder", "TnPassport", "TnCustomerTags", "spo_sequence"];

    [ConformanceFact]
    public void ADatabaseWithRowsGetsTenantModeWithEveryRowInTheGivenTenantAndItsKeysRebuilt()
    {
        var first = InstallWithRows();
        var enable = Scaffold(Tenant(), first.Snapshot, 2);
        var operation = Assert.Single(enable.Operations);
        Assert.Equal((SpoMigrationOperationKind.EnableTenantMode, "TenantId", (Guid?)null), (operation.Kind, operation.Name, operation.ExistingRowsTenant));
        Assert.Equal(["TnCustomer", "TnTag", "TnOrder", "TnPassport", "TnCustomerTags"], operation.Tables);

        Db.ApplyMigrations(Migrating(Tenant(), Registration(first, 1), Registration(enable, 2)));

        CheckOnly(Tenant());
        foreach (var table in Tables)
            Assert.Equal(0, Scalar($"SELECT count(*) FROM \"{table}\" WHERE \"TenantId\" <> {Literal(TenantA)}"));
        Assert.Equal((2L, 1L, 1L, 1L, 1L, 1L), (Scalar("SELECT count(*) FROM \"TnCustomer\""), Scalar("SELECT count(*) FROM \"TnTag\""),
            Scalar("SELECT count(*) FROM \"TnCustomerTags\""), Scalar("SELECT count(*) FROM \"TnOrder\""), Scalar("SELECT count(*) FROM \"TnPassport\""),
            Scalar("SELECT count(*) FROM \"spo_sequence\"")));
        Assert.Equal(1, Scalar("SELECT \"Parent\" FROM \"TnCustomer\" WHERE \"Id\" = 2"));
        Assert.Equal(2, Scalar("SELECT \"Customer\" FROM \"TnOrder\" WHERE \"Id\" = 1"));

        // The rebuilt foreign keys keep a reference inside its tenant; the same id may now exist in another tenant.
        Db.ExecuteWithForeignKeys($"INSERT INTO \"TnCustomer\" (\"TenantId\", \"Id\", \"Code\") VALUES ({Literal(TenantB)}, 1, 'C-1')");
        Assert.Contains("foreign key", Assert.ThrowsAny<Exception>(() => Db.ExecuteWithForeignKeys(
            $"INSERT INTO \"TnOrder\" (\"TenantId\", \"Id\", \"Customer\", \"Number\") VALUES ({Literal(TenantB)}, 9, 2, 9)")).Message, StringComparison.OrdinalIgnoreCase);

        Assert.False(Scaffold(Tenant(), enable.Snapshot, 3).HasChanges);
    }

    [ConformanceFact]
    public void TheRebuildKeepsAnIndexOfItsOwnWithItsNameAndAConditionWithAQuotedLiteral()
    {
        var first = InstallWithRows();
        // A condition whose literal itself holds ") WHERE ": the catalog's own text comes back unchanged.
        Db.Execute("CREATE INDEX \"ix_own\" ON \"TnCustomer\" (\"Code\") WHERE \"Code\" <> 'a'') WHERE x'");
        var enable = Scaffold(Tenant(), first.Snapshot, 2);

        Db.ApplyMigrations(Migrating(Tenant(), Registration(first, 1), Registration(enable, 2)));

        // The database's own text of the condition: SQLite keeps it as written, the others normalize it around the literal.
        var own = Assert.IsType<IndexShape>(Db.IndexDescription("TnCustomer", "ix_own"));
        Assert.Equal(["TenantId", "Code"], own.Columns);
        Assert.Contains("'a'') WHERE x'", own.Condition, StringComparison.Ordinal);
        // A convention index takes the convention's new name; the old one is gone.
        Assert.NotNull(Db.IndexDescription("TnCustomer", "ux_TnCustomer_TenantId_Code"));
        Assert.Null(Db.IndexDescription("TnCustomer", "ux_TnCustomer_Code"));
    }

    [ConformanceFact]
    public void AForeignKeyViolationFoundBeforeTheCommitRollsEverythingBack()
    {
        var first = InstallWithRows();
        // An orphan written with foreign-key enforcement off.
        Db.ExecuteWithoutForeignKeys("TnOrder", "INSERT INTO \"TnOrder\" (\"Id\", \"Customer\", \"Number\") VALUES (2, 99, 2)");
        var enable = Scaffold(Tenant(), first.Snapshot, 2);

        var error = Assert.Throws<SpoMigrationRunException>(() => Db.ApplyMigrations(Migrating(Tenant(), Registration(first, 1), Registration(enable, 2))));

        Assert.Equal(SpoMigrationOperationFailureKind.ForeignKeysViolated, Assert.IsType<SpoMigrationOperationException>(error.InnerException).Kind);
        Assert.DoesNotContain("TenantId", Db.ColumnNames("TnCustomer"));
        Assert.NotNull(Db.IndexDescription("TnCustomer", "ux_TnCustomer_Code"));
        Assert.Equal(2, Scalar("SELECT count(*) FROM \"TnOrder\""));
        CheckOnly(Plain());
    }

    [ConformanceFact]
    public void ASeriesKeyLongerThanTheTenantLimitIsRefusedBeforeAnyChange()
    {
        var first = InstallWithRows();
        Db.Execute($"UPDATE \"spo_sequence\" SET \"series_key\" = '{new string('k', 433)}'");
        var enable = Scaffold(Tenant(), first.Snapshot, 2);

        var error = Assert.Throws<SpoMigrationRunException>(() => Db.ApplyMigrations(Migrating(Tenant(), Registration(first, 1), Registration(enable, 2))));

        var inner = Assert.IsType<SpoMigrationOperationException>(error.InnerException);
        Assert.Equal((SpoMigrationOperationException.KeyTooLongCode, "spo_sequence", "series_key"), (inner.Code, inner.Table, inner.Column));
        Assert.DoesNotContain("kkkk", inner.Message, StringComparison.Ordinal);
        CheckOnly(Plain());
    }

    [ConformanceFact]
    public void TurningTenantModeOffWithOneTenantRebuildsThePlainSchemaAndKeepsTheRows()
    {
        var first = InstallWithRows();
        var enable = Scaffold(Tenant(), first.Snapshot, 2);
        var disable = Scaffold(Plain(), enable.Snapshot, 3);
        Assert.True(disable.LosesData);
        Assert.Equal(SpoMigrationOperationKind.DisableTenantMode, Assert.Single(disable.Operations).Kind);

        Db.ApplyMigrations(Migrating(Plain(), Registration(first, 1), Registration(enable, 2), Registration(disable, 3)));

        CheckOnly(Plain());
        Assert.DoesNotContain("TenantId", Db.ColumnNames("TnCustomer"));
        Assert.Equal((2L, 1L, 1L), (Scalar("SELECT count(*) FROM \"TnCustomer\""), Scalar("SELECT count(*) FROM \"TnCustomerTags\""), Scalar("SELECT count(*) FROM \"spo_sequence\"")));
        Assert.NotNull(Db.IndexDescription("TnCustomer", "ux_TnCustomer_Code"));
        Assert.False(Scaffold(Plain(), disable.Snapshot, 4).HasChanges);
    }

    [ConformanceTheory]
    [InlineData("TnTag")]
    [InlineData("TnCustomerTags")]
    [InlineData("spo_sequence")]
    public void TurningTenantModeOffIsRefusedWhenATableHoldsTwoTenantsAndNothingChanges(string table)
    {
        var first = InstallWithRows();
        var enable = Scaffold(Tenant(), first.Snapshot, 2);
        Db.ApplyMigrations(Migrating(Tenant(), Registration(first, 1), Registration(enable, 2)));
        var b = Literal(TenantB);
        // Written with foreign-key enforcement off: the check of the tenants comes before anything else.
        Db.ExecuteWithoutForeignKeys(table, table switch
        {
            "TnTag" => $"INSERT INTO \"TnTag\" (\"TenantId\", \"Id\", \"Name\") VALUES ({b}, 't2', 'Other')",
            "TnCustomerTags" => $"INSERT INTO \"TnCustomerTags\" (\"TenantId\", \"TnCustomer\", \"TnTag\") VALUES ({b}, 1, 't1')",
            _ => $"INSERT INTO \"spo_sequence\" (\"TenantId\", \"entity_id\", \"field_no\", \"series_key\", \"next_value\") SELECT {b}, \"entity_id\", 2, '', 5 FROM \"spo_sequence\"",
        });
        var disable = Scaffold(Plain(), enable.Snapshot, 3);

        var error = Assert.Throws<SpoMigrationRunException>(() =>
            Db.ApplyMigrations(Migrating(Plain(), Registration(first, 1), Registration(enable, 2), Registration(disable, 3))));

        var inner = Assert.IsType<SpoMigrationOperationException>(error.InnerException);
        Assert.Equal((SpoMigrationOperationException.MultipleTenantsCode, table, (string?)null), (inner.Code, inner.Table, inner.Column));
        Assert.Contains("TenantId", Db.ColumnNames("TnCustomer"));
        Assert.Equal(0, Scalar("SELECT count(*) FROM \"spo_migrations\" WHERE \"version\" = 3"));
    }

    [ConformanceFact]
    public void AModelThatTurnedTenantModeOnInItsThirdMigrationReplaysToTheModel()
    {
        var nodes = () => new SpoModelBuilder().AddModule<TenantNodeModule>();
        var both = () => nodes().AddModule<TenantSchemaModule>();
        var first = Scaffold(nodes(), null, 1);
        var second = Scaffold(both(), first.Snapshot, 2);
        var third = Scaffold(both().UseTenantMode(), second.Snapshot, 3);
        Assert.Equal(SpoMigrationOperationKind.EnableTenantMode, Assert.Single(third.Operations).Kind);

        var model = Migrating(both().UseTenantMode(), Registration(first, 1), Registration(second, 2), Registration(third, 3));
        SpoMigrationVerifier.ReplayMatchesModel(model, NewProvider().HasConnectionSource ? null : Db.ConnectionString);
    }

    [ConformanceFact]
    public void TablesCreatedAfterTheSwitchHaveTheTenantShapeAndReplayToTheModel()
    {
        var nodes = () => new SpoModelBuilder().AddModule<TenantNodeModule>();
        var first = Scaffold(nodes(), null, 1);
        var second = Scaffold(nodes().UseTenantMode(), first.Snapshot, 2);
        var third = Scaffold(nodes().AddModule<TenantSchemaModule>().UseTenantMode(), second.Snapshot, 3);
        var created = third.Operations.First(o => o.Kind == SpoMigrationOperationKind.CreateTable && o.Table == "TnOrder");
        Assert.Equal("TenantId", created.Columns[0].Name);
        Assert.Equal(["TenantId", "Id"], created.KeyColumns);
        Assert.Equal(["TenantId", "Customer"], Assert.Single(created.ForeignKeys).Columns);

        var model = Migrating(nodes().AddModule<TenantSchemaModule>().UseTenantMode(), Registration(first, 1), Registration(second, 2), Registration(third, 3));
        SpoMigrationVerifier.ReplayMatchesModel(model, NewProvider().HasConnectionSource ? null : Db.ConnectionString);
    }

    [ConformanceFact]
    public void MigratingOneReleaseAtATimeThroughTheSwitchGivesTheModel()
    {
        var nodes = () => new SpoModelBuilder().AddModule<TenantNodeModule>();
        var first = Scaffold(nodes(), null, 1);
        Db.ApplyMigrations(Migrating(nodes(), Registration(first, 1)));
        Db.Execute("INSERT INTO \"TnNode\" (\"Id\", \"Parent\") VALUES (1, NULL); INSERT INTO \"TnNode\" (\"Id\", \"Parent\") VALUES (2, 1)");
        var second = Scaffold(nodes().UseTenantMode(), first.Snapshot, 2);
        Db.ApplyMigrations(Migrating(nodes().UseTenantMode(), Registration(first, 1), Registration(second, 2)));
        var third = Scaffold(nodes().AddModule<TenantSchemaModule>().UseTenantMode(), second.Snapshot, 3);
        Db.ApplyMigrations(Migrating(nodes().AddModule<TenantSchemaModule>().UseTenantMode(), Registration(first, 1), Registration(second, 2), Registration(third, 3)));

        CheckOnly(nodes().AddModule<TenantSchemaModule>().UseTenantMode());
        Assert.Equal(1, Scalar($"SELECT \"Parent\" FROM \"TnNode\" WHERE \"Id\" = 2 AND \"TenantId\" = {Literal(TenantA)}"));
    }

    // The built-in counter stream keeps the hash of the model it was applied with; a later migration of the application changes the
    // model, and the database is still current (it failed with SPO1042 before card P1.F10.3b-1).
    [ConformanceFact]
    public void AModelThatNumbersStaysCurrentAfterAMigrationOfTheApplicationStream()
    {
        var both = () => Plain().AddModule<TenantNodeModule>();
        var first = Scaffold(Plain(), null, 1);
        Db.ApplyMigrations(Migrating(Plain(), Registration(first, 1)));
        var second = Scaffold(both(), first.Snapshot, 2);

        Db.ApplyMigrations(Migrating(both(), Registration(first, 1), Registration(second, 2)));

        Open(both().UseSchemaMode(SpoSchemaMode.RequireCurrent).UseMigrations([Registration(first, 1), Registration(second, 2)]).Build(NewProvider())).Dispose();
    }

    // The stream that carries the model hash still catches a model that changed without a migration.
    [ConformanceFact]
    public void AStaleApplicationStreamIsStillCaughtByRequireCurrent()
    {
        var first = Scaffold(Plain(), null, 1);
        Db.ApplyMigrations(Migrating(Plain(), Registration(first, 1)));

        var changed = Plain().AddModule<TenantNodeModule>().UseSchemaMode(SpoSchemaMode.RequireCurrent).UseMigrations([Registration(first, 1)]).Build(NewProvider());

        Assert.Equal("SPO1042", Assert.Throws<SpoMigrationStateException>(() => Open(changed).Dispose()).Code);
    }

    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static SpoMigrationOperationException Inner(SpoMigrationRunException error) => Assert.IsType<SpoMigrationOperationException>(error.InnerException);

    // A database created before card P1.F10.2 has the database's own foreign-key names; the switch finds the key by its shape.
    [ConformanceFact]
    public void AForeignKeyWithTheDatabasesOwnNameIsFoundByItsShape()
    {
        var first = InstallWithRows();
        Db.RenameForeignKey("TnOrder", SchemaNames.ForeignKey("TnOrder", ["Customer"], 63), "TnOrder_Customer_fkey");
        var enable = Scaffold(Tenant(), first.Snapshot, 2);

        Db.ApplyMigrations(Migrating(Tenant(), Registration(first, 1), Registration(enable, 2)));

        CheckOnly(Tenant());
        Assert.Contains("foreign key", Assert.ThrowsAny<Exception>(() => Db.ExecuteWithForeignKeys(
            $"INSERT INTO \"TnOrder\" (\"TenantId\", \"Id\", \"Customer\", \"Number\") VALUES ({Literal(TenantB)}, 9, 2, 9)")).Message, StringComparison.OrdinalIgnoreCase);
    }

    // SQL Server: an undeclared key text is 450 characters, 442 in tenant mode, and 450 again after; a declared 442 stays 442.
    [ConformanceFact]
    public void KeyTextsTakeTheTenantLengthAndADeclaredLengthStays()
    {
        var plain = () => new SpoModelBuilder().AddModule<TenantLabelModule>();
        var first = Scaffold(plain(), null, 1);
        Db.ApplyMigrations(Migrating(plain(), Registration(first, 1)));
        Db.Execute("INSERT INTO \"TnLabel\" (\"Id\", \"Declared\") VALUES ('a', 'b')");
        var (name, declared) = (Db.ColumnLength("TnLabel", "Id"), Db.ColumnLength("TnLabel", "Declared"));
        var enable = Scaffold(plain().UseTenantMode(), first.Snapshot, 2);
        var disable = Scaffold(plain(), enable.Snapshot, 3);

        Db.ApplyMigrations(Migrating(plain().UseTenantMode(), Registration(first, 1), Registration(enable, 2)));
        var tenantName = Db.ColumnLength("TnLabel", "Id");
        Assert.Equal(declared, Db.ColumnLength("TnLabel", "Declared"));
        Db.ApplyMigrations(Migrating(plain(), Registration(first, 1), Registration(enable, 2), Registration(disable, 3)));

        Assert.Equal(name == 450 ? 442 : name, tenantName);
        Assert.Equal((name, declared), (Db.ColumnLength("TnLabel", "Id"), Db.ColumnLength("TnLabel", "Declared")));
        CheckOnly(plain());
    }

    [ConformanceFact]
    public void AnIndexTheSwitchDoesNotRebuildIsRefusedByTableAndNameWithNothingChanged()
    {
        var first = InstallWithRows();
        Db.Execute(Db.UnrebuiltIndexSql("ix_bad", "TnCustomer", "Code", "Parent"));
        var enable = Scaffold(Tenant(), first.Snapshot, 2);

        var inner = Inner(Assert.Throws<SpoMigrationRunException>(() => Db.ApplyMigrations(Migrating(Tenant(), Registration(first, 1), Registration(enable, 2)))));

        Assert.Equal((SpoMigrationOperationException.TableNotConvertibleCode, "TnCustomer", "ix_bad"), (inner.Code, inner.Table, inner.Column));
        Assert.DoesNotContain("TenantId", Db.ColumnNames("TnCustomer"));
    }

    [ConformanceFact]
    public void AForeignKeyWithADeleteActionIsRefusedByTableAndNameWithNothingChanged()
    {
        var first = InstallWithRows();
        if (!Db.TryAddCascadingForeignKey("TnPassport", "fk_cascade", "Customer", "TnCustomer", "Id"))
            return;
        var enable = Scaffold(Tenant(), first.Snapshot, 2);

        var inner = Inner(Assert.Throws<SpoMigrationRunException>(() => Db.ApplyMigrations(Migrating(Tenant(), Registration(first, 1), Registration(enable, 2)))));

        Assert.Equal((SpoMigrationOperationException.TableNotConvertibleCode, "TnPassport", "fk_cascade"), (inner.Code, inner.Table, inner.Column));
        Assert.DoesNotContain("TenantId", Db.ColumnNames("TnPassport"));
    }

    // The reference column a migration adds in tenant mode has a composite foreign key; SQLite cannot add one to an existing table.
    [ConformanceFact]
    public void AReferenceColumnAddedInTenantModeHasACompositeForeignKey()
    {
        var nodes = () => new SpoModelBuilder().AddModule<TenantNodeModule>().UseTenantMode();
        Db.ApplyMigrations(Migrating(nodes(), Registration(Scaffold(nodes(), null, 1), 1)));
        var add = new Ops(m => m.AddColumn("TnNode", new SpoMigrationColumn("Other", SpoStorageType.Int32, true),
            new SpoMigrationForeignKey(["TenantId", "Other"], "TnNode", ["TenantId", "Id"]))).GetOperations();

        if (NewProvider().Name == "SQLite")
        {
            Assert.Equal(SpoMigrationOperationException.RefusedCode, Assert.IsType<SpoMigrationOperationException>(Record.Exception(() => Db.ApplyOperations(add))).Code);
            return;
        }
        Db.ApplyOperations(add);

        Db.Execute($"INSERT INTO \"TnNode\" (\"TenantId\", \"Id\") VALUES ({Literal(TenantA)}, 1)");
        Db.Execute($"INSERT INTO \"TnNode\" (\"TenantId\", \"Id\", \"Other\") VALUES ({Literal(TenantA)}, 2, 1)");
        Assert.Contains("foreign key", Assert.ThrowsAny<Exception>(() => Db.Execute(
            $"INSERT INTO \"TnNode\" (\"TenantId\", \"Id\", \"Other\") VALUES ({Literal(TenantB)}, 3, 1)")).Message, StringComparison.OrdinalIgnoreCase);
    }

    // Card P1.F10.15: the module's own stream, scaffolded by the module without tenant mode.
    private static readonly string ModuleStream = typeof(TenantSchemaModule).FullName!;

    private SpoMigrationScaffoldResult ScaffoldModule(SpoModelBuilder builder, string? previous, long version)
    {
        var result = SpoMigrationScaffolder.Scaffold(builder.Define(), NewProvider(), previous,
            new SpoMigrationScaffoldOptions { Stream = ModuleStream, Version = version, Name = "M" + version });
        Assert.Empty(result.Refused);
        return result;
    }

    private static SpoMigrationRegistration ModuleRegistration(IReadOnlyList<SpoMigrationOperation> operations, long version) =>
        new(ModuleStream, version, "M" + version, new Replay(operations), null, false);


    [ConformanceFact]
    public void AModuleStreamWrittenWithoutTenantModeTakesTheTenantShapeAndReplaysToTheModel()
    {
        var first = ScaffoldModule(Plain(), null, 1);
        Assert.DoesNotContain(first.Operations, o => o.Columns.Any(c => c.Name == "TenantId"));
        // A later module release drops and re-creates the convention-named unique index on Code: the drop follows the tenant name.
        var unique = first.Operations.Single(o => o.Kind == SpoMigrationOperationKind.CreateUniqueIndex && o.Table == "TnCustomer");
        var second = new Ops(m => m.DropIndex("TnCustomer", unique.Name!).CreateUniqueIndex("TnCustomer", unique.Name!, unique.KeyColumns)).GetOperations();

        var model = Migrating(Tenant(), ModuleRegistration(first.Operations, 1), ModuleRegistration(second, 2));
        var created = model.MigrationPlan.Migrations.First(m => m.Stream == ModuleStream).Operations.First(o => o.Kind == SpoMigrationOperationKind.CreateTable && o.Table == "TnOrder");
        Assert.Equal("TenantId", created.Columns[0].Name);
        Assert.Equal(["TenantId", "Id"], created.KeyColumns);
        Assert.Equal(["TenantId", "Customer"], Assert.Single(created.ForeignKeys).Columns);
        SpoMigrationVerifier.ReplayMatchesModel(model, NewProvider().HasConnectionSource ? null : Db.ConnectionString);
    }

    [ConformanceFact]
    public void AModuleStreamWrittenWithoutTenantModeMigratesADatabaseToTheTenantShape()
    {
        var first = ScaffoldModule(Plain(), null, 1);
        var model = Migrating(Tenant(), ModuleRegistration(first.Operations, 1));

        // Applied to a database: the structure is the tenant model's, and two tenants may hold the same key.
        Db.ApplyMigrations(model);
        CheckOnly(Tenant());
        Db.Execute($"INSERT INTO \"TnCustomer\" (\"TenantId\", \"Id\", \"Code\") VALUES ({Literal(TenantA)}, 1, 'C-1')");
        Db.Execute($"INSERT INTO \"TnCustomer\" (\"TenantId\", \"Id\", \"Code\") VALUES ({Literal(TenantB)}, 1, 'C-1')");
        Assert.Equal(2, Scalar("SELECT count(*) FROM \"TnCustomer\""));
    }

    // The application owns TnNode and switches tenant mode in its second migration; the module stream owns the TnCustomer tables.
    private SpoMigrationRegistration[] SwitchingApplication()
    {
        var nodes = () => new SpoModelBuilder().AddModule<TenantNodeModule>();
        var first = Scaffold(nodes(), null, 1);
        var second = Scaffold(nodes().UseTenantMode(), first.Snapshot, 2);
        Assert.Equal(SpoMigrationOperationKind.EnableTenantMode, Assert.Single(second.Operations).Kind);
        return [Registration(first, 1), Registration(second, 2)];
    }

    private static SpoModelBuilder BothModules() => new SpoModelBuilder().AddModule<TenantNodeModule>().AddModule<TenantSchemaModule>();

    // A later module release, written after the switch without knowing it: it drops and re-creates the unique index on Code.
    private static IReadOnlyList<SpoMigrationOperation> RecreateCodeIndex(SpoMigrationScaffoldResult first)
    {
        var unique = first.Operations.Single(o => o.Kind == SpoMigrationOperationKind.CreateUniqueIndex && o.Table == "TnCustomer");
        return new Ops(m => m.DropIndex("TnCustomer", unique.Name!).CreateUniqueIndex("TnCustomer", unique.Name!, unique.KeyColumns)).GetOperations();
    }

    [ConformanceFact]
    public void WhenTheApplicationSwitchesTenantModeTheModuleTablesAreConvertedAndReplayEqualsCreate()
    {
        var module = ScaffoldModule(new SpoModelBuilder().AddModule<TenantSchemaModule>(), null, 1);
        var app = SwitchingApplication();

        var model = Migrating(BothModules().UseTenantMode(), [ModuleRegistration(module.Operations, 1), ModuleRegistration(RecreateCodeIndex(module), 2), .. app]);
        var enable = model.MigrationPlan.Migrations.Single(m => m.Stream == "app" && m.Version == 2).Operations.Single();
        Assert.Equal(["TnNode", "TnCustomer", "TnTag", "TnOrder", "TnPassport", "TnCustomerTags"], enable.Tables);
        SpoMigrationVerifier.ReplayMatchesModel(model, NewProvider().HasConnectionSource ? null : Db.ConnectionString);
    }

    [ConformanceFact]
    public void APlainDatabaseUpgradesThroughTheSwitchAndALaterModuleMigrationRunsInTheTenantShape()
    {
        var module = ScaffoldModule(new SpoModelBuilder().AddModule<TenantSchemaModule>(), null, 1);
        var app = SwitchingApplication();

        // Release 1, plain: the module's tables and the application's.
        Db.ApplyMigrations(Migrating(BothModules(), ModuleRegistration(module.Operations, 1), app[0]));
        Db.Execute("INSERT INTO \"TnCustomer\" (\"Id\", \"Code\") VALUES (1, 'C-1')");

        // Release 2 switches: the module's tables are converted with the application's, their rows in the given tenant.
        Db.ApplyMigrations(Migrating(BothModules().UseTenantMode(), [ModuleRegistration(module.Operations, 1), .. app]));
        CheckOnly(BothModules().UseTenantMode());
        Assert.Equal(1, Scalar($"SELECT count(*) FROM \"TnCustomer\" WHERE \"TenantId\" = {Literal(TenantA)}"));

        // Release 3 brings a module migration written without tenant mode: the database is past the switch, so it runs in the tenant shape.
        Db.ApplyMigrations(Migrating(BothModules().UseTenantMode(), [ModuleRegistration(module.Operations, 1), ModuleRegistration(RecreateCodeIndex(module), 2), .. app]));
        CheckOnly(BothModules().UseTenantMode());
        Db.Execute($"INSERT INTO \"TnCustomer\" (\"TenantId\", \"Id\", \"Code\") VALUES ({Literal(TenantB)}, 1, 'C-1')");
        Assert.Equal(2, Scalar("SELECT count(*) FROM \"TnCustomer\""));
    }

    [ConformanceFact]
    public void AModuleMigrationKeepsItsChecksumInTenantMode()
    {
        var first = ScaffoldModule(Plain(), null, 1);
        var plain = Migrating(Plain(), ModuleRegistration(first.Operations, 1)).MigrationPlan.Migrations.First(m => m.Stream == ModuleStream);
        var tenant = Migrating(Tenant(), ModuleRegistration(first.Operations, 1)).MigrationPlan.Migrations.First(m => m.Stream == ModuleStream);

        Assert.Equal(plain.Checksum, tenant.Checksum);
        Assert.NotEqual(plain.Operations.Count(o => o.Columns.Any(c => c.Name == "TenantId")), tenant.Operations.Count(o => o.Columns.Any(c => c.Name == "TenantId")));
    }

    [ConformanceFact]
    public void ADatabaseCreatedInTenantModeBeforeMigrationsIsAdoptedByItsExportedSnapshot()
    {
        // Card P1.F10.21: the exported snapshot carries tenant mode, so the baseline is checked in the tenant shape.
        var labels = () => new SpoModelBuilder().AddModule<TenantLabelModule>().UseTenantMode();
        var model = labels().Build(NewProvider());
        using (var connection = OpenConnection())
            connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);

        Db.ApplyMigrations(labels().UseSchemaMode(SpoSchemaMode.Migrate)
            .UseBaseline(new SpoBaselineRegistration("app", 1, "BeforeMigrations", model.ExportSchemaSnapshot())).Build(NewProvider()));

        var row = Assert.Single(Db.Rows("SELECT \"version\", \"kind\" FROM \"spo_migrations\""));
        Assert.Equal((1L, "adopted"), (Convert.ToInt64(row[0], CultureInfo.InvariantCulture), (string)row[1]!));
    }

    [ConformanceFact]
    public void AnExistingTenantCounterTableIsAdoptedWithTheBaselineThenALaterMigrationRunsAndASecondRunChangesNothing()
    {
        // D-175: the first release has a sequential number, so CreateOrCheck made the counter table in the tenant shape.
        using (var connection = OpenConnection())
            connection.EnsureSchema(Tenant().UseSchemaMode(SpoSchemaMode.CreateOrCheck).Build(NewProvider()).Schema, SpoSchemaMode.CreateOrCheck);
        var exported = Tenant().Build(NewProvider()).ExportSchemaSnapshot();
        SpoModelBuilder Later() => Tenant().AddModule<TenantLabelModule>();
        var second = Scaffold(Later(), exported, 2);
        SpoModel Release() => Later().UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([Registration(second, 2)])
            .UseBaseline(new SpoBaselineRegistration("app", 1, "BeforeMigrations", exported)).Build(NewProvider());

        Db.ApplyMigrations(Release());

        IReadOnlyList<(string, long, string)> HistoryRows() =>
            [.. Db.Rows("SELECT \"stream\", \"version\", \"kind\" FROM \"spo_migrations\" ORDER BY \"stream\", \"version\"")
                .Select(static r => ((string)r[0]!, Convert.ToInt64(r[1], CultureInfo.InvariantCulture), (string)r[2]!))];
        Assert.Equal([("app", 1L, "adopted"), ("app", 2L, "migration"), ("frankenspo", 1L, "adopted")], HistoryRows());
        Assert.Contains("TnLabel", Db.TableNames());
        var before = HistoryRows();
        Db.ApplyMigrations(Release());
        Assert.Equal(before, HistoryRows());
    }

    [ConformanceFact]
    public void AModuleStreamWithRawSqlOrABaselineIsRefusedInTenantMode()
    {
        var sql = Tenant().UseMigrations([new SpoMigrationRegistration(ModuleStream, 1, "Data", new Ops(m => m.Sql(NewProvider().Name, "SELECT 1")), null, false)]);
        Assert.Equal(SpoModelException.TenantModeWithMigrations, Assert.Throws<SpoModelException>(() => sql.Build(NewProvider())).Code);

        // The application's own stream keeps its raw SQL: it writes the tenant shape itself.
        var app = Tenant().UseMigrations([new SpoMigrationRegistration("app", 1, "Data", new Ops(m => m.Sql(NewProvider().Name, "SELECT 1")), null, false)]);
        _ = app.Build(NewProvider());
    }
}
