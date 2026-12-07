using Npgsql;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Provider.PostgreSQL;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Card P1.F9.6: the check and the monitor on PostgreSQL. The unreachable server is a closed port on the loopback: nothing listens there.
public sealed class AvailabilityTests(PostgreSqlFixture fixture) : Conformance.AvailabilityTests(fixture), IClassFixture<PostgreSqlFixture>
{
    protected override bool Watched => true;

    protected override (ISpoProvider Provider, IDisposable? Owner)? UnreachableProvider()
    {
        var dataSource = NpgsqlDataSource.Create($"Host=127.0.0.1;Port=1;Username=spo;Password={Marker};Timeout=3");
        return (new PostgreSqlProvider(dataSource), dataSource);
    }
}
