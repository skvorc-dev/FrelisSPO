using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The security variant of the isolation matrix on PostgreSQL (card P1.F14.6).
public sealed class SecurityIsolationMatrixTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityIsolationMatrixTests(fixture), IClassFixture<PostgreSqlFixture>;
