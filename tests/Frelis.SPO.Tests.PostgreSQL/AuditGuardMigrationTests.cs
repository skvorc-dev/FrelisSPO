using Npgsql;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.PostgreSQL.Schema;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>Audit tables the migration runner creates in an empty database have their guard triggers (D-92, card P1.F15.17).</summary>
public sealed class AuditGuardMigrationTests(PostgreSqlFixture fixture) : ConformanceTests(fixture), IClassFixture<PostgreSqlFixture>
{
    [ConformanceTheory]
    [InlineData(SpoSchemaMode.CreateOrCheck, false)]
    [InlineData(SpoSchemaMode.Migrate, false)]
    [InlineData(SpoSchemaMode.CreateOrCheck, true)]
    [InlineData(SpoSchemaMode.Migrate, true)]
    public async Task SchemaInstallsAStatementLevelTruncateGuardOnEveryAuditTable(SpoSchemaMode mode, bool longPrefix)
    {
        var provider = NewProvider();
        var prefix = longPrefix ? new string('p', 45) : string.Empty;
        var model = new SpoModelBuilder()
            .AddModule<AuditSchemaModule>()
            .UseAudit(SpoAuditLevel.Reads, a => a.NoSeals())
            .UseSchemaMode(mode);
        if (longPrefix)
            model.UseTablePrefix(prefix);
        var definition = model.Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
        if (mode == SpoSchemaMode.Migrate)
            await factory.MigrateAsync();
        else
            await factory.ActivateAsync();

        await using var connection = await ((PostgreSqlDatabase)Db).DataSource.OpenConnectionAsync();
        string[] tables = [AuditTables.AuditName, AuditTables.ValueName, AuditTables.SealName, AuditTables.ReadName, AuditTables.ReadKeyName];
        foreach (var table in tables)
        {
            // PostgreSQL records BEFORE TRUNCATE as 2 | 32 and row-level BEFORE UPDATE OR DELETE as 1 | 2 | 8 | 16.
            await using var guard = new NpgsqlCommand("""
                SELECT tgtype FROM pg_trigger
                WHERE tgrelid = to_regclass(@table) AND tgtype IN (27, 34) AND tgenabled IN ('O', 'A') AND NOT tgisinternal
                ORDER BY tgtype
                """, connection);
            guard.Parameters.AddWithValue("table", prefix + table);
            await using var rows = await guard.ExecuteReaderAsync();
            Assert.True(await rows.ReadAsync());
            Assert.Equal((short)27, rows.GetInt16(0));
            Assert.True(await rows.ReadAsync());
            Assert.Equal((short)34, rows.GetInt16(0));
            Assert.False(await rows.ReadAsync());
        }

        if (longPrefix)
        {
            var table = prefix + AuditTables.ReadKeyName;
            var dialect = PostgreSqlDialect.Instance;
            var name = SchemaNames.Constraint("trg", table, ["guard"], dialect.MaxIdentifierLength);
            var legacy = ("trg_" + table + "_guard")[..dialect.MaxIdentifierLength];
            Assert.NotEqual(legacy, name);
            await using var rename = new NpgsqlCommand(
                $"ALTER TRIGGER {dialect.QuoteIdentifier(name)} ON {dialect.QuoteTable(table)} RENAME TO {dialect.QuoteIdentifier(legacy)}", connection);
            await rename.ExecuteNonQueryAsync();
            using var check = Db.CreateFactory(model.UseSchemaMode(SpoSchemaMode.CheckOnly).Define());
            await check.ActivateAsync();
        }
    }

    [ConformanceFact]
    public async Task AuditGuardCatalogChangesInvalidateTheSchemaFingerprint()
    {
        var provider = NewProvider();
        var definition = new SpoModelBuilder().AddModule<AuditSchemaModule>().UseAudit(SpoAuditLevel.Changes, a => a.NoSeals()).Define();
        using (var factory = Db.CreateFactory(definition))
            await factory.ActivateAsync();
        var schema = definition.Bind(provider).Schema;
        await using var native = await ((PostgreSqlDatabase)Db).DataSource.OpenConnectionAsync();
        var before = PostgreSqlSchemaFingerprint.Read(native, null, schema, SpoSchemaMode.CheckOnly);
        Assert.NotNull(before);
        await using var rename = new NpgsqlCommand("ALTER TRIGGER trg_spo_audit_guard ON spo_audit RENAME TO renamed_audit_guard", native);
        await rename.ExecuteNonQueryAsync();
        var after = PostgreSqlSchemaFingerprint.Read(native, null, schema, SpoSchemaMode.CheckOnly);
        Assert.NotNull(after);
        Assert.NotEqual(before, after);
    }

    [ConformanceFact]
    public async Task ASchemaCreatedByMigrateRefusesARawUpdateAndDeleteOfAnAuditRow()
    {
        var provider = NewProvider();
        var definition = new SpoModelBuilder()
            .AddModule<AuditSchemaModule>()
            .UseAudit(SpoAuditLevel.Reads, a => a.NoSeals())
            .UseSchemaMode(SpoSchemaMode.Migrate)
            .Define();
        using (var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString)))
        {
            await factory.MigrateAsync();
        }

        await using var connection = await ((PostgreSqlDatabase)Db).DataSource.OpenConnectionAsync();

        string[] tables = [AuditTables.AuditName, AuditTables.ValueName, AuditTables.SealName, AuditTables.ReadName, AuditTables.ReadKeyName];
        foreach (var table in tables)
        {
            await using var guard = new NpgsqlCommand(
                "SELECT COUNT(*) FROM pg_trigger WHERE tgrelid = to_regclass(@table) AND tgname = @trigger", connection);
            guard.Parameters.AddWithValue("table", "\"" + table + "\"");
            guard.Parameters.AddWithValue("trigger", "trg_" + table + "_guard");
            Assert.Equal(1L, await guard.ExecuteScalarAsync());
        }

        var id = Guid.CreateVersion7();
        await using (var insert = new NpgsqlCommand(
            $"INSERT INTO \"{AuditTables.AuditName}\" (\"id\", \"occurred_at\", \"actor\", \"kind\", \"transaction_id\") VALUES (@id, @at, 'alice', 1, @tx)", connection))
        {
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("at", DateTime.UtcNow);
            insert.Parameters.AddWithValue("tx", Guid.CreateVersion7());
            await insert.ExecuteNonQueryAsync();
        }

        foreach (var sql in new[]
        {
            $"UPDATE \"{AuditTables.AuditName}\" SET \"actor\" = 'mallory' WHERE \"id\" = @id",
            $"DELETE FROM \"{AuditTables.AuditName}\" WHERE \"id\" = @id",
        })
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("id", id);
            var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
            Assert.Contains("SPO1381", error.MessageText, StringComparison.Ordinal);
        }
    }
}
