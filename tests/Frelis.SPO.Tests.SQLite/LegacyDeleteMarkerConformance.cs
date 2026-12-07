using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class LegacyDeleteMarkerTests(SqliteFixture fixture) : Conformance.LegacyDeleteMarkerTests(fixture), IClassFixture<SqliteFixture>;
