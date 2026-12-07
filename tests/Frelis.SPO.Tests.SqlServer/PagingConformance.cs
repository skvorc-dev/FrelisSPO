using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Card P1.F18.3: ToPage with counts and totals on this provider.

public sealed class PagingTests(SqlServerFixture fixture) : Conformance.PagingTests(fixture), IClassFixture<SqlServerFixture>;
