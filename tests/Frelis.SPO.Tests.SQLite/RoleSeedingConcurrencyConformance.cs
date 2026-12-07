using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Concurrent seeding of code-defined roles on SQLite (card P1.F14.3).
public sealed class RoleSeedingConcurrencyTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.RoleSeedingConcurrencyTests(fixture), IClassFixture<SqliteFixture>;
