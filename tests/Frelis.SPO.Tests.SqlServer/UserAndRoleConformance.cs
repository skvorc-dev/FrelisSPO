using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Users, roles, implied roles and role seeding on SqlServer (card P1.F14.3).
[Collection(SchemaChangeCollection.Name)]
public sealed class UserAndRoleTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.UserAndRoleTests(fixture), IClassFixture<SqlServerFixture>;
