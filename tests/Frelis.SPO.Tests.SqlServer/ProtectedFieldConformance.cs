using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Protected values on the read and write path on SqlServer (card P1.F16.4).
public sealed class ProtectedFieldTests(SqlServerFixture fixture) : Conformance.ProtectedFieldTests(fixture), IClassFixture<SqlServerFixture>;
