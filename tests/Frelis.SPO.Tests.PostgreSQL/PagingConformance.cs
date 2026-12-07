using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Card P1.F18.3: ToPage with counts and totals on this provider.

public sealed class PagingTests(PostgreSqlFixture fixture) : Conformance.PagingTests(fixture), IClassFixture<PostgreSqlFixture>;
