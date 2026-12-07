using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The security write gate, denial explanations and CanAsync checks on SQLite (card P1.F14.7).
public sealed class SecurityWriteGateTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityWriteGateTests(fixture), IClassFixture<SqliteFixture>;
