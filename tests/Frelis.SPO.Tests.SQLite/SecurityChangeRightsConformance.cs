using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Users, roles, implied roles and role seeding on SQLite (card P1.F14.3).
public sealed class SecurityChangeRightsTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityChangeRightsTests(fixture), IClassFixture<SqliteFixture>;
