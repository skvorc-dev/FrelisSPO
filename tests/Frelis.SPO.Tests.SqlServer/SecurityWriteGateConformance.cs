using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The security write gate, denial explanations and CanAsync checks on SqlServer (card P1.F14.7).
[Collection(SchemaChangeCollection.Name)]
public sealed class SecurityWriteGateTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityWriteGateTests(fixture), IClassFixture<SqlServerFixture>;
