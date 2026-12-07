using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Card P1.F18.5: the dynamic filter and sort suites on this provider.

public sealed class DynamicFilterTests(PostgreSqlFixture fixture) : Conformance.DynamicFilterTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class DynamicFilterInjectionTests(PostgreSqlFixture fixture) : Conformance.Security.DynamicFilterInjectionTests(fixture), IClassFixture<PostgreSqlFixture>;
