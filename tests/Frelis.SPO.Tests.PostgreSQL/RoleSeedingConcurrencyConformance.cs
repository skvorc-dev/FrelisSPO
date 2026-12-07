using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Concurrent seeding of code-defined roles on PostgreSQL (card P1.F14.3).
public sealed class RoleSeedingConcurrencyTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.RoleSeedingConcurrencyTests(fixture), IClassFixture<PostgreSqlFixture>;
