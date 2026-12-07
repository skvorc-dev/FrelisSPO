using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Card P1.F18.5: the dynamic filter and sort suites on this provider.

public sealed class DynamicFilterTests(SqlServerFixture fixture) : Conformance.DynamicFilterTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class DynamicFilterInjectionTests(SqlServerFixture fixture) : Conformance.Security.DynamicFilterInjectionTests(fixture), IClassFixture<SqlServerFixture>;
