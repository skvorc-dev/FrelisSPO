using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Card P1.F5e.10: IN lists in LINQ and SpoFilter on this provider.

public sealed class QueryInListTests(PostgreSqlFixture fixture) : Conformance.QueryInListTests(fixture), IClassFixture<PostgreSqlFixture>;
