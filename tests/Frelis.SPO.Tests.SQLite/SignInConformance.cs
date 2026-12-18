using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Built-in sign-in on SQLite (card P1.F14.10).
public sealed class SignInTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.SignInTests(fixture), IClassFixture<SqliteFixture>;
