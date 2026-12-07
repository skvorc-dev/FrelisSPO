using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Card P1.F18.5c: lookup lists on this provider.

public sealed class LookupListTests(PostgreSqlFixture fixture) : Conformance.LookupListTests(fixture), IClassFixture<PostgreSqlFixture>;
