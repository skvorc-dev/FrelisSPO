using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The sealed security context and the actor id columns on SqlServer (card P1.F14.2).
[Collection(SchemaChangeCollection.Name)]
public sealed class SecurityContextTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityContextTests(fixture), IClassFixture<SqlServerFixture>;
