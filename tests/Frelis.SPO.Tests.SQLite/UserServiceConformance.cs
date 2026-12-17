using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Built-in user administration on SQLite (card P1.F14.9).
public sealed class UserServiceTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.UserServiceTests(fixture), IClassFixture<SqliteFixture>;
