using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Users, roles, implied roles and role seeding on PostgreSQL (card P1.F14.3).
public sealed class SecurityChangeRightsTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityChangeRightsTests(fixture), IClassFixture<PostgreSqlFixture>;
