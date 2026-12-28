using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class RoleServiceTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.RoleServiceTests(fixture), IClassFixture<SqliteFixture>;
