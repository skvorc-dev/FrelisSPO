using System.Data.Common;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Generators;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Generators;
using Frelis.SPO.Tooling;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.Data.Sqlite;
using Npgsql;
using Xunit;

namespace Frelis.SPO.Tests.Tooling;

public sealed class ScaffolderTests
{
    private const string Registry = """
        {"version":1,"records":[
        {"kind":"entity","id":"019615a0-0000-7000-8000-000000000001","class":"Scaffolded.Class","assembly":"ScaffoldedFixture","status":"active","created":null},
        {"kind":"entity","id":"019615a0-0000-7000-8000-000000000002","class":"Scaffolded.SaleOrder","assembly":"ScaffoldedFixture","status":"active","created":null}
        ]}
        """;

    [Fact]
    public async Task SQLiteKeywordTableAndSnakeCaseColumnsGenerateAValidModel()
    {
        var connectionString = $"Data Source=spo_scaffold_{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False";
        await using var database = new SqliteConnection(connectionString);
        await database.OpenAsync();
        await ExecuteAsync(database, Fixture("scaffold.sqlite.sql"));
        var catalog = await new SpoSqliteCatalogReader().ReadAsync(database);

        var result = SpoScaffolder.Generate(catalog, Options(Registry));
        Assert.Empty(result.Report.Issues);
        Assert.Contains("Table = \"class\"", result.Files["Class.cs"], StringComparison.Ordinal);
        Assert.Contains("[SpoColumn(\"display_name\")]", result.Files["Class.cs"], StringComparison.Ordinal);
        Assert.Contains("public string DisplayName", result.Files["Class.cs"], StringComparison.Ordinal);
        Assert.Contains("public partial Class CustomerId", result.Files["SaleOrder.cs"], StringComparison.Ordinal);
        Assert.Contains("SpoCollection<SaleOrder>", result.Files["Class.cs"], StringComparison.Ordinal);
        Verify("scaffold.sqlite.cs.txt", result);

        var builder = Compile(result).UseSchemaMode(SpoSchemaMode.CheckOnly);
        using var factory = SpoDataLayers.Create(layers => layers.Default(builder.Define(), new SqliteProvider(), connectionString));
        factory.Activate();
    }

    [Fact]
    public void PostgreSqlSourceFromTheFixtureShapeHasDeterministicAttributes()
    {
        var catalog = PostgreSqlFixtureShape();
        var result = SpoScaffolder.Generate(catalog, Options(Registry, defaultSchema: "scaffold_fixture"));
        Assert.Empty(result.Report.Issues);
        Assert.Contains("[SpoPrecision(8, 2)]", result.Files["SaleOrder.cs"], StringComparison.Ordinal);
        Verify("scaffold.postgresql.cs.txt", result);
        _ = Compile(result);
    }

    [ScaffolderPostgreSqlFact]
    public async Task PostgreSqlGeneratedSourceChecksTheRealSchema()
    {
        var configured = Environment.GetEnvironmentVariable("FRANKENSPO_PG")
            ?? throw new InvalidOperationException("Set FRANKENSPO_PG for the required tooling gate.");
        var schema = "spo_scaffold_" + Guid.NewGuid().ToString("N")[..16];
        var settings = new NpgsqlConnectionStringBuilder(configured) { SearchPath = schema, Pooling = false };
        await using var database = new NpgsqlConnection(settings.ConnectionString);
        await database.OpenAsync();
        try
        {
            await ExecuteAsync(database, Fixture("scaffold.postgresql.sql").Replace("{{schema}}", schema, StringComparison.Ordinal));
            var catalog = await new SpoPostgreSqlCatalogReader().ReadAsync(database, new SpoCatalogReadOptions { Schema = schema });
            var result = SpoScaffolder.Generate(catalog, Options(Registry, defaultSchema: schema));
            Assert.Empty(result.Report.Issues);
            Verify("scaffold.postgresql.cs.txt", result);
            var builder = Compile(result).UseSchemaMode(SpoSchemaMode.CheckOnly);
            await using var source = NpgsqlDataSource.Create(settings.ConnectionString);
            using var factory = SpoDataLayers.Create(layers => layers.Default(builder.Define(), new PostgreSqlProvider(source)));
            factory.Activate();
        }
        finally
        {
            await ExecuteAsync(database, $"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE");
        }
    }

