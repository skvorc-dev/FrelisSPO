using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The sealed security context and the actor id columns on PostgreSQL (card P1.F14.2).
public sealed class SecurityContextTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityContextTests(fixture), IClassFixture<PostgreSqlFixture>;
