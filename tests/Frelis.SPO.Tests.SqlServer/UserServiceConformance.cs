using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Built-in user administration on SqlServer (card P1.F14.9).
[Collection(SchemaChangeCollection.Name)]
public sealed class UserServiceTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.UserServiceTests(fixture), IClassFixture<SqlServerFixture>;
