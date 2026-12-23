using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The right to change security data is asked before any check on stored data, on SqlServer.
[Collection(SchemaChangeCollection.Name)]
public sealed class SecurityCheckOrderTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityCheckOrderTests(fixture), IClassFixture<SqlServerFixture>;
