using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The security tables of UseSecurity on SQL Server (card P1.F14.1).
[Collection(SchemaChangeCollection.Name)]
public sealed class SecuritySchemaTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.SecuritySchemaTests(fixture), IClassFixture<SqlServerFixture>;
