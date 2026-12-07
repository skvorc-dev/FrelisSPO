using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Protected values on the read and write path on SQLite (card P1.F16.4).
public sealed class ProtectedFieldTests(SqliteFixture fixture) : Conformance.ProtectedFieldTests(fixture), IClassFixture<SqliteFixture>;
