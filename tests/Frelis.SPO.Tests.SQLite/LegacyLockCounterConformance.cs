using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class LegacyLockCounterTests(SqliteFixture fixture) : Conformance.LegacyLockCounterTests(fixture), IClassFixture<SqliteFixture>;
