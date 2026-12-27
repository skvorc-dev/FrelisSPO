using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class DifferentialQueryTests(PostgreSqlFixture fixture) : Conformance.DifferentialQueryTests(fixture), IClassFixture<PostgreSqlFixture>;
