using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Concurrent seeding of code-defined roles on SqlServer (card P1.F14.3).
[Collection(SchemaChangeCollection.Name)]
public sealed class RoleSeedingConcurrencyTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.RoleSeedingConcurrencyTests(fixture), IClassFixture<SqlServerFixture>;
