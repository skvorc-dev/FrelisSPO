using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The security variant of the isolation matrix on SqlServer (card P1.F14.6).
[Collection(SchemaChangeCollection.Name)]
public sealed class SecurityIsolationMatrixTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityIsolationMatrixTests(fixture), IClassFixture<SqlServerFixture>;
