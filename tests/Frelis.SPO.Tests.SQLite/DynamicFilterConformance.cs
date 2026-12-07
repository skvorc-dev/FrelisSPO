using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Card P1.F18.5: the dynamic filter and sort suites on this provider.

public sealed class DynamicFilterTests(SqliteFixture fixture) : Conformance.DynamicFilterTests(fixture), IClassFixture<SqliteFixture>;

public sealed class DynamicFilterInjectionTests(SqliteFixture fixture) : Conformance.Security.DynamicFilterInjectionTests(fixture), IClassFixture<SqliteFixture>;
