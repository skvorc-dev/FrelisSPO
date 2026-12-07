using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Rules as data, who may change security data and role names that differ only by case, on SQLite (card P1.F14.4).
public sealed class SecurityRuleTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityRuleTests(fixture), IClassFixture<SqliteFixture>;
