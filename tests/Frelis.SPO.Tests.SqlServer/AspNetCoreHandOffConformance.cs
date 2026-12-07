using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Hosting registration, audit/privacy permissions, and ASP.NET Core external-identity hand-off on SqlServer (card P1.F14.13).
[Collection(SchemaChangeCollection.Name)]
public sealed class AspNetCoreHandOffTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.AspNetCoreHandOffTests(fixture), IClassFixture<SqlServerFixture>;
