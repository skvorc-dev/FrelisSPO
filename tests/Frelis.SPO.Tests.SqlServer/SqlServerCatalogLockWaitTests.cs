using System.Data;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Provider.SqlServer.Schema;
using Frelis.SPO.Tests.Conformance;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.SqlServer;

[Collection(SchemaChangeCollection.Name)]
public sealed class SqlServerCatalogLockWaitTests(SqlServerFixture fixture, ITestOutputHelper output) : IClassFixture<SqlServerFixture>
{
    [ConformanceFact]
    public async Task ConcurrentActivationsRestartTheirCatalogReadsAfterABoundedWait()
    {
        using var database = fixture.CreateDatabase();
        var definition = new SpoModelBuilder().AddModule<ShipmentModule>().Define();
        using (var seed = SpoDataLayers.Create(layers => layers.Default(definition, database.CreateProvider())))
            await seed.ActivateAsync();

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        await using var ddl = new SqlConnection(database.ConnectionString);
        await ddl.OpenAsync(deadline.Token);
        var ddlSession = ddl.ServerProcessId;
        await using var ddlTransaction = (SqlTransaction)await ddl.BeginTransactionAsync(deadline.Token);
        using (var change = new SqlCommand($"ALTER TABLE [{database.Schema}].[Shipment] ADD [LockWaitProbe] int NULL", ddl, ddlTransaction))
            await change.ExecuteNonQueryAsync(deadline.Token);

        var opened = Enumerable.Range(0, 4)
            .Select(_ => new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var connectionString = new SqlConnectionStringBuilder(database.ConnectionString) { Pooling = false }.ConnectionString;
        var factories = opened.Select(started => SpoDataLayers.Create(layers => layers.Default(definition,
            new SqlServerProvider(connectionString, options =>
            {
                options.UseSchema(database.Schema);
                options.OnConnectionOpened(connection => started.SetResult(connection.ServerProcessId));
            })))).ToArray();
        try
        {
            await using var watch = new SqlConnection(database.ConnectionString);
            await watch.OpenAsync(deadline.Token);
            var elapsed = Stopwatch.StartNew();
            var activation = Task.WhenAll(factories.Select((factory, index) => index == 0
                ? Task.Run(factory.Activate, deadline.Token)
                : factory.ActivateAsync(deadline.Token)));
            var firstRestart = false;
            using var observation = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            // Give the first retry time to enter its catalog read, while leaving a complete attempt for the activations.
            observation.CancelAfter(TimeSpan.FromMilliseconds(2 * SqlServerSchemaInitializer.ActivationCatalogLockWaitMilliseconds + 500));
            try
            {
                var sessions = await Task.WhenAll(opened.Select(started => started.Task)).WaitAsync(observation.Token);
                await using var blocked = new SqlCommand("""
                    SELECT CAST(r.session_id AS int), r.start_time FROM sys.dm_exec_requests r
                    WHERE r.session_id IN (@s0, @s1, @s2, @s3) AND r.blocking_session_id = @ddl
                        AND r.command = N'SELECT'
                    """, watch);
                for (var index = 0; index < sessions.Length; index++)
                    blocked.Parameters.Add("@s" + index.ToString(CultureInfo.InvariantCulture), SqlDbType.Int).Value = sessions[index];
                blocked.Parameters.Add("@ddl", SqlDbType.Int).Value = ddlSession;

                var original = new Dictionary<int, DateTime>();
                while (!firstRestart)
                {
                    await using (var requests = await blocked.ExecuteReaderAsync(observation.Token))
                        while (await requests.ReadAsync(observation.Token))
                        {
                            var id = requests.GetInt32(0);
                            var started = requests.GetDateTime(1);
                            if (!original.TryAdd(id, started) && original[id] != started)
                            {
                                output.WriteLine("Session {0} restarted its blocked catalog request after {1:N0} ms.",
                                    id, elapsed.ElapsedMilliseconds);
                                firstRestart = true;
                                break;
                            }
                        }
                    if (!firstRestart)
                        await Task.Delay(20, observation.Token);
                }
            }
            catch (OperationCanceledException) when (observation.IsCancellationRequested && !deadline.IsCancellationRequested)
            {
                // Release the lock before the activation budget expires even if the observation missed the retry.
            }
            finally
            {
                if (ddlTransaction.Connection is not null)
                    await ddlTransaction.RollbackAsync(CancellationToken.None);
                await activation.WaitAsync(deadline.Token);
            }
            Assert.True(firstRestart, "No restarted catalog request was observed before the DDL was released.");
            output.WriteLine("All four activations completed within {0:N0} ms.", elapsed.ElapsedMilliseconds);
        }
        finally
        {
            foreach (var factory in factories)
                factory.Dispose();
        }
    }

    [ConformanceFact]
    public void CatalogChecksRestoreThePreviousSessionLockWait()
    {
        using var database = fixture.CreateDatabase();
        var provider = database.CreateProvider();
        using var model = new SpoModelBuilder().AddModule<ShipmentModule>().Build(provider);
        using (model.OpenObjectSpace()) { }

        using var connection = new SqlConnection(database.ConnectionString);
        connection.Open();
        using (var set = new SqlCommand("SET LOCK_TIMEOUT 11000", connection))
            set.ExecuteNonQuery();

        SqlServerSchemaInitializer.EnsureSchema(connection, model.Schema, SpoSchemaMode.CheckOnly, provider.Dialect);

        using var setting = new SqlCommand("SELECT @@LOCK_TIMEOUT", connection);
        Assert.Equal(11000, Convert.ToInt32(setting.ExecuteScalar(), CultureInfo.InvariantCulture));
    }
}
