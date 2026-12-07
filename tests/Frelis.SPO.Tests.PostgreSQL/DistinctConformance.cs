using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Card P1.F18.11: Distinct after a projection on this provider.

public sealed class DistinctTests(PostgreSqlFixture fixture) : Conformance.DistinctTests(fixture), IClassFixture<PostgreSqlFixture>;
