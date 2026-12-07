using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class SchemaNameTests(PostgreSqlFixture fixture) : Conformance.SchemaNameTests(fixture), IClassFixture<PostgreSqlFixture>;
