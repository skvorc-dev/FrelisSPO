using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Protected bulk sources (#557).
public sealed class BulkProtectedSourceTests(PostgreSqlFixture fixture) : Conformance.BulkProtectedSourceTests(fixture), IClassFixture<PostgreSqlFixture>;
