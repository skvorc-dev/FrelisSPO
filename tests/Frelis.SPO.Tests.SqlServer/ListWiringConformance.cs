using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Card P1.F18.10: the list paths wired into the security pipeline on this provider.

public sealed class ListWiringTests(SqlServerFixture fixture) : Conformance.ListWiringTests(fixture), IClassFixture<SqlServerFixture>;
