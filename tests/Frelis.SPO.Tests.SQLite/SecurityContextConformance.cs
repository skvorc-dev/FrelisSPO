using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The sealed security context and the actor id columns on SQLite (card P1.F14.2).
public sealed class SecurityContextTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityContextTests(fixture), IClassFixture<SqliteFixture>;
