using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The security query filter and field access on PostgreSQL (card P1.F14.6).
public sealed class SecurityQueryFilterTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityQueryFilterTests(fixture), IClassFixture<PostgreSqlFixture>;
