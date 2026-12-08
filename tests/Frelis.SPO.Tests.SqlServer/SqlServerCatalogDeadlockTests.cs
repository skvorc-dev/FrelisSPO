using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

[Collection(SchemaChangeCollection.Name)]
public sealed class SqlServerCatalogDeadlockTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    [ConformanceFact]
    public async Task ActivationRestartsACatalogReadDeadlockedByConcurrentDdl()
    {
        using var database = fixture.CreateDatabase();
        var definition = new SpoModelBuilder().AddModule<ShipmentModule>().Define();
        using (var seed = SpoDataLayers.Create(layers => layers.Default(definition, database.CreateProvider())))
            await seed.ActivateAsync();

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var ddl = new SqlConnection(database.ConnectionString);
        await ddl.OpenAsync(limit.Token);
        var ddlSession = ddl.ServerProcessId;
        await using var ddlTransaction = (SqlTransaction)await ddl.BeginTransactionAsync(limit.Token);
        using (var change = new SqlCommand($"ALTER TABLE [{database.Schema}].[Shipment] ADD [CatalogRetryProbe] int NULL", ddl, ddlTransaction))
            await change.ExecuteNonQueryAsync(limit.Token);

        var resource = $"schema-retry-{database.Schema}";
        var session = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var unpooled = new SqlConnectionStringBuilder(database.ConnectionString) { Pooling = false };
        var provider = new SqlServerProvider(unpooled.ConnectionString, options =>
        {
            options.UseSchema(database.Schema);
            options.OnConnectionOpened(connection =>
            {
                // Keep this application lock across the activation transaction's rollback. Closing the session releases it.
                using var hold = LockRequest(connection, null, resource, "Session");
                Assert.Equal(0, Convert.ToInt32(hold.ExecuteScalar(), CultureInfo.InvariantCulture));
                session.SetResult(connection.ServerProcessId);
            });
        });
        using var factory = SpoDataLayers.Create(layers =>
            layers.Default(definition, provider, configure: options => options.SchemaMode = SpoSchemaMode.CheckOnly));

        var activation = factory.ActivateAsync(limit.Token);
        try
        {
            var activationSession = await session.Task.WaitAsync(limit.Token);
            await using var watcher = new SqlConnection(database.ConnectionString);
            await watcher.OpenAsync(limit.Token);
            using var blocked = new SqlCommand("""
                SELECT r.transaction_id
                FROM sys.dm_exec_requests r
                CROSS APPLY sys.dm_exec_sql_text(r.sql_handle) AS batch
                WHERE r.session_id = @activation AND r.blocking_session_id = @ddl
                    AND (batch.text LIKE N'%sys.tables%' OR batch.text LIKE N'%sys.columns%')
                """, watcher);
            blocked.Parameters.Add("@activation", SqlDbType.Int).Value = activationSession;
            blocked.Parameters.Add("@ddl", SqlDbType.Int).Value = ddlSession;
            long victim;
            while (true)
            {
                if (await blocked.ExecuteScalarAsync(limit.Token) is long transactionId)
                {
                    victim = transactionId;
                    break;
                }
                Assert.False(activation.IsCompleted, "Activation completed before the catalog read waited on DDL.");
                await Task.Delay(10, limit.Token);
            }

            // The catalog read waits for DDL, and DDL now waits for the activation session's lock.
            // Activation runs at low deadlock priority, so SQL Server ends that read transaction.
            // Keep the waiter on the server. Cancelling an active SqlClient command can surface a severe-error
            // SqlException even when our own cleanup sent the cancellation after the deadlock.
            using var cycle = new SqlCommand("""
                DECLARE @result int, @attempt int = 0;
                WHILE @attempt < 10
                BEGIN
                    EXEC @result = sys.sp_getapplock @Resource = @resource, @LockMode = N'Exclusive',
                        @LockOwner = N'Transaction', @LockTimeout = 2000;
                    IF @result <> -1
                        THROW 51000, 'The DDL lock request ended without timing out.', 1;
                    IF NOT EXISTS (SELECT 1 FROM sys.dm_tran_session_transactions
                        WHERE session_id = @activation AND transaction_id = @victim)
                    BEGIN
                        SELECT CAST(1 AS bit);
                        RETURN;
                    END
                    SET @attempt += 1;
                END
                SELECT CAST(0 AS bit);
                """, ddl, ddlTransaction);
            cycle.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = resource;
            cycle.Parameters.Add("@activation", SqlDbType.Int).Value = activationSession;
            cycle.Parameters.Add("@victim", SqlDbType.BigInt).Value = victim;
            Assert.True(await cycle.ExecuteScalarAsync(limit.Token) is true,
                "SQL Server did not roll back the blocked activation catalog transaction.");
        }
        finally
        {
            if (ddlTransaction.Connection is not null)
                await ddlTransaction.RollbackAsync(CancellationToken.None);
            await activation.WaitAsync(limit.Token);
        }
    }

    private static SqlCommand LockRequest(SqlConnection connection, SqlTransaction? transaction, string resource, string owner)
    {
        var command = new SqlCommand("""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource = @resource, @LockMode = N'Exclusive', @LockOwner = @owner;
            SELECT @result;
            """, connection, transaction);
        command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = resource;
        command.Parameters.Add("@owner", SqlDbType.VarChar, 32).Value = owner;
        return command;
    }
}
