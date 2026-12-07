using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Key rotation and the key check on PostgreSQL (card P1.F16.3b).
public sealed class KeyRotationTests(PostgreSqlFixture fixture) : Conformance.KeyRotationTests(fixture), IClassFixture<PostgreSqlFixture>;
