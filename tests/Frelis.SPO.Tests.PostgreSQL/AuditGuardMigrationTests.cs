using Npgsql;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>Audit tables the migration runner creates in an empty database have their guard triggers (D-92, card P1.F15.17).</summary>
public sealed class AuditGuardMigrationTests(PostgreSqlFixture fixture) : ConformanceTests(fixture), IClassFixture<PostgreSqlFixture>
{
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
