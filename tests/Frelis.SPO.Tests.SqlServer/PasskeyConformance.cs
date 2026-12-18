using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Passkey ceremonies on SqlServer (card P1.F14.12).
[Collection(SchemaChangeCollection.Name)]
public sealed class PasskeyTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.PasskeyTests(fixture), IClassFixture<SqlServerFixture>;
