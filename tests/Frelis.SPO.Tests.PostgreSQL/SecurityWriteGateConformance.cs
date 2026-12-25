using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The security write gate, denial explanations and CanAsync checks on PostgreSQL (card P1.F14.7).
public sealed class SecurityWriteGateTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityWriteGateTests(fixture), IClassFixture<PostgreSqlFixture>;

/// <summary>A protected complex value on this provider.</summary>
public sealed class ProtectedValueTypeTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.ProtectedValueTypeTests(fixture), IClassFixture<PostgreSqlFixture>;

/// <summary>User classes at any depth on this provider.</summary>
public sealed class DeeperUserClassTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.DeeperUserClassTests(fixture), IClassFixture<PostgreSqlFixture>;
