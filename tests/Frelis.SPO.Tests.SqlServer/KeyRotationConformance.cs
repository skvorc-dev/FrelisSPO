using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Key rotation and the key check on SqlServer (card P1.F16.3b).
public sealed class KeyRotationTests(SqlServerFixture fixture) : Conformance.KeyRotationTests(fixture), IClassFixture<SqlServerFixture>;
