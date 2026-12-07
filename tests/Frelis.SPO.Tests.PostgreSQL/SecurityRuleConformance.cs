using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Rules as data, who may change security data and role names that differ only by case, on PostgreSQL (card P1.F14.4).
public sealed class SecurityRuleTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityRuleTests(fixture), IClassFixture<PostgreSqlFixture>;
