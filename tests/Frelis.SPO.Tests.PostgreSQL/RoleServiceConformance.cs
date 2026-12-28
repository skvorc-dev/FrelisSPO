using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class RoleServiceTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.RoleServiceTests(fixture), IClassFixture<PostgreSqlFixture>;
