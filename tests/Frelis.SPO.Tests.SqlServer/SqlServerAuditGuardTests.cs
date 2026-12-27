using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Provider.SqlServer.Schema;
using Frelis.SPO.Provider.SqlServer.Sql;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>SQL Server append-only guard triggers on audit tables (D-92, card P1.F12.13).</summary>
public sealed class SqlServerAuditGuardTests(SqlServerFixture fixture) : ConformanceTests(fixture), IClassFixture<SqlServerFixture>
{
    private const int GuardError = 51381;

    private async Task<(ISpoProvider Provider, SpoModel Model, string Table)> ActivateAsync()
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
        var model = definition.Bind(provider);
        return (provider, model, ((ISqlDialectProvider)provider).Dialect.QuoteTable(AuditTables.AuditName));
    }

    private async Task<SqlConnection> RawAsync()
    {
        var connection = new SqlConnection(Db.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<int> RunAsync(SqlConnection connection, SqlTransaction? transaction, string sql, Guid? id = null)
    {
        await using var command = new SqlCommand(sql, connection, transaction);
        if (id is { } value)
            // The form the provider stores, so that a row inserted here is the one the provider finds by its key.
            command.Parameters.AddWithValue("@id", SqlServerGuids.ToStored(value));
        return await command.ExecuteNonQueryAsync();
    }

    [ConformanceFact]
    public async Task AuditGuardCatalogChangesInvalidateTheSchemaFingerprint()
    {
        var (provider, model, _) = await ActivateAsync();
        var dialect = (SqlServerDialect)((ISqlDialectProvider)provider).Dialect;
        await using var native = await RawAsync();
        var before = SqlServerSchemaFingerprint.Read(native, null, model.Schema, SpoSchemaMode.CheckOnly, dialect);
        Assert.NotNull(before);
        await using var rename = new SqlCommand("EXEC sys.sp_rename @objname, N'renamed_audit_guard', N'OBJECT'", native);
        rename.Parameters.AddWithValue("objname", dialect.QuoteTable("trg_spo_audit_guard"));
        await rename.ExecuteNonQueryAsync();
        var after = SqlServerSchemaFingerprint.Read(native, null, model.Schema, SpoSchemaMode.CheckOnly, dialect);
        Assert.NotNull(after);
        Assert.NotEqual(before, after);
    }

    // The rows this suite inserted: activation writes an entry of its own (the entity's audit level, card P1.F15.7).
    private static async Task<int> CountInsertedAsync(SqlConnection connection, string table)
    {
        await using var command = new SqlCommand($"SELECT COUNT(*) FROM {table} WHERE [actor] = N'alice'", connection);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    private static Task InsertAsync(SqlConnection connection, SqlTransaction? transaction, string table, Guid id) =>
        RunAsync(connection, transaction,
            $"INSERT INTO {table} ([id], [occurred_at], [actor], [kind], [transaction_id]) VALUES (@id, SYSUTCDATETIME(), N'alice', 1, NEWID())", id);

    private static async Task RefusedAsync(SqlConnection connection, string sql, Guid? id = null)
    {
        var error = await Assert.ThrowsAsync<SqlException>(() => RunAsync(connection, null, sql, id));
        Assert.Equal(GuardError, error.Number);
        Assert.Contains("SPO1381", error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public async Task ARawUpdateOrDeleteIsRefusedAndSeqIsAssignedOnce()
    {
        var (_, _, table) = await ActivateAsync();
        await using var connection = await RawAsync();
        var id = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        await InsertAsync(connection, null, table, id);
        await InsertAsync(connection, null, table, other);

        await RefusedAsync(connection, $"UPDATE {table} SET [actor] = N'mallory' WHERE [id] = @id", id);
        await RefusedAsync(connection, $"UPDATE {table} SET [seq] = 1, [actor] = N'mallory' WHERE [id] = @id", id);
        // = ignores a trailing space; the guard does not.
        await RefusedAsync(connection, $"UPDATE {table} SET [seq] = 1, [actor] = N'alice ' WHERE [id] = @id", id);
        await RefusedAsync(connection, $"UPDATE {table} SET [seq] = 1, [reason] = N'' WHERE [id] = @id", id);
        await RefusedAsync(connection, $"DELETE FROM {table} WHERE [id] = @id", id);

        Assert.Equal(1, await RunAsync(connection, null, $"UPDATE {table} SET [seq] = 1 WHERE [id] = @id", id));

        await RefusedAsync(connection, $"UPDATE {table} SET [seq] = 2 WHERE [id] = @id", id);
        await RefusedAsync(connection, $"UPDATE {table} SET [seq] = NULL WHERE [id] = @id", id);
        // One row of the statement is sealed already: the whole statement is refused.
        await RefusedAsync(connection, $"UPDATE {table} SET [seq] = 3");
        Assert.Equal(0, await RunAsync(connection, null, $"DELETE FROM {table} WHERE [seq] = 99"));
        Assert.Equal(2, await CountInsertedAsync(connection, table));
    }

    [ConformanceFact]
    public async Task ARefusalRollsTheTransactionBack()
    {
        var (_, _, table) = await ActivateAsync();
        await using var connection = await RawAsync();
        var id = Guid.CreateVersion7();
        await InsertAsync(connection, null, table, id);

        await using (var transaction = connection.BeginTransaction())
        {
            await InsertAsync(connection, transaction, table, Guid.CreateVersion7());
            var error = await Assert.ThrowsAsync<SqlException>(() => RunAsync(connection, transaction, $"DELETE FROM {table} WHERE [id] = @id", id));
            Assert.Equal(GuardError, error.Number);
        }

        Assert.Equal(1, await CountInsertedAsync(connection, table));
    }

    [ConformanceFact]
    public async Task ThePurgeValueOpensTheGuardForItsOwnTransactionOnly()
    {
        var (_, _, table) = await ActivateAsync();
        await using var connection = await RawAsync();
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        await InsertAsync(connection, null, table, first);
        await InsertAsync(connection, null, table, second);

        await using (var transaction = connection.BeginTransaction())
        {
            await RunAsync(connection, transaction, SqlServerAuditGuard.EnablePurge);
            Assert.Equal(1, await RunAsync(connection, transaction, $"DELETE FROM {table} WHERE [id] = @id", first));
            await transaction.CommitAsync();
        }

        // The value was left in the session on purpose: it names a transaction that is over.
        await RefusedAsync(connection, $"DELETE FROM {table} WHERE [id] = @id", second);
        await using (var transaction = connection.BeginTransaction())
        {
            var error = await Assert.ThrowsAsync<SqlException>(() => RunAsync(connection, transaction, $"DELETE FROM {table} WHERE [id] = @id", second));
            Assert.Equal(GuardError, error.Number);
        }
        Assert.Equal(1, await CountInsertedAsync(connection, table));
    }

    [ConformanceFact]
    public async Task TheProvidersRefusalIsTypedAndItsPurgeEndsWithTheTransaction()
    {
        var (provider, model, table) = await ActivateAsync();
        var id = Guid.CreateVersion7();
        await using (var raw = await RawAsync())
            await InsertAsync(raw, null, table, id);
        using var connection = provider.HasConnectionSource ? provider.Open() : provider.Open(Db.ConnectionString);
        var write = (IRawWriteConnection)connection;
        var delete = new RawText($"DELETE FROM {table} WHERE seq = 99 OR seq IS NULL");

        using (var transaction = connection.BeginTransaction())
        {
            var error = Assert.Throws<SpoObjectSpaceException>(() => write.ExecuteRaw(transaction, [delete]));
            Assert.Equal(SpoObjectSpaceException.AuditTableAppendOnly, error.Code);
        }
        using (var transaction = connection.BeginTransaction())
        {
            var error = Assert.Throws<SpoObjectSpaceException>(
                () => connection.Update(transaction, model.AuditTable!, new SpoKeyValue(id), [new(AuditTables.Actor, "mallory")], null, null));
            Assert.Equal(SpoObjectSpaceException.AuditTableAppendOnly, error.Code);
        }
        using (var transaction = connection.BeginTransaction())
        {
            var error = Assert.Throws<SpoObjectSpaceException>(() => connection.Delete(transaction, model.AuditTable!, new SpoKeyValue(id)));
            Assert.Equal(SpoObjectSpaceException.AuditTableAppendOnly, error.Code);
        }

        // A purge that is rolled back leaves the guard closed for the next transaction of the connection.
        using (var transaction = connection.BeginTransaction())
        {
            await ((IAuditLockConnection)connection).EnableAuditPurgeAsync(true, transaction, CancellationToken.None);
            transaction.Rollback();
        }
        using (var transaction = connection.BeginTransaction())
            Assert.Throws<SpoObjectSpaceException>(() => connection.Delete(transaction, model.AuditTable!, new SpoKeyValue(id)));
        using (var transaction = connection.BeginTransaction())
        {
            await ((IAuditLockConnection)connection).EnableAuditPurgeAsync(true, transaction, CancellationToken.None);
            Assert.Equal(1, connection.Delete(transaction, model.AuditTable!, new SpoKeyValue(id)));
            transaction.Commit();
        }
    }

    [ConformanceFact]
    public async Task ASecondSealerOfAChainWaitsForTheFirst()
    {
        var (provider, _, _) = await ActivateAsync();
        var tenant = Guid.CreateVersion7();
        using var first = provider.HasConnectionSource ? provider.Open() : provider.Open(Db.ConnectionString);
        using var second = provider.HasConnectionSource ? provider.Open() : provider.Open(Db.ConnectionString);
        using var held = first.BeginTransaction();
        await ((IAuditLockConnection)first).AcquireSealLockAsync(true, held, tenant, CancellationToken.None);
        using var waiting = second.BeginTransaction();

        var acquire = ((IAuditLockConnection)second).AcquireSealLockAsync(true, waiting, tenant, CancellationToken.None).AsTask();

        await Assert.ThrowsAsync<TimeoutException>(() => acquire.WaitAsync(TimeSpan.FromSeconds(1)));
        held.Commit();
        await acquire.WaitAsync(TimeSpan.FromSeconds(60));
        waiting.Commit();
    }
}
