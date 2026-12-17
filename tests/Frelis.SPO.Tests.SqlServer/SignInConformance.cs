using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Built-in sign-in on SqlServer (card P1.F14.10).
[Collection(SchemaChangeCollection.Name)]
public sealed class SignInTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.SignInTests(fixture), IClassFixture<SqlServerFixture>;
