using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Key rotation and the key check on SQLite (card P1.F16.3b).
public sealed class KeyRotationTests(SqliteFixture fixture) : Conformance.KeyRotationTests(fixture), IClassFixture<SqliteFixture>;
