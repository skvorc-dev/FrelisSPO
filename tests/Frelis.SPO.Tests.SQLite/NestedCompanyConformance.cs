using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The company of unsaved objects in a child (#557).
public sealed class NestedCompanyTests(SqliteFixture fixture) : Conformance.NestedCompanyTests(fixture), IClassFixture<SqliteFixture>;
