using System.Globalization;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Provider.PostgreSQL;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class FactorySoakTests(PostgreSqlFixture fixture, ITestOutputHelper output)
    : global::Frelis.SPO.Tests.Security.FactorySoakTests(fixture, output), IClassFixture<PostgreSqlFixture>
{
    private readonly string application = $"spo-soak-{Guid.NewGuid():N}";

    protected override (ISpoProvider Provider, IDisposable? Lease) ExtendedProvider()
    {
        var database = (PostgreSqlDatabase)Db;
        var source = database.CreateDataSource(builder =>
        {
            builder.ConnectionStringBuilder.ApplicationName = application;
            builder.ConnectionStringBuilder.Pooling = true;
        });
        return (new PostgreSqlProvider(source), source);
    }

    protected override int OpenConnections(ISpoProvider provider)
    {
        using var probe = ((PostgreSqlDatabase)Db).OpenLegacyConnection();
        using var command = probe.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM pg_stat_activity WHERE datname = current_database() AND application_name = @application";
        command.Parameters.AddWithValue("application", application);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}
