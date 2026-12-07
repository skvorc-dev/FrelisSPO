using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class LegacyDeleteMarkerTests(PostgreSqlFixture fixture) : Conformance.LegacyDeleteMarkerTests(fixture), IClassFixture<PostgreSqlFixture>;
