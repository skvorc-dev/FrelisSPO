using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Card P1.F18.11: Distinct after a projection on this provider.

public sealed class DistinctTests(SqliteFixture fixture) : Conformance.DistinctTests(fixture), IClassFixture<SqliteFixture>;
