using System.Globalization;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>
/// The counter batch on application connections that run with <c>XACT_ABORT ON</c> (D-59, D-87): the duplicate key of a series two
/// savers start at once is caught without dooming the application's transaction, and the setting is back as it was.
/// </summary>
public sealed class SqlServerCounterXactAbortTests(SqlServerFixture fixture) : ConformanceTests(fixture), IClassFixture<SqlServerFixture>
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private SpoModel Model() => new SpoModelBuilder().AddModule<SequentialModule>().UseLockWait(TimeSpan.FromSeconds(30)).Build(NewProvider());

    private static SqlConnection AppConnection(string connectionString)
    {
        var connection = new SqlConnection(connectionString);
        connection.Open();
        using var abort = new SqlCommand("SET XACT_ABORT ON", connection);
        abort.ExecuteNonQuery();
        return connection;
    }

    private static object? Scalar(SqlConnection connection, SqlTransaction? transaction, string sql)
    {
        using var command = new SqlCommand(sql, connection, transaction);
        return command.ExecuteScalar();
    }

    private static void Invoice(ISpoObjectSpace space, string device)
    {
        var invoice = space.CreateObject<SaInvoice>();
        (invoice.DeviceCode, invoice.Year, invoice.Status) = (device, 2026, 2);
    }

    [ConformanceFact]
    public async Task TwoAppSaversWithXactAbortOnStartingOneSeriesGetOneAndTwoAndKeepTheirTransactions()
    {
        var model = Model();
        model.OpenObjectSpace().Dispose(); // creates the tables
        var connectionString = Db.ConnectionString;

        using var first = AppConnection(connectionString);
        using var second = AppConnection(connectionString);
        var secondSession = Convert.ToInt16(Scalar(second, null, "SELECT @@SPID"), CultureInfo.InvariantCulture);
        using var firstTransaction = first.BeginTransaction();
        using var secondTransaction = second.BeginTransaction();

        // The first saver creates the counter of the new series and keeps it uncommitted.
        using (var space = model.OpenObjectSpace(first, firstTransaction))
        {
            Invoice(space, "XA1");
            space.CommitChanges();
        }

        // The second saver starts the same series and waits for the first's new counter key.
        var saving = Task.Run(() =>
        {
            using var space = model.OpenObjectSpace(second, secondTransaction);
            Invoice(space, "XA1");
            space.CommitChanges();
        });
        using (var watcher = new SqlConnection(connectionString))
        {
            watcher.Open();
            var waited = DateTime.UtcNow;
            while (Convert.ToInt32(Scalar(watcher, null, $"SELECT count(*) FROM sys.dm_os_waiting_tasks WHERE session_id = {secondSession}"), CultureInfo.InvariantCulture) == 0)
            {
                Assert.False(saving.IsCompleted, saving.Exception?.ToString() ?? "the second saver did not wait for the first");
                Assert.True(DateTime.UtcNow - waited < Limit, "the second saver never waited");
                await Task.Yield();
            }
        }

        firstTransaction.Commit();
        await saving.WaitAsync(Limit);

        // The duplicate key was caught: the transaction is still committable and XACT_ABORT is on again.
        Assert.Equal(1, Convert.ToInt32(Scalar(second, secondTransaction, "SELECT XACT_STATE()"), CultureInfo.InvariantCulture));
        Assert.Equal(16384, Convert.ToInt32(Scalar(second, secondTransaction, "SELECT @@OPTIONS & 16384"), CultureInfo.InvariantCulture));
        secondTransaction.Commit();
        Assert.Equal(16384, Convert.ToInt32(Scalar(first, null, "SELECT @@OPTIONS & 16384"), CultureInfo.InvariantCulture));

        var numbers = Db.Rows("SELECT \"Number\" FROM \"SaInvoice\" WHERE \"DeviceCode\" = 'XA1'")
            .Select(r => Convert.ToInt64(r[0], CultureInfo.InvariantCulture)).Order().ToList();
        Assert.Equal([1L, 2L], numbers);
    }
}
