using Frelis.SPO.Abstractions.Providers;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Card P1.F9.6: SQLite is a local file; it reports available and is not watched.
public sealed class AvailabilityTests(SqliteFixture fixture) : Conformance.AvailabilityTests(fixture), IClassFixture<SqliteFixture>
{
    protected override bool Watched => false;

    protected override (ISpoProvider Provider, IDisposable? Owner)? UnreachableProvider() => null;
}
