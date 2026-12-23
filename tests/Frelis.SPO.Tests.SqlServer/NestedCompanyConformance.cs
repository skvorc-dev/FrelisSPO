using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The company of unsaved objects in a child (#557).
public sealed class NestedCompanyTests(SqlServerFixture fixture) : Conformance.NestedCompanyTests(fixture), IClassFixture<SqlServerFixture>;