    [Fact]
    public void RegistryKeepsEveryEntityIdAndFieldNumber()
    {
        var catalog = PostgreSqlFixtureShape();
        var first = SpoScaffolder.Generate(catalog, Options(null, defaultSchema: "scaffold_fixture"));
        var regenerated = SpoScaffolder.Generate(catalog, Options(first.RegistryJson, defaultSchema: "scaffold_fixture"));
        Assert.Equal(first.Files.ToArray(), regenerated.Files.ToArray());
        Assert.Equal(first.RegistryJson, regenerated.RegistryJson);
        using var registry = JsonDocument.Parse(first.RegistryJson);
        var entities = registry.RootElement.GetProperty("records").EnumerateArray()
            .Where(record => record.GetProperty("kind").GetString() == "entity").ToArray();
        Assert.Equal(2, entities.Length);
        Assert.All(entities, record => Assert.Equal(7, record.GetProperty("id").GetGuid().Version));
        _ = Compile(regenerated);
    }

    [Fact]
    public async Task ReportsRefusedIdentifiersAndUnsupportedKeysAndHonorsBothPolicies()
    {
        await using var database = new SqliteConnection("Data Source=:memory:");
        await database.OpenAsync();
        await ExecuteAsync(database, """
            CREATE TABLE "bad-table" (id INTEGER PRIMARY KEY);
            CREATE TABLE no_primary (value TEXT);
            CREATE TABLE composite (a INTEGER NOT NULL, b INTEGER NOT NULL, PRIMARY KEY (a,b));
            CREATE TABLE valid (
                id INTEGER PRIMARY KEY,
                class TEXT,
                "bad name" TEXT,
                location POINT,
                a INTEGER,
                b INTEGER,
                FOREIGN KEY (a,b) REFERENCES composite(a,b)
            );
            """);
        var catalog = await new SpoSqliteCatalogReader().ReadAsync(database);
        var strict = SpoScaffolder.Generate(catalog);
        Assert.Single(strict.Files);
        Assert.Contains(strict.Report.Issues, issue => issue.Table == "bad-table" && issue.Reason.Contains("identifier", StringComparison.Ordinal));
        Assert.Contains(strict.Report.Issues, issue => issue.Table == "no_primary" && issue.Reason.Contains("no primary key", StringComparison.Ordinal));
        Assert.Contains(strict.Report.Issues, issue => issue.Table == "composite" && issue.Reason.Contains("composite primary key", StringComparison.Ordinal));
        Assert.Contains(strict.Report.Issues, issue => issue.Column == "bad name" && issue.Reason.Contains("identifier", StringComparison.Ordinal));
        Assert.Contains(strict.Report.Issues, issue => issue.Column == "location" && issue.Reason.Contains("POINT", StringComparison.Ordinal));
        Assert.Contains(strict.Report.Issues, issue => issue.Column == "a" && issue.Reason.Contains("composite foreign key", StringComparison.Ordinal));

        var omit = SpoScaffolder.Generate(catalog, new SpoEntityScaffoldOptions
        {
            AssemblyName = "ScaffoldedFixture", UnmappedColumns = SpoScaffoldUnmappedColumnBehavior.OmitColumn,
        });
        Assert.Equal(2, omit.Files.Count);
        Assert.Contains("public string? Class", omit.Files["Valid.cs"], StringComparison.Ordinal);
        Assert.Contains("// not mapped: bad name.", omit.Files["Valid.cs"], StringComparison.Ordinal);
        Assert.Contains("// not mapped: location.", omit.Files["Valid.cs"], StringComparison.Ordinal);
        Assert.Contains("// not mapped: a.", omit.Files["Valid.cs"], StringComparison.Ordinal);
        _ = Compile(omit);
    }

