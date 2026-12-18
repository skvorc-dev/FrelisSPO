using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Authenticator and recovery code on SQLite (card P1.F14.11).
public sealed class SecondFactorTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.SecondFactorTests(fixture), IClassFixture<SqliteFixture>;
