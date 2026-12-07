using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The security query filter and field access on SQLite (card P1.F14.6).
public sealed class SecurityQueryFilterTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityQueryFilterTests(fixture), IClassFixture<SqliteFixture>;
