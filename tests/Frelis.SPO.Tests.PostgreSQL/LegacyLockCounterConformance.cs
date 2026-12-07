using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class LegacyLockCounterTests(PostgreSqlFixture fixture) : Conformance.LegacyLockCounterTests(fixture), IClassFixture<PostgreSqlFixture>;
