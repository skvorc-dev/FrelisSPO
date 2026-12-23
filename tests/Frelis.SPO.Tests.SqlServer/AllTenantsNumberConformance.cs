using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Number checks across tenants (#557).
public sealed class AllTenantsNumberTests(SqlServerFixture fixture) : Conformance.AllTenantsNumberTests(fixture), IClassFixture<SqlServerFixture>;
