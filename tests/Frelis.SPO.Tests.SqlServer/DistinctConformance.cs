using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Card P1.F18.11: Distinct after a projection on this provider.

public sealed class DistinctTests(SqlServerFixture fixture) : Conformance.DistinctTests(fixture), IClassFixture<SqlServerFixture>;
