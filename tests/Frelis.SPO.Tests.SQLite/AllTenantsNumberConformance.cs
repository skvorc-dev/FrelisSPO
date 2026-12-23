using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Number checks across tenants (#557).
public sealed class AllTenantsNumberTests(SqliteFixture fixture) : Conformance.AllTenantsNumberTests(fixture), IClassFixture<SqliteFixture>;
