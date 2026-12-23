using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Number checks across tenants (#557).
public sealed class AllTenantsNumberTests(PostgreSqlFixture fixture) : Conformance.AllTenantsNumberTests(fixture), IClassFixture<PostgreSqlFixture>;
