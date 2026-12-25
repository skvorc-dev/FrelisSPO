using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The security write gate, denial explanations and CanAsync checks on SqlServer (card P1.F14.7).
[Collection(SchemaChangeCollection.Name)]
public sealed class SecurityWriteGateTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityWriteGateTests(fixture), IClassFixture<SqlServerFixture>;

/// <summary>A protected complex value on this provider.</summary>
public sealed class ProtectedValueTypeTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.ProtectedValueTypeTests(fixture), IClassFixture<SqlServerFixture>;

/// <summary>User classes at any depth on this provider.</summary>
public sealed class DeeperUserClassTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.DeeperUserClassTests(fixture), IClassFixture<SqlServerFixture>;
