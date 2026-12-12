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
    // The product gives up after (retries + 1) bounded waits, each counted from its own read. The DDL must be released well before
    // that, whatever the load: from the first moment a catalog read has begun (a blocked one began no earlier), the hold
    // lasts at most the waits of the retries, which leaves one whole wait of margin for a late poller or a late restart.
    private const int HoldLimitMilliseconds =
        SqlServerSchemaInitializer.ActivationCatalogLockWaitMilliseconds * SqlServerSchemaInitializer.ActivationCatalogLockRetries;

    [ConformanceFact]
    public async Task ConcurrentActivationsRestartTheirCatalogReadsAfterABoundedWait()
    {
        using var database = fixture.CreateDatabase();
        var definition = new SpoModelBuilder().AddModule<ShipmentModule>().Define();
        using (var seed = SpoDataLayers.Create(layers => layers.Default(definition, database.CreateProvider())))
            await seed.ActivateAsync();

        // A guard against a hang only: the DDL is released as soon as a restart is seen, and at the latest after the hold limit.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        await using var ddl = new SqlConnection(database.ConnectionString);
        await ddl.OpenAsync(deadline.Token);
        await using var ddlTransaction = (SqlTransaction)await ddl.BeginTransactionAsync(deadline.Token);
        using (var change = new SqlCommand($"ALTER TABLE [{database.Schema}].[Shipment] ADD [LockWaitProbe] int NULL", ddl, ddlTransaction))
            await change.ExecuteNonQueryAsync(deadline.Token);

        var connectionString = new SqlConnectionStringBuilder(database.ConnectionString) { Pooling = false }.ConnectionString;
        var factories = Enumerable.Range(0, 4).Select(_ => SpoDataLayers.Create(layers => layers.Default(definition,
            new SqlServerProvider(connectionString, options => options.UseSchema(database.Schema))))).ToArray();
        try
        {
            var restartsBefore = SqlServerSchemaInitializer.ActivationLockWaitRestarts;
            var readsBefore = SqlServerSchemaInitializer.ActivationCatalogReadsStarted;
            var elapsed = Stopwatch.StartNew();
            // The hold budget counts from the first catalog read that began, not from the start of the activations: a slow start (opening
            // connections under load) must not use up the wait the product gives a blocked read. The overall deadline still ends a hang.
            Stopwatch? held = null;
            var activation = Task.WhenAll(factories.Select((factory, index) => index == 0
                ? Task.Run(factory.Activate, deadline.Token)
                : factory.ActivateAsync(deadline.Token)));
            var restarted = false;
            try
            {
                // The DDL is held until the product itself records a restart of a blocked catalog read, not released on a schedule and not
                // judged from the server's views, which a busy host reports late. The loop also ends when every activation has finished or
                // at the hold limit, which leaves one whole bounded wait of the product's budget as margin.
                while (!(restarted = SqlServerSchemaInitializer.ActivationLockWaitRestarts > restartsBefore)
                    && !activation.IsCompleted && (held?.ElapsedMilliseconds ?? 0) < HoldLimitMilliseconds)
                {
                    if (held is null && SqlServerSchemaInitializer.ActivationCatalogReadsStarted > readsBefore)
                        held = Stopwatch.StartNew();
                    await Task.Delay(20, deadline.Token);
                }
                // One more look: the restart may have come while the last delay ran.
                restarted |= SqlServerSchemaInitializer.ActivationLockWaitRestarts > restartsBefore;
                output.WriteLine("Restart recorded: {0} after {1:N0} ms; activations finished: {2}.", restarted, elapsed.ElapsedMilliseconds, activation.IsCompleted);
            }
            finally
            {
                if (ddlTransaction.Connection is not null)
                    await ddlTransaction.RollbackAsync(CancellationToken.None);
                await activation.WaitAsync(deadline.Token);
            }
            Assert.True(restarted, "No restarted catalog read was recorded before the DDL was released (the hold ends well inside the activations' bounded wait budget).");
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
