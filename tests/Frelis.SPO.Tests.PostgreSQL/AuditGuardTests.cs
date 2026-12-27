using Npgsql;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.PostgreSQL.Data;
using Frelis.SPO.Provider.PostgreSQL.Schema;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>PostgreSQL append-only guard triggers on audit tables (card P1.F15.2).</summary>
public sealed class AuditGuardTests(PostgreSqlFixture fixture) : ConformanceTests(fixture), IClassFixture<PostgreSqlFixture>
{
    [Theory]
    [InlineData("\n", "\r\n")]
    [InlineData("\r\n", "\n")]
    public void GuardBodyComparisonNormalizesBothSources(string compiledNewline, string catalogNewline)
    {
        var guard = new PostgreSqlAuditGuard.Trigger("guard", "guard_fn", "UPDATE", "ROW", 19, "BEGIN" + compiledNewline + "END;");
        Assert.True(guard.MatchesBody("\nBEGIN" + catalogNewline + "END;\r\n"));
        Assert.False(guard.MatchesBody("BEGIN" + catalogNewline + "OTHER;"));
    }

    [Fact]
    public void GuardRepairPermissionErrorPreservesTheDatabaseException()
    {
        var denied = new PostgresException("Permission denied", "ERROR", "ERROR", PostgresErrorCodes.InsufficientPrivilege);
        var mismatch = Assert.IsType<SpoSchemaMismatchException>(PostgreSqlAuditGuard.MapRepairPermissionError("spo_audit", denied));
        Assert.Equal(SpoSchemaMismatchKind.AuditGuardMissing, mismatch.Kind);
        Assert.Equal("spo_audit", mismatch.Table);
        Assert.Same(denied, mismatch.InnerException);
        Assert.Null(PostgreSqlAuditGuard.MapRepairPermissionError("spo_audit",
            new PostgresException("Other error", "ERROR", "ERROR", PostgresErrorCodes.SyntaxError)));
    }

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AuditPurgeScopeEndsWithTheProviderSavepoint(bool useAsync, bool commit)
    {
        await using var native = await ((PostgreSqlDatabase)Db).DataSource.OpenConnectionAsync();
        await using var outer = await native.BeginTransactionAsync();
        using var connection = new PostgreSqlSpoConnection(native) { OwnsConnection = false, ApplicationTransaction = outer };
        await using var transaction = useAsync
            ? await connection.BeginTransactionAsync(CancellationToken.None)
            : connection.BeginTransaction();
        await using var state = new NpgsqlCommand("SELECT COALESCE(current_setting('spo.audit_purge', TRUE) = 'on', FALSE)", native, outer);
        Assert.False(Assert.IsType<bool>(await state.ExecuteScalarAsync()));

        await ((IAuditLockConnection)connection).EnableAuditPurgeAsync(useAsync, transaction, CancellationToken.None);
        if (useAsync)
        {
            if (commit)
                await transaction.CommitAsync(CancellationToken.None);
            else
                await transaction.RollbackAsync(CancellationToken.None);
        }
        else if (commit)
            transaction.Commit();
        else
            transaction.Rollback();

        Assert.False(Assert.IsType<bool>(await state.ExecuteScalarAsync()));
    }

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
