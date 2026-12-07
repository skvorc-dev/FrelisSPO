using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The security variant of the isolation matrix on SQLite (card P1.F14.6).
public sealed class SecurityIsolationMatrixTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityIsolationMatrixTests(fixture), IClassFixture<SqliteFixture>;
