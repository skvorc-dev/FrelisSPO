using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Card P1.F18.5c: lookup lists on this provider.

public sealed class LookupListTests(SqlServerFixture fixture) : Conformance.LookupListTests(fixture), IClassFixture<SqlServerFixture>;
