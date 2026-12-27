using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Provider.SQLite.Data;
using Microsoft.Data.Sqlite;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.SQLite;

public sealed class FactorySoakTests(SqliteFixture fixture, ITestOutputHelper output) : global::Frelis.SPO.Tests.Security.FactorySoakTests(fixture, output), IClassFixture<SqliteFixture>
{
    protected override string UnownedConnectionString =>
        new SqliteConnectionStringBuilder(Db.ConnectionString) { Pooling = true }.ToString();

    protected override void CheckProviderResources(ISpoProvider provider) => Assert.InRange(OpenConnections(provider), 1, SqliteConnectionPool.MaxIdle);

    protected override int OpenConnections(ISpoProvider provider)
    {
        var pool = Assert.IsType<SqliteProvider>(provider).LayerPool(UnownedConnectionString);
        Assert.NotNull(pool);
        return pool.IdleCount;
    }
}
