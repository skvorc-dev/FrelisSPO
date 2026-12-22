using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Protected bulk sources (#557).
public sealed class BulkProtectedSourceTests(SqlServerFixture fixture) : Conformance.BulkProtectedSourceTests(fixture), IClassFixture<SqlServerFixture>;
