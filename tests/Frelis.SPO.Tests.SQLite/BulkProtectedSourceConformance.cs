using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Protected bulk sources (#557).
public sealed class BulkProtectedSourceTests(SqliteFixture fixture) : Conformance.BulkProtectedSourceTests(fixture), IClassFixture<SqliteFixture>;