    [Fact]
    public void APrimaryKeyMappedAsASystemColumnReportsTheConflictingColumn()
    {
        var table = new SpoCatalogTable("main", "record", "record",
            [Column("CreatedAt", SpoStorageType.Int64), Column("ModifiedAt", SpoStorageType.Int64),
             Column("CreatedBy", SpoStorageType.String), Column("ModifiedBy", SpoStorageType.String)],
            ["CreatedAt"], [], []);
        var error = Assert.Throws<SpoModelException>(() => SpoScaffolder.Generate(new SpoCatalogModel([table], []), Options(null)));
        Assert.Equal(SpoModelException.ScaffoldRefused, error.Code);
        Assert.Contains("CreatedAt", error.Message, StringComparison.Ordinal);
        Assert.Contains("primary key", error.Message, StringComparison.Ordinal);

        static SpoCatalogColumn Column(string name, SpoStorageType storageType) =>
            new(name, "column", storageType, false, null, null, null, null, SpoCatalogKeyGeneration.None, false);
    }

    [Fact]
    public void DuplicateSystemMappingsReportBothProperties()
    {
        var options = new SpoEntityScaffoldOptions { SystemColumns = new SpoScaffoldSystemColumns { ModifiedAt = "CreatedAt" } };
        var error = Assert.Throws<SpoModelException>(() => SpoScaffolder.Generate(new SpoCatalogModel([], []), options));
        Assert.Equal(SpoModelException.ScaffoldRefused, error.Code);
        Assert.Contains("CreatedAt", error.Message, StringComparison.Ordinal);
        Assert.Contains("ModifiedAt", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateActiveRegistryFieldsReportTheirOwnerAndName()
    {
        var catalog = CollisionCatalog(("main", "item_log"));
        var initial = SpoScaffolder.Generate(catalog, Options(null));
        var registry = JsonNode.Parse(initial.RegistryJson)!.AsObject();
        var records = registry["records"]!.AsArray();
        var existing = Assert.Single(records, item => item!["kind"]!.GetValue<string>() == "field")!;
        var duplicate = existing.DeepClone();
        duplicate["number"] = existing["number"]!.GetValue<int>() + 1;
        records.Add(duplicate);

        var error = Assert.Throws<SpoModelException>(() => SpoScaffolder.Generate(catalog, Options(registry.ToJsonString())));
        Assert.Equal(SpoModelException.ScaffoldRefused, error.Code);
        Assert.Contains("Scaffolded.ItemLog", error.Message, StringComparison.Ordinal);
        Assert.Contains("Payload", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FullObjectUsesTheConfiguredLegacyColumns()
    {
        var connectionString = $"Data Source=spo_legacy_scaffold_{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False";
        await using var database = new SqliteConnection(connectionString);
        await database.OpenAsync();
        await ExecuteAsync(database, """
            CREATE TABLE legacy_entry (
                id INTEGER PRIMARY KEY,
                created_time INTEGER,
                changed_time INTEGER,
                added_by TEXT,
                changed_by TEXT,
                gc_marker INTEGER,
                lock_counter INTEGER,
                memo TEXT
            );
            """);
        var catalog = await new SpoSqliteCatalogReader().ReadAsync(database);
        var result = SpoScaffolder.Generate(catalog, new SpoEntityScaffoldOptions
        {
            AssemblyName = "ScaffoldedFixture",
            SystemColumns = new SpoScaffoldSystemColumns
            {
                CreatedAt = "created_time", ModifiedAt = "changed_time", CreatedBy = "added_by", ModifiedBy = "changed_by",
                LegacyDeleteMarker = "gc_marker", LegacyLockCounter = "lock_counter",
            },
        });
        Assert.Empty(result.Report.Issues);
        var file = result.Files["LegacyEntry.cs"];
        Assert.Contains("SPOObject<long>", file, StringComparison.Ordinal);
        Assert.Contains("[SpoLegacyColumns(SoftDeleteMarker = \"gc_marker\", LockCounter = \"lock_counter\")]", file, StringComparison.Ordinal);
        var builder = Compile(result).UseSchemaMode(SpoSchemaMode.CheckOnly);
        using var factory = SpoDataLayers.Create(layers => layers.Default(builder.Define(), new SqliteProvider(), connectionString));
        factory.Activate();
    }

    [Fact]
    public void ANewTableThatSortsFirstKeepsTheExistingClassIdAndFields()
    {
        var first = SpoScaffolder.Generate(CollisionCatalog(("main", "item_log")), Options(null));
        var both = SpoScaffolder.Generate(CollisionCatalog(("main", "item_log"), ("main", "ItemLog")), Options(first.RegistryJson));

        Assert.Equal(first.Files["ItemLog.cs"], both.Files["ItemLog.cs"]);
        Assert.Contains("Table = \"ItemLog\"", both.Files["ItemLog2.cs"], StringComparison.Ordinal);
        using var records = JsonDocument.Parse(both.RegistryJson);
        AssertTableBinding(records, "main", "item_log", "Scaffolded.ItemLog");
        AssertTableBinding(records, "main", "ItemLog", "Scaffolded.ItemLog2");
        var again = SpoScaffolder.Generate(CollisionCatalog(("main", "item_log"), ("main", "ItemLog")), Options(both.RegistryJson));
        Assert.Equal(both.RegistryJson, again.RegistryJson);
        Assert.Equal(both.Files.ToArray(), again.Files.ToArray());
        _ = Compile(again);
    }

    [Fact]
    public void DifferentPhysicalSchemasKeepDistinctTableBindings()
    {
        var first = SpoScaffolder.Generate(CollisionCatalog(("sales", "item")), Options(null, defaultSchema: null));
        var both = SpoScaffolder.Generate(CollisionCatalog(("catalog", "item"), ("sales", "item")), Options(first.RegistryJson, defaultSchema: null));

        Assert.Equal(first.Files["Item.cs"], both.Files["Item.cs"]);
        Assert.Contains("Schema = \"catalog\"", both.Files["Item2.cs"], StringComparison.Ordinal);
        using var records = JsonDocument.Parse(both.RegistryJson);
        AssertTableBinding(records, "sales", "item", "Scaffolded.Item");
        AssertTableBinding(records, "catalog", "item", "Scaffolded.Item2");
        _ = Compile(both);
    }

    [Fact]
    public void ATableOutsideTheRegenSelectionDoesNotLoseItsRegisteredClass()
    {
        var first = SpoScaffolder.Generate(CollisionCatalog(("main", "item_log")), Options(null));
        var newOnly = SpoScaffolder.Generate(CollisionCatalog(("main", "ItemLog")), Options(first.RegistryJson));
        Assert.DoesNotContain("ItemLog.cs", newOnly.Files.Keys);
        Assert.Contains("ItemLog2.cs", newOnly.Files.Keys);
        var restored = SpoScaffolder.Generate(CollisionCatalog(("main", "item_log"), ("main", "ItemLog")), Options(newOnly.RegistryJson));
        Assert.Equal(first.Files["ItemLog.cs"], restored.Files["ItemLog.cs"]);
    }

    [Fact]
    public void UnambiguousLegacyRegistryIsUpgradedButAmbiguousLegacyNamesStillRefuse()
    {
        var first = SpoScaffolder.Generate(CollisionCatalog(("main", "item_log")), Options(null));
        var legacy = LegacyRegistry(first.RegistryJson);
        var same = SpoScaffolder.Generate(CollisionCatalog(("main", "item_log")), Options(legacy));
        Assert.Equal(first.Files["ItemLog.cs"], same.Files["ItemLog.cs"]);
        using var upgraded = JsonDocument.Parse(same.RegistryJson);
        AssertTableBinding(upgraded, "main", "item_log", "Scaffolded.ItemLog");

        var error = Assert.Throws<InvalidOperationException>(() =>
            SpoScaffolder.Generate(CollisionCatalog(("main", "item_log"), ("main", "ItemLog")), Options(legacy)));
        Assert.Contains("cannot tell which table owns", error.Message, StringComparison.Ordinal);

        var complete = SpoScaffolder.Generate(CollisionCatalog(("main", "item_log"), ("main", "ItemLog")), Options(null));
        var again = SpoScaffolder.Generate(CollisionCatalog(("main", "item_log"), ("main", "ItemLog")), Options(LegacyRegistry(complete.RegistryJson)));
        Assert.Equal(complete.Files.ToArray(), again.Files.ToArray());
        Assert.Equal(complete.RegistryJson, again.RegistryJson);
    }

    [Fact]
    public void LegacyClassNamesThatOnlyDifferInCaseAreStillAmbiguous()
    {
        var first = SpoScaffolder.Generate(CollisionCatalog(("main", "item_log")), Options(null));
        var legacy = LegacyRegistry(first.RegistryJson);
        var error = Assert.Throws<InvalidOperationException>(() => SpoScaffolder.Generate(
            CollisionCatalog(("main", "item_log"), ("main", "ITEM_LOG")), Options(legacy)));
        Assert.Contains("cannot tell which table owns", error.Message, StringComparison.Ordinal);
    }

    private static SpoCatalogModel CollisionCatalog(params (string Schema, string Name)[] names) => new(
        [.. names.Select(name => new SpoCatalogTable(name.Schema, name.Name, name.Name,
            [new SpoCatalogColumn("id", "uuid", SpoStorageType.Guid, false, null, null, null, null, SpoCatalogKeyGeneration.None, false),
             new SpoCatalogColumn("payload", "text", SpoStorageType.String, false, null, null, null, null, SpoCatalogKeyGeneration.None, false)],
            ["id"], [], []))], []);

    private static string LegacyRegistry(string text)
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(text)!.AsObject();
        foreach (var record in root["records"]!.AsArray())
        {
            record!.AsObject().Remove("tableSchema");
            record.AsObject().Remove("tableName");
        }
        return root.ToJsonString();
    }

    private static void AssertTableBinding(JsonDocument records, string schema, string table, string className)
    {
        var entry = Assert.Single(records.RootElement.GetProperty("records").EnumerateArray(),
            record => record.GetProperty("kind").GetString() == "entity" && record.GetProperty("class").GetString() == className);
        Assert.Equal(schema, entry.GetProperty("tableSchema").GetString());
        Assert.Equal(table, entry.GetProperty("tableName").GetString());
    }

    private const string AuditColumns = """
        CreatedAt TEXT NOT NULL, ModifiedAt TEXT NOT NULL, CreatedBy TEXT, ModifiedBy TEXT,
        """;

    private static async Task<(SqliteConnection Database, string ConnectionString)> OpenSqliteAsync(string script)
    {
        var connectionString = $"Data Source=spo_review_{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False";
        var database = new SqliteConnection(connectionString);
        await database.OpenAsync();
        await ExecuteAsync(database, script);
        return (database, connectionString);
    }

    [Fact]
    public void ARuntimeTypeNameAsATableNameDoesNotShadowTheGeneratedTypes()
    {
        SpoCatalogColumn Key() => new("id", "uuid", SpoStorageType.Guid, false, null, null, null, null, SpoCatalogKeyGeneration.None, false);
        SpoCatalogColumn Stamp() => new("stamp", "timestamp", SpoStorageType.DateTime, false, null, null, null, null, SpoCatalogKeyGeneration.None, false);
        var catalog = new SpoCatalogModel([
            new SpoCatalogTable("main", "Guid", "Guid", [Key(), Stamp()], ["id"], [], []),
            new SpoCatalogTable("main", "DateTime", "DateTime", [Key(), Stamp()], ["id"], [], []),
            new SpoCatalogTable("main", "SpoEntity", "SpoEntity", [Key()], ["id"], [], []),
        ], []);

        var result = SpoScaffolder.Generate(catalog, new SpoEntityScaffoldOptions { AssemblyName = "ScaffoldedFixture" });

        Assert.Contains("SPOLiteObject<global::System.Guid>", result.Files["Guid.cs"], StringComparison.Ordinal);
        Assert.Contains("public global::System.DateTime Stamp", result.Files["DateTime.cs"], StringComparison.Ordinal);
        _ = Compile(result);
    }

    [Theory]
    [InlineData("Entities")]
    [InlineData("Configure")]
    public void AModuleNameThatCollidesWithAGeneratedMemberIsRefused(string moduleName)
    {
        Assert.Throws<ArgumentException>(() => SpoScaffolder.Generate(new SpoCatalogModel([], []), new SpoEntityScaffoldOptions { ModuleName = moduleName }));
    }

    [Fact]
    public async Task AnAuditTableWithOffsetNamedColumnsKeepsThemMappedWithoutHidingBaseMembers()
    {
        var (database, connectionString) = await OpenSqliteAsync($"""
            CREATE TABLE audit_note (id INTEGER PRIMARY KEY, {AuditColumns} CreatedAtOffset TEXT, ModifiedAtOffset TEXT, DeletedAtOffset TEXT);
            """);
        await using (database)
        {
            var catalog = await new SpoSqliteCatalogReader().ReadAsync(database);
            var result = SpoScaffolder.Generate(catalog, Options(null));

            var file = result.Files["AuditNote.cs"];
            Assert.Contains("SPOObject<long>", file, StringComparison.Ordinal);
            Assert.DoesNotContain("public string? CreatedAtOffset\n", file, StringComparison.Ordinal);
            Assert.Contains("CreatedAtOffset2", file, StringComparison.Ordinal);
            Assert.Contains("DeletedAtOffset2", file, StringComparison.Ordinal);
            _ = Compile(result);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReservedBusinessColumnsKeepTheirPhysicalMapping(bool hasAuditColumns)
    {
        var systemColumns = hasAuditColumns
            ? "CreatedAt INTEGER NOT NULL, ModifiedAt INTEGER NOT NULL, CreatedBy TEXT, ModifiedBy TEXT, row_version INTEGER NOT NULL,"
            : "";
        var extraNames = hasAuditColumns ? ", CreatedAt, ModifiedAt, row_version" : "";
        var extraValues = hasAuditColumns ? ", 639028224000000000, 639028224000000000, 3" : "";
        var (database, connectionString) = await OpenSqliteAsync($"""
            CREATE TABLE business_record (id INTEGER PRIMARY KEY, {systemColumns} Version INTEGER NOT NULL, ObjectSpace TEXT NOT NULL);
            INSERT INTO business_record (id, Version, ObjectSpace{extraNames}) VALUES (1, 7, 'legacy'{extraValues});
            """);
        await using (database)
        {
            var catalog = await new SpoSqliteCatalogReader().ReadAsync(database);
            var result = SpoScaffolder.Generate(catalog, new SpoEntityScaffoldOptions
            {
                AssemblyName = "ScaffoldedFixture",
                SystemColumns = hasAuditColumns ? new SpoScaffoldSystemColumns { Version = "row_version" } : new(),
            });

            Assert.Empty(result.Report.Issues);
            var file = result.Files["BusinessRecord.cs"];
            Assert.Contains("[SpoColumn(\"Version\")]", file, StringComparison.Ordinal);
            Assert.Contains("Version2", file, StringComparison.Ordinal);
            Assert.Contains("[SpoColumn(\"ObjectSpace\")]", file, StringComparison.Ordinal);
            Assert.Contains("ObjectSpace2", file, StringComparison.Ordinal);
            if (hasAuditColumns)
                Assert.Contains("VersionColumn = \"row_version\"", file, StringComparison.Ordinal);

            var model = Compile(result).UseSchemaMode(SpoSchemaMode.CheckOnly).Build(new SqliteProvider());
            var metadata = Assert.Single(model.Entities, entity => entity.TableName == "business_record");
            var entityType = metadata.CreateInstance!().GetType();
            using var space = model.OpenObjectSpace(connectionString);
            var row = await space.GetObjectByKeyAsync(entityType, 1L);
            Assert.NotNull(row);
            var version = entityType.GetProperty("Version2")!;
            Assert.Equal(7L, version.GetValue(row));
            Assert.Equal("legacy", entityType.GetProperty("ObjectSpace2")!.GetValue(row));
            version.SetValue(row, 8L);
            await space.CommitChangesAsync();

            await using var verify = database.CreateCommand();
            verify.CommandText = "SELECT Version FROM business_record WHERE id = 1";
            Assert.Equal(8L, await verify.ExecuteScalarAsync());
            if (hasAuditColumns)
            {
                verify.CommandText = "SELECT row_version FROM business_record WHERE id = 1";
                Assert.Equal(4L, await verify.ExecuteScalarAsync());
            }
        }
    }

    [Fact]
    public async Task NullableAuditTimesWithoutALegacyMappingAreNotScaffoldedAsAuditColumns()
    {
        var (database, _) = await OpenSqliteAsync("""
            CREATE TABLE audit_note (id INTEGER PRIMARY KEY, CreatedAt TEXT, ModifiedAt TEXT, CreatedBy TEXT, ModifiedBy TEXT);
            """);
        await using (database)
        {
            var result = SpoScaffolder.Generate(await new SpoSqliteCatalogReader().ReadAsync(database), Options(null));

            var file = result.Files["AuditNote.cs"];
            Assert.Contains("SPOLiteObject<long>", file, StringComparison.Ordinal);
            Assert.DoesNotContain("SPOObject<", file, StringComparison.Ordinal);
            _ = Compile(result);
        }
    }

    [Theory]
    [InlineData("\"IsDeleted\" = 0", true)]
    [InlineData("\"IsDeleted\" = FaLsE", true)]
    [InlineData("nOt \"IsDeleted\"", true)]
    [InlineData("isDeleted = 0", true)]
    [InlineData("\"isDeleted\" = 0", false)]
    [InlineData("\"isDeleted\" = FaLsE", false)]
    [InlineData("nOt \"isDeleted\"", false)]
    public async Task QuotedSoftDeletePredicatesRequireTheExactColumnName(string predicate, bool matches)
    {
        var (database, _) = await OpenSqliteAsync($"""
            CREATE TABLE audit_note (id INTEGER PRIMARY KEY, {AuditColumns} IsDeleted INTEGER NOT NULL, DeletedAt TEXT, DeletedBy TEXT,
                Version INTEGER NOT NULL, title TEXT NOT NULL);
            CREATE UNIQUE INDEX ux_audit_note_title ON audit_note (title) WHERE {predicate};
            """);
        await using (database)
        {
            var result = SpoScaffolder.Generate(await new SpoSqliteCatalogReader().ReadAsync(database), Options(null));
            var source = result.Files["AuditNote.cs"];
            if (matches)
            {
                Assert.Empty(result.Report.Issues);
                Assert.Contains("SpoIndexCondition.NotDeleted", source, StringComparison.Ordinal);
            }
            else
            {
                Assert.Single(result.Report.Issues);
                Assert.DoesNotContain("SpoIndexCondition.NotDeleted", source, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task QuotedPredicateForADistinctCaseSensitiveColumnIsNotASoftDeleteIndex()
    {
        var (database, _) = await OpenSqliteAsync($"""
            CREATE TABLE audit_note (id INTEGER PRIMARY KEY, {AuditColumns} IsDeleted INTEGER NOT NULL, DeletedAt TEXT, DeletedBy TEXT,
                Version INTEGER NOT NULL, title TEXT NOT NULL);
            """);
        await using (database)
        {
            var table = Assert.Single((await new SpoSqliteCatalogReader().ReadAsync(database)).Tables);
            // A case-sensitive catalog (such as PostgreSQL) can contain both quoted column names.
            var distinctFlag = new SpoCatalogColumn("isDeleted", "boolean", SpoStorageType.Boolean, false,
                null, null, null, null, SpoCatalogKeyGeneration.None, false);
            var caseSensitive = new SpoCatalogTable("scaffold_fixture", table.Name, table.UnprefixedName,
                [.. table.Columns, distinctFlag], table.PrimaryKey, table.ForeignKeys,
                [new SpoCatalogIndex("ux_audit_note_title", true, [new SpoCatalogIndexColumn("title", false, false)], "\"isDeleted\" = false")]);
            var result = SpoScaffolder.Generate(new SpoCatalogModel([caseSensitive], []), Options(null, defaultSchema: "scaffold_fixture"));

            var source = result.Files["AuditNote.cs"];
            Assert.Contains("SpoColumn(\"isDeleted\")", source, StringComparison.Ordinal);
            Assert.Single(result.Report.Issues);
            Assert.DoesNotContain("SpoIndexCondition.NotDeleted", source, StringComparison.Ordinal);
        }
    }

    private static SpoEntityScaffoldOptions Options(string? registry, string? defaultSchema = "main") => new()
    {
        AssemblyName = "ScaffoldedFixture",
        ExistingRegistryJson = registry,
        DefaultSchema = defaultSchema,
        IncludeInverseCollections = true,
    };

    private static SpoModelBuilder Compile(SpoEntityScaffoldResult result)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Latest);
        var trees = result.Files.Select(file => CSharpSyntaxTree.ParseText(file.Value, parse, file.Key));
        var compilation = GeneratorHarness.CreateCompilation("ScaffoldedFixture",
            [MetadataReference.CreateFromFile(typeof(SpoModelBuilder).Assembly.Location)], trees);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new SpoMetadataGenerator());
        driver = driver.AddAdditionalTexts([new InMemoryAdditionalText("spo-ids.json", result.RegistryJson)])
            .WithUpdatedAnalyzerConfigOptions(new TestAnalyzerOptions(new Dictionary<string, string> { ["build_property.SpoIdRegistry"] = "Enforce" }));
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        var effective = CompilationWithAnalyzers.GetEffectiveDiagnostics(diagnostics, output);
        Assert.DoesNotContain(effective, diagnostic => !diagnostic.IsSuppressed
            && diagnostic.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
        using var stream = new MemoryStream();
        var emit = output.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var module = Assembly.Load(stream.ToArray()).GetType("Scaffolded.ScaffoldModule", throwOnError: true);
        var configure = module?.GetMethod("Configure", BindingFlags.Public | BindingFlags.Static);
        return Assert.IsType<SpoModelBuilder>(configure?.Invoke(null, [new SpoModelBuilder()]));
    }

    private static SpoCatalogModel PostgreSqlFixtureShape()
    {
        const string schema = "scaffold_fixture";
        SpoCatalogColumn Key() => new("id", "bigint", SpoStorageType.Int64, false, null, null, null, null, SpoCatalogKeyGeneration.Identity, false);
        SpoCatalogColumn Column(string name, string native, SpoStorageType type, int? length = null, int? precision = null, int? scale = null) =>
            new(name, native, type, false, length, precision, scale, null, SpoCatalogKeyGeneration.None, false);

        return new SpoCatalogModel([
            new SpoCatalogTable(schema, "class", "class", [Key(), Column("display_name", "character varying(60)", SpoStorageType.String, length: 60)],
                ["id"], [], [new SpoCatalogIndex("ux_class_name", true, [new SpoCatalogIndexColumn("display_name", false, false)], null)]),
            new SpoCatalogTable(schema, "sale_order", "sale_order", [
                Key(), Column("customer_id", "bigint", SpoStorageType.Int64), Column("item_count", "bigint", SpoStorageType.Int64),
                Column("gross_value", "numeric(8,2)", SpoStorageType.Decimal, precision: 8, scale: 2),
            ], ["id"], [new SpoCatalogForeignKey(null, ["customer_id"], schema, "class", ["id"], "NO ACTION", "NO ACTION")],
                [new SpoCatalogIndex("ix_sale_order_customer", false, [new SpoCatalogIndexColumn("customer_id", false, false)], null)]),
        ], []);
    }

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static void Verify(string name, SpoEntityScaffoldResult result, [CallerFilePath] string source = "")
    {
        var text = string.Join("\n", result.Files.Select(file => $"// {file.Key}\n{file.Value}"));
        if (Environment.GetEnvironmentVariable("SPO_UPDATE_GOLDEN") == "1")
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(source)!, "Fixtures", name), text);
        else
            Assert.Equal(Fixture(name).Replace("\r\n", "\n", StringComparison.Ordinal), text);
    }

    private static async Task ExecuteAsync(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private sealed class ScaffolderPostgreSqlFactAttribute : FactAttribute
    {
        public ScaffolderPostgreSqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FRANKENSPO_PG"))
                && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FRANKENSPO_PG_REQUIRED")))
                Skip = "PostgreSQL model verification runs on the provider gate.";
        }
    }
}
