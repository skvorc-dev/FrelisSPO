using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Authenticator and recovery code on SqlServer (card P1.F14.11).
[Collection(SchemaChangeCollection.Name)]
public sealed class SecondFactorTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.SecondFactorTests(fixture), IClassFixture<SqlServerFixture>;
