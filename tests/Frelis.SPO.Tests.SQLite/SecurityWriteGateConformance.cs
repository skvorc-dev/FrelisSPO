using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The security write gate, denial explanations and CanAsync checks on SQLite (card P1.F14.7).
public sealed class SecurityWriteGateTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityWriteGateTests(fixture), IClassFixture<SqliteFixture>;

/// <summary>A protected complex value on this provider.</summary>
public sealed class ProtectedValueTypeTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.ProtectedValueTypeTests(fixture), IClassFixture<SqliteFixture>;

/// <summary>User classes at any depth on this provider.</summary>
public sealed class DeeperUserClassTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.DeeperUserClassTests(fixture), IClassFixture<SqliteFixture>;
