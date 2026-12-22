using System.Data.Common;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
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
        var catalog = await new SqliteCatalogReader().ReadAsync(database);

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
            var catalog = await new PostgreSqlCatalogReader().ReadAsync(database, new CatalogReadOptions { Schema = schema });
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
        var catalog = await new SqliteCatalogReader().ReadAsync(database);
        var strict = SpoScaffolder.Generate(catalog);
        Assert.Single(strict.Files);
        Assert.Contains(strict.Report.Issues, issue => issue.Table == "bad-table" && issue.Reason.Contains("identifier", StringComparison.Ordinal));
        Assert.Contains(strict.Report.Issues, issue => issue.Table == "no_primary" && issue.Reason.Contains("no primary key", StringComparison.Ordinal));
        Assert.Contains(strict.Report.Issues, issue => issue.Table == "composite" && issue.Reason.Contains("composite primary key", StringComparison.Ordinal));
        Assert.Contains(strict.Report.Issues, issue => issue.Column == "bad name" && issue.Reason.Contains("identifier", StringComparison.Ordinal));
        Assert.Contains(strict.Report.Issues, issue => issue.Column == "location" && issue.Reason.Contains("POINT", StringComparison.Ordinal));
        Assert.Contains(strict.Report.Issues, issue => issue.Column == "a" && issue.Reason.Contains("composite foreign key", StringComparison.Ordinal));

        var omit = SpoScaffolder.Generate(catalog, new ScaffoldOptions
        {
            AssemblyName = "ScaffoldedFixture", UnmappedColumns = ScaffoldUnmappedColumnBehavior.OmitColumn,
        });
        Assert.Equal(2, omit.Files.Count);
        Assert.Contains("public string? Class", omit.Files["Valid.cs"], StringComparison.Ordinal);
        Assert.Contains("// not mapped: bad name.", omit.Files["Valid.cs"], StringComparison.Ordinal);
        Assert.Contains("// not mapped: location.", omit.Files["Valid.cs"], StringComparison.Ordinal);
        Assert.Contains("// not mapped: a.", omit.Files["Valid.cs"], StringComparison.Ordinal);
        _ = Compile(omit);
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
        var catalog = await new SqliteCatalogReader().ReadAsync(database);
        var result = SpoScaffolder.Generate(catalog, new ScaffoldOptions
        {
            AssemblyName = "ScaffoldedFixture",
            SystemColumns = new ScaffoldSystemColumns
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

    private static CatalogModel CollisionCatalog(params (string Schema, string Name)[] names) => new(
        [.. names.Select(name => new CatalogTable(name.Schema, name.Name, name.Name,
            [new CatalogColumn("id", "uuid", SpoStorageType.Guid, false, null, null, null, null, CatalogKeyGeneration.None, false),
             new CatalogColumn("payload", "text", SpoStorageType.String, false, null, null, null, null, CatalogKeyGeneration.None, false)],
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
        CatalogColumn Key() => new("id", "uuid", SpoStorageType.Guid, false, null, null, null, null, CatalogKeyGeneration.None, false);
        CatalogColumn Stamp() => new("stamp", "timestamp", SpoStorageType.DateTime, false, null, null, null, null, CatalogKeyGeneration.None, false);
        var catalog = new CatalogModel([
            new CatalogTable("main", "Guid", "Guid", [Key(), Stamp()], ["id"], [], []),
            new CatalogTable("main", "DateTime", "DateTime", [Key(), Stamp()], ["id"], [], []),
            new CatalogTable("main", "SpoEntity", "SpoEntity", [Key()], ["id"], [], []),
        ], []);

        var result = SpoScaffolder.Generate(catalog, new ScaffoldOptions { AssemblyName = "ScaffoldedFixture" });

        Assert.Contains("SPOLiteObject<global::System.Guid>", result.Files["Guid.cs"], StringComparison.Ordinal);
        Assert.Contains("public global::System.DateTime Stamp", result.Files["DateTime.cs"], StringComparison.Ordinal);
        _ = Compile(result);
    }

    [Theory]
    [InlineData("Entities")]
    [InlineData("Configure")]
    public void AModuleNameThatCollidesWithAGeneratedMemberIsRefused(string moduleName)
    {
        Assert.Throws<ArgumentException>(() => SpoScaffolder.Generate(new CatalogModel([], []), new ScaffoldOptions { ModuleName = moduleName }));
    }

    [Fact]
    public async Task AnAuditTableWithOffsetNamedColumnsKeepsThemMappedWithoutHidingBaseMembers()
    {
        var (database, connectionString) = await OpenSqliteAsync($"""
            CREATE TABLE audit_note (id INTEGER PRIMARY KEY, {AuditColumns} CreatedAtOffset TEXT, ModifiedAtOffset TEXT, DeletedAtOffset TEXT);
            """);
        await using (database)
        {
            var catalog = await new SqliteCatalogReader().ReadAsync(database);
            var result = SpoScaffolder.Generate(catalog, Options(null));

            var file = result.Files["AuditNote.cs"];
            Assert.Contains("SPOObject<long>", file, StringComparison.Ordinal);
            Assert.DoesNotContain("public string? CreatedAtOffset\n", file, StringComparison.Ordinal);
            Assert.Contains("CreatedAtOffset2", file, StringComparison.Ordinal);
            Assert.Contains("DeletedAtOffset2", file, StringComparison.Ordinal);
            _ = Compile(result);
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
            var result = SpoScaffolder.Generate(await new SqliteCatalogReader().ReadAsync(database), Options(null));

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
            var result = SpoScaffolder.Generate(await new SqliteCatalogReader().ReadAsync(database), Options(null));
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
            var table = Assert.Single((await new SqliteCatalogReader().ReadAsync(database)).Tables);
            // A case-sensitive catalog (such as PostgreSQL) can contain both quoted column names.
            var distinctFlag = new CatalogColumn("isDeleted", "boolean", SpoStorageType.Boolean, false,
                null, null, null, null, CatalogKeyGeneration.None, false);
            var caseSensitive = new CatalogTable("scaffold_fixture", table.Name, table.UnprefixedName,
                [.. table.Columns, distinctFlag], table.PrimaryKey, table.ForeignKeys,
                [new CatalogIndex("ux_audit_note_title", true, [new CatalogIndexColumn("title", false, false)], "\"isDeleted\" = false")]);
            var result = SpoScaffolder.Generate(new CatalogModel([caseSensitive], []), Options(null, defaultSchema: "scaffold_fixture"));

            var source = result.Files["AuditNote.cs"];
            Assert.Contains("SpoColumn(\"isDeleted\")", source, StringComparison.Ordinal);
            Assert.Single(result.Report.Issues);
            Assert.DoesNotContain("SpoIndexCondition.NotDeleted", source, StringComparison.Ordinal);
        }
    }

    private static ScaffoldOptions Options(string? registry, string? defaultSchema = "main") => new()
    {
        AssemblyName = "ScaffoldedFixture",
        ExistingRegistryJson = registry,
        DefaultSchema = defaultSchema,
        IncludeInverseCollections = true,
    };

    private static SpoModelBuilder Compile(ScaffoldResult result)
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

    private static CatalogModel PostgreSqlFixtureShape()
    {
        const string schema = "scaffold_fixture";
        CatalogColumn Key() => new("id", "bigint", SpoStorageType.Int64, false, null, null, null, null, CatalogKeyGeneration.Identity, false);
        CatalogColumn Column(string name, string native, SpoStorageType type, int? length = null, int? precision = null, int? scale = null) =>
            new(name, native, type, false, length, precision, scale, null, CatalogKeyGeneration.None, false);

        return new CatalogModel([
            new CatalogTable(schema, "class", "class", [Key(), Column("display_name", "character varying(60)", SpoStorageType.String, length: 60)],
                ["id"], [], [new CatalogIndex("ux_class_name", true, [new CatalogIndexColumn("display_name", false, false)], null)]),
            new CatalogTable(schema, "sale_order", "sale_order", [
                Key(), Column("customer_id", "bigint", SpoStorageType.Int64), Column("item_count", "bigint", SpoStorageType.Int64),
                Column("gross_value", "numeric(8,2)", SpoStorageType.Decimal, precision: 8, scale: 2),
            ], ["id"], [new CatalogForeignKey(null, ["customer_id"], schema, "class", ["id"], "NO ACTION", "NO ACTION")],
                [new CatalogIndex("ix_sale_order_customer", false, [new CatalogIndexColumn("customer_id", false, false)], null)]),
        ], []);
    }

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static void Verify(string name, ScaffoldResult result, [CallerFilePath] string source = "")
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
