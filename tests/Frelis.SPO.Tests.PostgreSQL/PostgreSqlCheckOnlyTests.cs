using Npgsql;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class PostgreSqlCheckOnlyTests(PostgreSqlFixture fixture) : ConformanceTests(fixture), IClassFixture<PostgreSqlFixture>
{
    private const string BaseColumns =
        "\"Id\" BLOB NOT NULL, \"CreatedAt\" TICKS NOT NULL, \"ModifiedAt\" TICKS NOT NULL, " +
        "\"IsDeleted\" BOOL NOT NULL, \"DeletedAt\" TICKS, \"Version\" INTEGER NOT NULL, \"CreatedBy\" TEXT250, \"ModifiedBy\" TEXT250, \"DeletedBy\" TEXT250";

    private const string KeyClause = ", PRIMARY KEY (\"Id\")";

    private static string TableDdl(string name = "Shipment", string columns = "\"Code\" TEXT NOT NULL, \"Weight\" INT32", string key = KeyClause) =>
        $"CREATE TABLE \"{name}\" ({BaseColumns}, {columns}{key})";

    private ISpoObjectSpace OpenCheckOnly(string? prefix = null)
    {
        var builder = new SpoModelBuilder()
            .AddModule<ShipmentModule>()
            .UseSchemaMode(SpoSchemaMode.CheckOnly);
        if (prefix is not null)
            builder.UseTablePrefix(prefix);
        return builder.Build(NewProvider()).OpenObjectSpace();
    }

    private string CatalogFingerprint() => string.Join("\n",
        Db.Rows(
            "SELECT 'class|' || c.relname || '|' || c.relkind::text || '|' || COALESCE(a.attname, '') || '|' || " +
            "COALESCE(a.atttypid::text, '') || '|' || COALESCE(a.attnotnull::text, '') || '|' || " +
            "COALESCE(con.conname, '') || '|' || COALESCE(con.contype::text, '') || '|' || COALESCE(trg.tgname, '') " +
            "FROM pg_class c " +
            "LEFT JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped " +
            "LEFT JOIN pg_constraint con ON con.conrelid = c.oid " +
            "LEFT JOIN pg_trigger trg ON trg.tgrelid = c.oid AND NOT trg.tgisinternal " +
            "WHERE c.relnamespace = (SELECT oid FROM pg_namespace WHERE nspname = current_schema()) " +
            "ORDER BY c.relname COLLATE \"C\", a.attname COLLATE \"C\", con.conname COLLATE \"C\", trg.tgname COLLATE \"C\""
        ).Select(r => (string)r[0]!));

    [ConformanceFact]
    public void ToleratesTriggersFunctionsCheckConstraintsExtraIndexesAndCollations()
    {
        // Table created with application-owned collation ("POSIX")
        Db.Execute(Db.Ddl(TableDdl(columns: "\"Code\" TEXT COLLATE \"POSIX\" NOT NULL, \"Weight\" INT32")));

        // Application CHECK constraint
        Db.Execute("ALTER TABLE \"Shipment\" ADD CONSTRAINT ck_weight CHECK (\"Weight\" IS NULL OR \"Weight\" >= 0)");

        // Application function in current schema
        Db.Execute("CREATE OR REPLACE FUNCTION app_calc(val integer) RETURNS integer AS $$ SELECT val * 2; $$ LANGUAGE sql");

        // Application trigger and trigger function
        Db.Execute(
            "CREATE OR REPLACE FUNCTION shipment_touch() RETURNS trigger AS $$ " +
            "BEGIN " +
            "    RETURN NEW; " +
            "END; " +
            "$$ LANGUAGE plpgsql");
        Db.Execute(
            "CREATE TRIGGER trg_shipment BEFORE INSERT OR UPDATE ON \"Shipment\" " +
            "FOR EACH ROW EXECUTE FUNCTION shipment_touch()");

        // Extra indexes: standard btree, partial, expression, and GIN
        Db.Execute("CREATE INDEX idx_shipment_code ON \"Shipment\" (\"Code\")");
        Db.Execute("CREATE INDEX idx_shipment_partial ON \"Shipment\" (\"Weight\") WHERE \"Weight\" IS NOT NULL");
        Db.Execute("CREATE INDEX idx_shipment_expr ON \"Shipment\" (lower(\"Code\"))");
        Db.Execute("CREATE INDEX idx_shipment_gin ON \"Shipment\" USING gin (to_tsvector('english', \"Code\"))");

        var before = CatalogFingerprint();

        using (var space = OpenCheckOnly())
        {
            var item = space.CreateObject<Shipment>();
            item.Code = "A-1";
            item.Weight = 10;
            space.CommitChanges();

            var loaded = space.Query<Shipment>().Where(s => s.Code == "A-1").Single();
            Assert.Equal(10, loaded.Weight);

            loaded.Weight = 20;
            space.CommitChanges();

            space.Delete(loaded);
            space.CommitChanges();
        }

        var after = CatalogFingerprint();
        Assert.Equal(before, after); // Proves NO DDL ever runs in CheckOnly mode
    }

    [ConformanceFact]
    public void CheckOnlyWorksInPublicSchema()
    {
        var admin = PostgreSqlServer.RunConnectionString;
        if (admin is null)
            return;

        var prefix = "spo_chk_pub_" + Guid.NewGuid().ToString("N")[..8] + "_";
        var tableName = prefix + "Shipment";

        var builder = new NpgsqlConnectionStringBuilder(admin) { SearchPath = "public" };
        using var dataSource = new NpgsqlDataSourceBuilder(builder.ConnectionString).Build();

        using (var cmd = dataSource.CreateCommand(Db.Ddl(TableDdl(name: tableName))))
            cmd.ExecuteNonQuery();

        try
        {
            var model = new SpoModelBuilder()
                .AddModule<ShipmentModule>()
                .UseTablePrefix(prefix)
                .UseSchemaMode(SpoSchemaMode.CheckOnly)
                .Build(new PostgreSqlProvider(dataSource));

            using (var space = model.OpenObjectSpace())
            {
                var shipment = space.CreateObject<Shipment>();
                shipment.Code = "PUB-1";
                shipment.Weight = 5;
                space.CommitChanges();
            }

            using (var check = model.OpenObjectSpace())
            {
                var row = check.Query<Shipment>().Single();
                Assert.Equal("PUB-1", row.Code);
            }
        }
        finally
        {
            using var cleanup = dataSource.CreateCommand($"DROP TABLE IF EXISTS public.\"{tableName}\"");
            cleanup.ExecuteNonQuery();
        }
    }

    [ConformanceFact]
    public void MissingTableIsReportedAndCatalogUnchanged()
    {
        var before = CatalogFingerprint();
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => OpenCheckOnly());
        Assert.Equal((SpoSchemaMismatchKind.MissingTable, "Shipment", (string?)null), (ex.Kind, ex.Table, ex.Column));
        Assert.Equal(before, CatalogFingerprint());
    }

    [ConformanceFact]
    public void MissingColumnIsReportedAndCatalogUnchanged()
    {
        Db.Execute(Db.Ddl(TableDdl(columns: "\"Code\" TEXT NOT NULL")));
        var before = CatalogFingerprint();
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => OpenCheckOnly());
        Assert.Equal((SpoSchemaMismatchKind.MissingColumn, "Shipment", "Weight"), (ex.Kind, ex.Table, ex.Column));
        Assert.Equal(before, CatalogFingerprint());
    }

    [ConformanceTheory]
    [InlineData("\"Code\" INT32 NOT NULL, \"Weight\" INT32", "Code")]
    [InlineData("\"Code\" TEXT, \"Weight\" INT32", "Code")]
    public void ColumnDiffersIsReportedAndCatalogUnchanged(string columns, string column)
    {
        Db.Execute(Db.Ddl(TableDdl(columns: columns)));
        var before = CatalogFingerprint();
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => OpenCheckOnly());
        Assert.Equal((SpoSchemaMismatchKind.ColumnDiffers, "Shipment", column), (ex.Kind, ex.Table, ex.Column));
        Assert.Equal(before, CatalogFingerprint());
    }

    [ConformanceFact]
    public void MissingPrimaryKeyIsReportedAndCatalogUnchanged()
    {
        Db.Execute(Db.Ddl(TableDdl(key: string.Empty)));
        var before = CatalogFingerprint();
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => OpenCheckOnly());
        Assert.Equal((SpoSchemaMismatchKind.KeyDiffers, "Shipment", "Id"), (ex.Kind, ex.Table, ex.Column));
        Assert.Equal(before, CatalogFingerprint());
    }

    [ConformanceFact]
    public void DifferentPrimaryKeyColumnIsReportedAndCatalogUnchanged()
    {
        Db.Execute(Db.Ddl(TableDdl(key: ", PRIMARY KEY (\"Code\")")));
        var before = CatalogFingerprint();
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => OpenCheckOnly());
        Assert.Equal((SpoSchemaMismatchKind.KeyDiffers, "Shipment", "Id"), (ex.Kind, ex.Table, ex.Column));
        Assert.Equal(before, CatalogFingerprint());
    }

    [ConformanceFact]
    public void ExtraNotNullColumnWithoutDefaultIsRejectedAndCatalogUnchanged()
    {
        Db.Execute(Db.Ddl(TableDdl(columns: "\"Code\" TEXT NOT NULL, \"Weight\" INT32, \"Extra\" TEXT NOT NULL")));
        var before = CatalogFingerprint();
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => OpenCheckOnly());
        Assert.Equal((SpoSchemaMismatchKind.ExtraColumn, "Shipment", "Extra"), (ex.Kind, ex.Table, ex.Column));
        Assert.Equal(before, CatalogFingerprint());
    }

    [ConformanceTheory]
    [InlineData("\"Code\" TEXT NOT NULL, \"Weight\" INT32, \"Extra\" TEXT")]
    [InlineData("\"Code\" TEXT NOT NULL, \"Weight\" INT32, \"Extra\" TEXT NOT NULL DEFAULT ''")]
    public void ExtraNullableOrDefaultedColumnIsAllowed(string columns)
    {
        Db.Execute(Db.Ddl(TableDdl(columns: columns)));
        using var space = OpenCheckOnly();
        space.CreateObject<Shipment>().Code = "EXT-1";
        space.CommitChanges();

        var loaded = space.Query<Shipment>().Single();
        Assert.Equal("EXT-1", loaded.Code);
    }

    [ConformanceFact]
    public void ExtraTableInDatabaseIsIgnored()
    {
        Db.Execute(Db.Ddl(TableDdl()));
        Db.Execute("CREATE TABLE \"ExtraAppTable\" (\"Id\" integer PRIMARY KEY, \"Data\" text)");
        using var space = OpenCheckOnly();
        Assert.Empty(space.Query<Shipment>().ToList());
    }
}
