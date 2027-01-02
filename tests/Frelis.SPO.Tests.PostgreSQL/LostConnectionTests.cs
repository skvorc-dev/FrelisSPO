using System.Globalization;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Provider.PostgreSQL;
using Npgsql;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class LostConnectionTests(PostgreSqlFixture fixture) : Shared.LostConnectionCases(fixture), IClassFixture<PostgreSqlFixture>, IDisposable
{
    private NpgsqlDataSource? source;

    protected override ISpoProvider NamedProvider()
    {
        source = ((PostgreSqlDatabase)Db).CreateDataSource(builder => builder.ConnectionStringBuilder.ApplicationName = Application);
        return new PostgreSqlProvider(source);
    }

    protected override void EndSessions()
    {
        Db.Scalar($"SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity WHERE application_name = '{Application}'");
        Assert.True(SpinWait.SpinUntil(() => Convert.ToInt64(
            Db.Scalar($"SELECT count(*) FROM pg_stat_activity WHERE application_name = '{Application}'"), CultureInfo.InvariantCulture) == 0, TimeSpan.FromSeconds(20)));
    }

    void IDisposable.Dispose()
    {
        source?.Dispose();
        Dispose();
    }
}
