using Npgsql;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>PostgreSQL append-only guard triggers on audit tables (card P1.F15.2).</summary>
public sealed class AuditGuardTests(PostgreSqlFixture fixture) : ConformanceTests(fixture), IClassFixture<PostgreSqlFixture>
{
    [ConformanceFact]
    public async Task GuardTriggerRefusesRawUpdateAndDeleteAllowsOneTimeSeqAndAllowsPurgeSetting()
    {
        var provider = NewProvider();
        var definition = new SpoModelBuilder()
            .AddModule<AuditSchemaModule>()
            .UseAudit(SpoAuditLevel.Reads, a => a.NoSeals())
            .Define();
        using (var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString)))
        {
            await factory.ActivateAsync();
        }

        await using var conn = await ((PostgreSqlDatabase)Db).DataSource.OpenConnectionAsync();

        var entryId = Guid.CreateVersion7();
        var txId = Guid.CreateVersion7();
        var now = DateTime.UtcNow;

        // Insert a row into spo_audit with seq = NULL.
        await using (var ins = new NpgsqlCommand(
            $"INSERT INTO \"{AuditTables.AuditName}\" (\"id\", \"occurred_at\", \"actor\", \"kind\", \"transaction_id\") VALUES (@id, @at, 'alice', 1, @tx)", conn))
        {
            ins.Parameters.AddWithValue("id", entryId);
            ins.Parameters.AddWithValue("at", now);
            ins.Parameters.AddWithValue("tx", txId);
            await ins.ExecuteNonQueryAsync();
        }

        // Raw UPDATE of actor is refused by the guard trigger.
        await using (var updActor = new NpgsqlCommand($"UPDATE \"{AuditTables.AuditName}\" SET \"actor\" = 'mallory' WHERE \"id\" = @id", conn))
        {
            updActor.Parameters.AddWithValue("id", entryId);
            var ex = await Assert.ThrowsAsync<PostgresException>(() => updActor.ExecuteNonQueryAsync());
            Assert.Contains("SPO1381", ex.MessageText);
        }

        // So is the one-time UPDATE of seq when it changes any other column with it.
        await using (var both = new NpgsqlCommand($"UPDATE \"{AuditTables.AuditName}\" SET \"seq\" = 1, \"reason\" = 'x' WHERE \"id\" = @id", conn))
        {
            both.Parameters.AddWithValue("id", entryId);
            var ex = await Assert.ThrowsAsync<PostgresException>(() => both.ExecuteNonQueryAsync());
            Assert.Contains("SPO1381", ex.MessageText);
        }

        // One-time UPDATE of seq from NULL -> 1 succeeds.
        await using (var updSeq = new NpgsqlCommand($"UPDATE \"{AuditTables.AuditName}\" SET \"seq\" = 1 WHERE \"id\" = @id", conn))
        {
            updSeq.Parameters.AddWithValue("id", entryId);
            Assert.Equal(1, await updSeq.ExecuteNonQueryAsync());
        }

        // Second UPDATE of seq (1 -> 2) is refused.
        await using (var updSeqAgain = new NpgsqlCommand($"UPDATE \"{AuditTables.AuditName}\" SET \"seq\" = 2 WHERE \"id\" = @id", conn))
        {
            updSeqAgain.Parameters.AddWithValue("id", entryId);
            var ex = await Assert.ThrowsAsync<PostgresException>(() => updSeqAgain.ExecuteNonQueryAsync());
            Assert.Contains("SPO1381", ex.MessageText);
        }

        // Raw DELETE is refused.
        await using (var del = new NpgsqlCommand($"DELETE FROM \"{AuditTables.AuditName}\" WHERE \"id\" = @id", conn))
        {
            del.Parameters.AddWithValue("id", entryId);
            var ex = await Assert.ThrowsAsync<PostgresException>(() => del.ExecuteNonQueryAsync());
            Assert.Contains("SPO1381", ex.MessageText);
        }

        // DELETE succeeds inside a transaction with SET LOCAL spo.audit_purge = 'on'.
        await using var tx = await conn.BeginTransactionAsync();
        await using (var setPurge = new NpgsqlCommand("SET LOCAL spo.audit_purge = 'on'", conn, tx))
            await setPurge.ExecuteNonQueryAsync();
        await using (var delPurge = new NpgsqlCommand($"DELETE FROM \"{AuditTables.AuditName}\" WHERE \"id\" = @id", conn, tx))
        {
            delPurge.Parameters.AddWithValue("id", entryId);
            Assert.Equal(1, await delPurge.ExecuteNonQueryAsync());
        }
        await tx.CommitAsync();
    }
}
