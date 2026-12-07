using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Protected values on the read and write path on PostgreSQL (card P1.F16.4).
public sealed class ProtectedFieldTests(PostgreSqlFixture fixture) : Conformance.ProtectedFieldTests(fixture), IClassFixture<PostgreSqlFixture>;
