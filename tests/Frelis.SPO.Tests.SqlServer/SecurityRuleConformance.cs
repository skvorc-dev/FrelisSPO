using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Rules as data, who may change security data and role names that differ only by case, on SqlServer (card P1.F14.4).
[Collection(SchemaChangeCollection.Name)]
public sealed class SecurityRuleTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityRuleTests(fixture), IClassFixture<SqlServerFixture>;
