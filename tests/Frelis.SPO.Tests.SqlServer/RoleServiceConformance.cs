using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

[Collection(SchemaChangeCollection.Name)]
public sealed class RoleServiceTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.RoleServiceTests(fixture), IClassFixture<SqlServerFixture>;
