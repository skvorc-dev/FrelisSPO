using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Provider.SqlServer;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Card P1.F9.6: the check and the monitor on SQL Server. The unreachable server is a closed port on the loopback: nothing listens there.
public sealed class AvailabilityTests(SqlServerFixture fixture) : Conformance.AvailabilityTests(fixture), IClassFixture<SqlServerFixture>
{
    protected override bool Watched => true;

    protected override (ISpoProvider Provider, IDisposable? Owner)? UnreachableProvider() =>
        (new SqlServerProvider($"Server=127.0.0.1,1;User Id=spo;Password={Marker};Encrypt=False;Connect Timeout=3"), null);
}
