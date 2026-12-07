using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The security query filter and field access on SqlServer (card P1.F14.6).
[Collection(SchemaChangeCollection.Name)]
public sealed class SecurityQueryFilterTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityQueryFilterTests(fixture), IClassFixture<SqlServerFixture>;
